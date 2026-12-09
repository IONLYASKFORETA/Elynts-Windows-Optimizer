using System.IO.Pipes;
using Elynt.App.ViewModels;
using Elynt.Core;
using Elynt.Core.Games;
using Elynt.Core.Ipc;
using Elynt.Core.Journal;
using Elynt.Core.Measuring;
using Elynt.Core.Tests;
using Elynt.Core.Tests.Measuring;
using Elynt.Core.Tests.Profiles;
using Elynt.Core.Tweaks;

namespace Elynt.App.Tests;

/// <summary>
/// The Results page following games as they start and close, over a real pipe, while it shows: a game that starts is
/// picked out and shown live, and once it closes its row and report go back to its play sessions.
/// </summary>
public sealed class LiveReadoutPageTests : IAsyncLifetime
{
    private const string User = "S-1-5-21-test";
    private const string Valorant = @"C:\Riot Games\VALORANT\live\VALORANT.exe";

    private readonly string _pipeName = $"elynt-test-{Guid.NewGuid():N}";
    private readonly CancellationTokenSource _stop = new();
    private readonly FakeClock _clock = new(new DateTimeOffset(2026, 11, 20, 19, 0, 0, TimeSpan.Zero));
    private readonly FakeProcessEvents _events = new();
    private readonly FakeFrameCapture _capture = new();
    private readonly SessionRecorder _recorder;
    private readonly Engine _engine;
    private Task _server = Task.CompletedTask;
    private EnginePipeClient _client = null!;

    public LiveReadoutPageTests()
    {
        var live = new LiveFeed();
        _engine = new Engine(
            Catalogue.Default,
            new SystemAdapters(new FakeRegistry(), new FakeSystemInfo(), Games: new FakeGameSources().File(Valorant)),
            new ChangeJournal(new InMemoryJournalStore()),
            User,
            clock: _clock,
            gameStore: new InMemoryGameStore(),
            live: live);
        _recorder = new SessionRecorder(_events, _capture, _ => _engine, _clock, live: live);
        Assert.True(_engine.AddGame(Valorant).Succeeded);
    }

    public async ValueTask InitializeAsync()
    {
        var server = new EnginePipeServer(
            () => new NamedPipeServerStream(_pipeName, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte, PipeOptions.Asynchronous),
            _ => _engine,
            new FakeAdministratorCheck());
        _server = server.RunAsync(_stop.Token);
        _client = await EnginePipeClient.ConnectAsync(_pipeName, cancellation: TestContext.Current.CancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        _recorder.Dispose();
        await _client.DisposeAsync();
        await _stop.CancelAsync();
        await _server;
    }

    [Fact(Timeout = 10_000)]
    public async Task A_game_that_starts_while_the_page_shows_is_picked_out_live_and_once_it_closes_its_session_shows()
    {
        var ct = TestContext.Current.CancellationToken;
        var page = new ResultsPageViewModel(() => _client) { LookEvery = TimeSpan.FromMilliseconds(50) };
        page.Active = true;
        await WaitUntilAsync(() => page.HasNoGames, ct);

        _events.Start(1, Valorant, User);
        _capture.Play(FakeFrameCapture.Steady(100, TimeSpan.FromSeconds(1)));
        await WaitUntilAsync(() => page.Live?.HasFrames == true, ct);
        Assert.Equal(("VALORANT", true, "100"), (page.SelectedGame?.Name, page.SelectedGame?.Playing, page.Live!.Fps));

        _clock.Advance(TimeSpan.FromMinutes(10));
        _events.Exit(1);
        await WaitUntilAsync(() => page.Games.ToArray() is [{ Playing: false }] && page.Report?.Sessions.Count == 1, ct);
        Assert.False(page.HasLive);
        page.Active = false;
    }

    private static async Task WaitUntilAsync(Func<bool> condition, CancellationToken cancellation)
    {
        while (!condition())
            await Task.Delay(10, cancellation);
    }
}
