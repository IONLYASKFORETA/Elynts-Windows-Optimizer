using Elynt.Core.Games;
using Elynt.Core.Journal;
using Elynt.Core.Measuring;
using Elynt.Core.Tests.Profiles;
using Elynt.Core.Tweaks;

namespace Elynt.Core.Tests.Measuring;

/// <summary>
/// The live readout: a game being played shows as "Playing now" on Results, and its FPS and frame time stream to the
/// window, driven by fake process events and a scripted frame capture.
/// </summary>
public sealed class LiveReadoutTests : IDisposable
{
    private const string User = "S-1-5-21-test";
    private const string Valorant = @"C:\Riot Games\VALORANT\live\VALORANT.exe";
    private const string Apex = @"C:\Games\Apex Legends\r5apex.exe";

    private readonly FakeGameSources _pc = new FakeGameSources().File(Valorant).File(Apex);
    private readonly InMemoryGameStore _gameStore = new();
    private readonly InMemorySessionStore _sessions = new();
    private readonly ChangeJournal _journal = new(new InMemoryJournalStore());
    private readonly FakeClock _clock = new(new DateTimeOffset(2026, 11, 20, 19, 0, 0, TimeSpan.Zero));
    private readonly FakeProcessEvents _events = new();
    private readonly FakeFrameCapture _capture = new();
    private readonly LiveFeed _live = new();
    private readonly SessionRecorder _recorder;

    public LiveReadoutTests()
    {
        _recorder = new SessionRecorder(_events, _capture, EngineFor, _clock, live: _live);
        Assert.True(Engine.AddGame(Valorant).Succeeded);
        Assert.True(Engine.AddGame(Apex).Succeeded);
    }

    public void Dispose() => _recorder.Dispose();

    private Engine Engine => EngineFor(User);

    private Engine EngineFor(string user) => new(
        Catalogue.Default,
        new SystemAdapters(new FakeRegistry(), new FakeSystemInfo(), Games: _pc),
        _journal,
        user,
        clock: _clock,
        gameStore: _gameStore,
        sessions: _sessions,
        live: _live);

    /// <summary>A session of the game already kept, so it has a row on Results.</summary>
    private void PlayedBefore(string exe = Valorant)
    {
        _capture.Next([.. FakeFrameCapture.Steady(25, TimeSpan.FromMinutes(2)), .. FakeFrameCapture.Steady(100, TimeSpan.FromMinutes(2))]);
        _events.Start(1, exe, User);
        _clock.Advance(TimeSpan.FromMinutes(4));
        _events.Exit(1);
        _clock.Advance(TimeSpan.FromHours(3));
    }

    [Fact]
    public void While_a_game_runs_its_row_says_playing_now_and_once_it_closes_it_doesnt()
    {
        PlayedBefore();

        _events.Start(2, Valorant, User);
        Assert.True(Assert.Single(Engine.ListResults().Games).Playing);

        _clock.Advance(TimeSpan.FromMinutes(5));
        _events.Exit(2);
        var game = Assert.Single(Engine.ListResults().Games);
        Assert.False(game.Playing);
        Assert.Equal(2, game.Sessions);
    }

    [Fact]
    public void A_game_played_for_the_first_time_is_listed_while_it_runs()
    {
        _events.Start(1, Valorant, User);

        var game = Assert.Single(Engine.ListResults().Games);
        Assert.Equal((Valorant, "VALORANT", 0, null, true), (game.GameId, game.Name, game.Sessions, game.Latest, game.Playing));
        Assert.Equal("VALORANT", Engine.GetGameReport(Valorant).Name);
    }

    [Fact]
    public void The_game_being_played_is_listed_first()
    {
        PlayedBefore(Valorant);
        PlayedBefore(Apex);

        _events.Start(2, Valorant, User);

        Assert.Equal(["VALORANT", "r5apex"], Engine.ListResults().Games.Select(g => g.Name));
    }

