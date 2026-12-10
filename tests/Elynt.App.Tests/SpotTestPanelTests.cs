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
using Microsoft.Extensions.Time.Testing;

namespace Elynt.App.Tests;

/// <summary>
/// The spot test in a game's report on Results, served over a real pipe as the app sees it: picking a change, then each
/// press of the hotkey timing a run in the service, on a fake clock from scripted frames, with a sound as it starts and
/// ends; flagged runs, "Run again" and End. The hotkey and the sounds are the window's, faked here.
/// </summary>
public sealed class SpotTestPanelTests : IAsyncLifetime
{
    private const string User = "S-1-5-21-spot";
    private const string Valorant = @"C:\Riot Games\VALORANT\live\VALORANT.exe";
    private static readonly string GameMode = GamingTweaks.GameModeOn.Id;

    private readonly string _pipeName = $"elynt-test-{Guid.NewGuid():N}";
    private readonly CancellationTokenSource _stop = new();
    private readonly FakeGameSources _pc = new FakeGameSources().File(Valorant);
    private readonly InMemoryGameStore _games = new();
    private readonly InMemorySessionStore _sessions = new();
    private readonly FakeRegistry _registry = new();
    private readonly ChangeJournal _journal = new(new InMemoryJournalStore());
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 10, 19, 0, 0, TimeSpan.Zero));
    private readonly FakeProcessEvents _events = new();
    private readonly FakeFrameCapture _capture = new();
    private readonly LiveFeed _live = new();
    private readonly FakeSpotTestHotkey _hotkey = new();
    private SessionRecorder _recorder = null!;
    private Task _server = Task.CompletedTask;
    private EnginePipeClient _client = null!;
    private int _runs;

    public async ValueTask InitializeAsync()
    {
        _recorder = new SessionRecorder(_events, _capture, _ => NewEngine(), _clock, live: _live);
        Assert.True(NewEngine().AddGame(Valorant).Succeeded);
        var server = new EnginePipeServer(
            () => new NamedPipeServerStream(_pipeName, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte, PipeOptions.Asynchronous),
            _ => NewEngine(),
            new FakeAdministratorCheck());
        _server = server.RunAsync(_stop.Token);
        _client = await EnginePipeClient.ConnectAsync(_pipeName, cancellation: TestContext.Current.CancellationToken);
        // VALORANT runs, measured, with the player standing in their spot.
        _events.Start(1, Valorant, User);
    }

    public async ValueTask DisposeAsync()
    {
        await _client.DisposeAsync();
        await _stop.CancelAsync();
        await _server;
        _recorder.Dispose();
    }

    /// <summary>A fresh Engine over the same stores, as each pipe connection gets in the service.</summary>
    private Engine NewEngine() => new(
        Catalogue.Default,
        new SystemAdapters(_registry, new FakeSystemInfo(), Games: _pc),
        _journal,
        User,
        clock: _clock,
        gameStore: _games,
        sessions: _sessions,
        live: _live);

    private async Task<ResultsPageViewModel> OpenAsync(CancellationToken ct)
    {
        var page = new ResultsPageViewModel(() => _client, _clock, spotTest: _hotkey);
        await page.LoadAsync().WaitAsync(ct);
        Assert.Equal("VALORANT", page.Report?.Name);
        return page;
    }

    /// <summary>The page open on VALORANT's report, with a spot test of Game Mode started from it.</summary>
    private async Task<SpotTestViewModel> StartedAsync(CancellationToken ct)
    {
        var spot = (await OpenAsync(ct)).Spot;
        await spot.PickAsync().WaitAsync(ct);
        spot.SelectedChange = spot.Changes.Single(c => c.TweakId == GameMode);
        await spot.StartAsync().WaitAsync(ct);
        return spot;
    }

    /// <summary>Presses the hotkey in the game, plays a minute at <paramref name="fps"/> once the start sound plays, and waits for the run's answer.</summary>
    private async Task RunAsync(SpotTestViewModel spot, double fps, CancellationToken ct)
    {
        var started = _hotkey.Heard(SpotSound.RunStarted, ++_runs);
        _hotkey.Press();
        await started.WaitAsync(ct);
        _capture.Play(FakeFrameCapture.Steady(fps, TimeSpan.FromSeconds(60)));
        _clock.Advance(TimeSpan.FromSeconds(60));
        await spot.CurrentRun.WaitAsync(ct);
    }

    [Fact(Timeout = 10_000)]
    public async Task Start_a_spot_test_offers_the_changes_that_are_off_instant_ones_first_and_starting_one_listens_for_the_hotkey()
    {
        var ct = TestContext.Current.CancellationToken;
        var spot = (await OpenAsync(ct)).Spot;
        Assert.True(spot.CanStart);
        Assert.False(spot.HasTest);
        Assert.False(_hotkey.Listening);

        await spot.PickAsync().WaitAsync(ct);

        Assert.True(spot.Picking);
        Assert.False(spot.CanStart);
        Assert.Equal(spot.Changes.OrderBy(c => c.NeedsRestart).Select(c => c.TweakId), spot.Changes.Select(c => c.TweakId));
        Assert.Contains(spot.Changes, c => c.NeedsRestart);
        var gameMode = Assert.Single(spot.Changes, c => c.TweakId == GameMode);
        Assert.Equal(("Keep Game Mode on", "Gaming", "Instant: the app switches it between runs and puts it back off after."),
            (gameMode.Name, gameMode.Where, gameMode.How));
        Assert.Equal("Needs a restart: three runs, then you switch it on and restart the PC, then three more.",
            spot.Changes.First(c => c.NeedsRestart).How);

        spot.SelectedChange = gameMode;
        await spot.StartAsync().WaitAsync(ct);

        Assert.False(spot.Picking);
        Assert.StartsWith("Started a spot test of 'Keep Game Mode on' in VALORANT:", spot.Message);
        Assert.True(_hotkey.Listening);
        Assert.False(spot.CanStart);
        var test = spot.Test!;
        Assert.Equal(("Keep Game Mode on", true), (test.Change, test.Running));
        Assert.Equal(
            [("Warm-up", "Off"), ("Run 2", "Off"), ("Run 3", "On"), ("Run 4", "Off"), ("Run 5", "On"), ("Run 6", "Off"), ("Run 7", "On")],
            test.Runs.Select(r => (r.Name, r.Side)));
        Assert.All(test.Runs, r => Assert.Equal("Not run yet", r.Text));
        Assert.Equal("Next: the warm-up run, which isn't counted, with the change off. Press the hotkey in the game to start it.", test.Next);
        Assert.Equal("Ctrl+Shift+F9", spot.Keys);
    }

    [Fact(Timeout = 10_000)]
    public async Task A_change_on_since_before_measuring_can_be_picked_and_is_switched_off_for_the_test_and_back_on_after()
    {
        var ct = TestContext.Current.CancellationToken;
        Assert.True(NewEngine().Apply(GameMode).Succeeded);
        var spot = (await OpenAsync(ct)).Spot;

        await spot.PickAsync().WaitAsync(ct);

        var gameMode = Assert.Single(spot.Changes, c => c.TweakId == GameMode);
        Assert.Equal("Instant, and on now: the app switches it off for the runs with it off, and back on after.", gameMode.How);
        spot.SelectedChange = gameMode;
        await spot.StartAsync().WaitAsync(ct);

        Assert.Contains("It's off now for the runs with it off, and comes back on after, as you have it.", spot.Message);
        Assert.Equal("Instant, and on now: the app switches it off for the runs with it off, and back on after.", spot.Test!.How);
        Assert.False(IsOn(GameMode));

        await spot.EndAsync().WaitAsync(ct);

        Assert.Equal("Ended the spot test of 'Keep Game Mode on' in VALORANT. The change is back on, as you had it.", spot.Message);
        Assert.True(IsOn(GameMode));
    }

    private bool IsOn(string tweakId) => NewEngine().ListTweaks().Single(t => t.Id == tweakId).State == TweakState.On;

    [Fact(Timeout = 10_000)]
    public async Task Cancel_closes_the_picker_and_starts_nothing()
    {
        var ct = TestContext.Current.CancellationToken;
        var spot = (await OpenAsync(ct)).Spot;
        await spot.PickAsync().WaitAsync(ct);

        spot.CancelPick();

        Assert.False(spot.Picking);
        Assert.True(spot.CanStart);
        Assert.False(_hotkey.Listening);
    }

    [Fact(Timeout = 10_000)]
    public async Task Each_press_of_the_hotkey_times_the_next_run_with_a_sound_as_it_starts_and_as_it_ends()
    {
        var ct = TestContext.Current.CancellationToken;
        var spot = await StartedAsync(ct);

        var started = _hotkey.Heard(SpotSound.RunStarted, ++_runs);
        _hotkey.Press();
        await started.WaitAsync(ct);
        Assert.Equal("The warm-up run is timing: stay in your spot until the sound at its end, in 60 seconds.", spot.Timing);
        // A second press while the run is timing changes nothing.
        _hotkey.Press();
        _capture.Play(FakeFrameCapture.Steady(140, TimeSpan.FromSeconds(60)));
        _clock.Advance(TimeSpan.FromSeconds(60));
        await spot.CurrentRun.WaitAsync(ct);

        Assert.Equal([SpotSound.RunStarted, SpotSound.RunEnded], _hotkey.Sounds);
        Assert.Null(spot.Timing);
        Assert.StartsWith("Warm-up done. It isn't counted.", spot.Message);
        Assert.Equal("140 fps average · warm-up, not counted", spot.Test!.Runs[0].Text);
        Assert.Equal("Next: run 2 of 7, with the change off. Press the hotkey in the game to start it.", spot.Test.Next);

        await RunAsync(spot, 100, ct);
        await RunAsync(spot, 108, ct);

        Assert.Equal(
            ["140 fps average · warm-up, not counted", "100 fps average, 100 fps 1% lows", "108 fps average, 108 fps 1% lows", "Not run yet"],
            spot.Test!.Runs.Take(4).Select(r => r.Text));
        Assert.Matches("^Started Today, .+ · 3 of 7 runs done$", spot.Test.Status);
    }

    [Fact(Timeout = 10_000)]
    public async Task A_press_that_cant_time_a_run_plays_the_not_counted_sound_and_says_why()
    {
        var ct = TestContext.Current.CancellationToken;
        var spot = await StartedAsync(ct);
        // The game closed: there is nothing to time.
        _events.Exit(1);

        _hotkey.Press();
        await spot.CurrentRun.WaitAsync(ct);

        Assert.Equal([SpotSound.NotCounted], _hotkey.Sounds);
        Assert.StartsWith("VALORANT isn't being measured right now, so run 1 wasn't timed.", spot.Message);
        Assert.Equal("Not run yet", spot.Test!.Runs[0].Text);
    }

    [Fact(Timeout = 10_000)]
    public async Task The_finished_test_shows_its_verdict_and_range_bars_stops_listening_and_a_far_off_run_can_run_again()
    {
        var ct = TestContext.Current.CancellationToken;
        var spot = await StartedAsync(ct);

        // Run 7 is far off the other runs with it on.
        foreach (var fps in new double[] { 140, 100, 108, 101, 110, 99, 130 })
            await RunAsync(spot, fps, ct);

        Assert.False(_hotkey.Listening);
        Assert.Contains("The spot test is done.", spot.Message);
        var test = spot.Test!;
        Assert.False(test.Running);
        Assert.Equal((PillLook.Better, "Average FPS up, 1% lows up, over 3 runs with the change off and 2 with it on."),
            (test.Pill!.Look, test.Reason));
        Assert.Equal(["Average FPS", "1% lows"], test.Ranges.Select(r => r.Label));
        Assert.Equal("100 → 109 fps", test.Ranges[0].Values);
        Assert.StartsWith("Bars show each way's slowest to fastest run", test.RangeNote);
        var far = test.Runs[6];
        Assert.Equal((true, true), (far.Flagged, far.CanRunAgain));
        Assert.Equal("130 fps average, 130 fps 1% lows · far off the other runs with the change on, so left out", far.Text);
        Assert.All(test.Runs.Take(6), r => Assert.False(r.CanRunAgain));
        Assert.True(spot.CanStart);

        await spot.RunAgainAsync(far).WaitAsync(ct);

        Assert.Equal("Run 7 goes again at the next press of the hotkey, with the change on, which is on now.", spot.Message);
        Assert.True(_hotkey.Listening);
        Assert.Equal((true, false), (spot.Test!.Running, spot.Test.Runs[6].CanRunAgain));
        Assert.EndsWith("runs again at the next press", spot.Test.Runs[6].Text);

        await RunAsync(spot, 109, ct);

        Assert.False(_hotkey.Listening);
        Assert.Equal("Average FPS up, 1% lows up, over 3 runs with the change off and 3 with it on.", spot.Test!.Reason);
    }

    [Fact(Timeout = 10_000)]
    public async Task End_stops_the_test_part_way_and_stops_listening_for_the_hotkey()
    {
        var ct = TestContext.Current.CancellationToken;
        var spot = await StartedAsync(ct);
        await RunAsync(spot, 140, ct);

        await spot.EndAsync().WaitAsync(ct);

        Assert.Equal("Ended the spot test of 'Keep Game Mode on' in VALORANT. The change is back off, as you had it.", spot.Message);
        Assert.False(_hotkey.Listening);
        // Ended part-way, it has no result to show.
        Assert.False(spot.HasTest);
        Assert.True(spot.CanStart);
    }

    [Fact(Timeout = 10_000)]
    public async Task When_another_program_has_the_hotkey_the_panel_says_so()
    {
        var ct = TestContext.Current.CancellationToken;
        _hotkey.Taken = true;

        var spot = await StartedAsync(ct);

        Assert.Equal(
            "Windows wouldn't give the app Ctrl+Shift+F9, most likely because another program uses it, so the hotkey can't start the runs. " +
            "Close that program and open this report again, or end the test.",
            spot.HotkeyProblem);
        Assert.True(spot.HasHotkeyProblem);
    }
}
