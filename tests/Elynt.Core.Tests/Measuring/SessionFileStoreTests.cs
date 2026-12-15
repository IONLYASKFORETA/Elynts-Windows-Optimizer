using Elynt.Core.Games;
using Elynt.Core.Journal;
using Elynt.Core.Measuring;
using Elynt.Core.Tests.Profiles;
using Elynt.Core.Tweaks;

namespace Elynt.Core.Tests.Measuring;

/// <summary>
/// Play sessions kept on disk the way the service keeps them, a folder per account, and read back by a fresh Engine
/// over a fresh store, as after the service restarts.
/// </summary>
public sealed class SessionFileStoreTests : IDisposable
{
    private const string User = "S-1-5-21-player";
    private const string OtherUser = "S-1-5-21-sibling";
    private const string Valorant = @"C:\Riot Games\VALORANT\live\VALORANT.exe";

    private readonly string _folder = Directory.CreateTempSubdirectory("elynt-sessions-").FullName;
    private readonly FakeGameSources _pc = new FakeGameSources().File(Valorant);
    private readonly InMemoryGameStore _games = new();
    private readonly FakeClock _clock = new(new DateTimeOffset(2026, 11, 20, 19, 0, 0, TimeSpan.Zero));

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    /// <summary>An Engine for the account over a store of its own on the folder, as each service start makes.</summary>
    private Engine EngineFor(string user) => new(
        Catalogue.Default,
        new SystemAdapters(new FakeRegistry(), new FakeSystemInfo(), Games: _pc),
        new ChangeJournal(new InMemoryJournalStore()),
        user,
        clock: _clock,
        gameStore: _games,
        sessions: new JsonFileSessionStore(_folder));

    [Fact]
    public void Sessions_survive_a_restart_per_account_and_only_each_games_last_10_keep_frame_files()
    {
        Assert.True(EngineFor(User).AddGame(Valorant).Succeeded);
        var events = new FakeProcessEvents();
        var capture = new FakeFrameCapture();
        using (var recorder = new SessionRecorder(events, capture, EngineFor, _clock))
        {
            for (var pid = 1; pid <= 11; pid++)
            {
                List<FrameRow> frames = [.. FakeFrameCapture.Steady(25, TimeSpan.FromMinutes(2)), .. FakeFrameCapture.Steady(100, TimeSpan.FromMinutes(1))];
                capture.Next(frames);
                events.Start(pid, Valorant, User);
                _clock.Advance(TimeSpan.FromMinutes(3));
                events.Exit(pid);
                _clock.Advance(TimeSpan.FromHours(1));
            }
        }

        // The service restarts: a new Engine reads what the last one wrote.
        var engine = EngineFor(User);
        var report = engine.GetGameReport(Valorant);
        Assert.Equal(11, report.Sessions.Count);
        Assert.Equal([.. Enumerable.Repeat(true, 10), false], report.Sessions.Select(s => s.FrameDetail));
        // The newest session's frame times came back from its file: 100 FPS, 10 ms a frame.
        Assert.Equal(10, report.LastMeasured!.FrameTimes!.MedianMs, 0.01);
        Assert.Equal(10, Directory.GetFiles(_folder, "*.bin", SearchOption.AllDirectories).Length);

        // Another account on the PC has none of them.
        Assert.Empty(EngineFor(OtherUser).ListResults().Games);

        // A switch and a clear are kept too, and clearing deletes the frame files.
        Assert.True(engine.SetMeasuring(null, on: false).Succeeded);
        Assert.True(engine.ClearSessions(Valorant).Succeeded);
        var again = EngineFor(User).ListResults();
        Assert.Equal((false, 0), (again.MeasureEveryGame, again.Games.Count));
        Assert.Empty(Directory.GetFiles(_folder, "*.bin", SearchOption.AllDirectories));
    }
}