    [Fact(Timeout = 10_000)]
    public async Task The_live_readout_streams_fps_and_frame_time_over_each_second_of_play_until_the_game_closes()
    {
        var ct = TestContext.Current.CancellationToken;
        _events.Start(1, Valorant, User);
        var readouts = new List<LiveReadout>();

        var watching = Engine.WatchLiveAsync(Valorant, new Collect(readouts), ct);
        // A second at 100 FPS, then one at 50 FPS with a 200 ms hitch, the warm-up included: it is left out of the
        // play session, but not out of what is happening now.
        _capture.Play(FakeFrameCapture.Steady(100, TimeSpan.FromSeconds(1)));
        _capture.Play([.. FakeFrameCapture.Steady(50, TimeSpan.FromMilliseconds(800)), new FrameRow(200, DisplayedTimeMs: 200)]);
        _clock.Advance(TimeSpan.FromSeconds(2));
        _events.Exit(1);
        var end = await watching.WaitAsync(ct);

        Assert.Equal(
            [("VALORANT", 100, 10, 10), ("VALORANT", 41, 24.39, 200)],
            readouts.Select(r => (r.Game, Math.Round(r.Frames!.Fps, 2), Math.Round(r.Frames.FrameTimeMs, 2), r.Frames.SlowestMs)));
        Assert.Equal((true, "VALORANT has closed, so its live readout has ended."), (end.Succeeded, end.Message));
    }

    [Fact(Timeout = 10_000)]
    public async Task A_window_that_starts_watching_mid_game_gets_the_newest_readout_first()
    {
        var ct = TestContext.Current.CancellationToken;
        _events.Start(1, Valorant, User);
        _capture.Play(FakeFrameCapture.Steady(100, TimeSpan.FromSeconds(1)));
        _capture.Play(FakeFrameCapture.Steady(125, TimeSpan.FromSeconds(1)));
        var readouts = new List<LiveReadout>();

        var watching = Engine.WatchLiveAsync(Valorant, new Collect(readouts), ct);
        _events.Exit(1);
        await watching.WaitAsync(ct);

        Assert.Equal([125], readouts.Select(r => Math.Round(r.Frames!.Fps)));
    }

    [Fact(Timeout = 10_000)]
    public async Task Watching_a_game_that_isnt_running_answers_at_once()
    {
        PlayedBefore();

        var end = await Engine.WatchLiveAsync(Valorant, cancellation: TestContext.Current.CancellationToken);

        Assert.Equal((false, "VALORANT isn't running now, so there is nothing live to show."), (end.Succeeded, end.Message));
    }

    [Fact(Timeout = 10_000)]
    public async Task Another_windows_account_never_sees_the_game_as_playing()
    {
        _events.Start(1, Valorant, User);
        var other = EngineFor("S-1-5-21-other");

        Assert.Empty(other.ListResults().Games);
        Assert.False((await other.WatchLiveAsync(Valorant, cancellation: TestContext.Current.CancellationToken)).Succeeded);
    }

    [Fact]
    public void A_game_whose_capture_cant_start_has_nothing_live_to_show_so_isnt_playing_now()
    {
        PlayedBefore();
        _capture.FailNext("Access is denied.");

        _events.Start(2, Valorant, User);

        Assert.False(Assert.Single(Engine.ListResults().Games).Playing);
    }

    [Fact(Timeout = 10_000)]
    public async Task A_window_that_stops_watching_leaves_the_game_playing_for_the_rest()
    {
        var ct = TestContext.Current.CancellationToken;
        _events.Start(1, Valorant, User);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var stopped = Engine.WatchLiveAsync(Valorant, cancellation: stop.Token);
        var readouts = new List<LiveReadout>();
        var watching = Engine.WatchLiveAsync(Valorant, new Collect(readouts), ct);

        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => stopped);
        _capture.Play(FakeFrameCapture.Steady(100, TimeSpan.FromSeconds(1)));

        Assert.True(Assert.Single(Engine.ListResults().Games).Playing);
        _events.Exit(1);
        await watching.WaitAsync(ct);
        Assert.Single(readouts);
    }

    private sealed class Collect(List<LiveReadout> into) : IProgress<LiveReadout>
    {
        public void Report(LiveReadout value) => into.Add(value);
    }
}
