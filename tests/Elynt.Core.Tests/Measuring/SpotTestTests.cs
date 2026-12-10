using Elynt.Core.Games;
using Elynt.Core.Journal;
using Elynt.Core.Measuring;
using Elynt.Core.Registry;
using Elynt.Core.Tests.Profiles;
using Elynt.Core.Tweaks;
using Microsoft.Extensions.Time.Testing;

namespace Elynt.Core.Tests.Measuring;

/// <summary>
/// The spot test: 60-second runs in one spot of a game, each started by the hotkey, with a change off and then on,
/// through the Engine's commands over the session recorder's scripted capture and the fake clock.
/// </summary>
public sealed class SpotTestTests : IDisposable
{
    private const string User = "S-1-5-21-test";
    private const string Valorant = @"C:\Riot Games\VALORANT\live\VALORANT.exe";
    private static readonly string GameMode = GamingTweaks.GameModeOn.Id;

    private readonly FakeGameSources _pc = new FakeGameSources().File(Valorant);
    private readonly InMemoryGameStore _gameStore = new();
    private readonly InMemorySessionStore _sessions = new();
    private readonly Core.Profiles.InMemoryProfileStore _profiles = new();
    private readonly FakeRegistry _registry = new();
    private readonly FakeSystemInfo _system = new();
    private readonly ChangeJournal _journal = new(new InMemoryJournalStore());
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 10, 19, 0, 0, TimeSpan.Zero));
    private readonly FakeProcessEvents _events = new();
    private readonly FakeFrameCapture _capture = new();
    private readonly LiveFeed _live = new();
    private readonly SessionRecorder _recorder;

    public SpotTestTests()
    {
        _recorder = new SessionRecorder(_events, _capture, _ => NewEngine(), _clock, live: _live);
        Assert.True(NewEngine().AddGame(Valorant).Succeeded);
    }

    public void Dispose() => _recorder.Dispose();

    /// <summary>
    /// A fresh Engine over the same stores, as each pipe connection gets in the service, and as the service builds after
    /// a restart.
    /// </summary>
    private Engine NewEngine() => new(
        Catalogue.Default,
        new SystemAdapters(_registry, _system, Games: _pc),
        _journal,
        User,
        clock: _clock,
        gameStore: _gameStore,
        sessions: _sessions,
        profiles: _profiles,
        live: _live);

    [Fact]
    public void A_spot_test_of_an_instant_change_runs_a_warm_up_then_three_runs_off_and_three_on_in_turn()
    {
        var started = NewEngine().StartSpotTest(Valorant, GameMode);

        Assert.True(started.Succeeded, started.Message);
        var test = started.Test!;
        Assert.Equal((Valorant, "VALORANT", GameMode, "Keep Game Mode on", false), (test.GameId, test.Game, test.TweakId, test.Change, test.NeedsRestart));
        Assert.Equal(
            [(1, SpotSide.Off, true), (2, SpotSide.Off, false), (3, SpotSide.On, false), (4, SpotSide.Off, false),
             (5, SpotSide.On, false), (6, SpotSide.Off, false), (7, SpotSide.On, false)],
            test.Runs.Select(r => (r.Number, r.Side, r.WarmUp)));
    }

    [Fact(Timeout = 10_000)]
    public async Task Each_run_switches_the_change_on_only_for_the_runs_with_it_on_and_puts_it_back_after_the_last()
    {
        var ct = TestContext.Current.CancellationToken;
        NewEngine().StartSpotTest(Valorant, GameMode);
        _events.Start(1, Valorant, User);
        var onWhileRunning = new List<bool>();

        for (var run = 1; run <= 7; run++)
        {
            var running = NewEngine().RunSpotTestAsync(null, ct);
            onWhileRunning.Add(IsOn(GameMode));
            await PlayRunAsync(running, 100, ct);
        }

        Assert.Equal([false, false, true, false, true, false, true], onWhileRunning);
        Assert.False(IsOn(GameMode));
        Assert.Empty(_journal.OpenTemporary(User));
        Assert.False(Test().Running);
    }

    [Fact(Timeout = 10_000)]
    public async Task A_run_times_sixty_seconds_of_the_games_frames_from_the_press()
    {
        var ct = TestContext.Current.CancellationToken;
        NewEngine().StartSpotTest(Valorant, GameMode);
        _events.Start(1, Valorant, User);
        // Played before the press: not part of the run.
        _capture.Play(FakeFrameCapture.Steady(50, TimeSpan.FromSeconds(10)));

        var running = NewEngine().RunSpotTestAsync(null, ct);
        _capture.Play(FakeFrameCapture.Steady(120, TimeSpan.FromSeconds(30)));
        _clock.Advance(TimeSpan.FromSeconds(30));
        Assert.False(running.IsCompleted);
        _capture.Play(FakeFrameCapture.Steady(150, TimeSpan.FromSeconds(30)));
        _clock.Advance(TimeSpan.FromSeconds(30));
        var result = await running.WaitAsync(ct);
        // Played after the run ended: not part of it either.
        _capture.Play(FakeFrameCapture.Steady(50, TimeSpan.FromSeconds(10)));

        Assert.True(result.Succeeded, result.Message);
        var warmUp = result.Test!.Runs[0];
        Assert.Equal((_clock.GetUtcNow() - TimeSpan.FromSeconds(60), 135.0), (warmUp.RanAt, Math.Round(warmUp.AverageFps!.Value)));
    }

    [Theory(Timeout = 10_000)]
    [InlineData(new double[] { 108, 110, 109 }, Verdict.Better, "Average FPS up, 1% lows up")]
    [InlineData(new double[] { 100, 99, 101 }, Verdict.NoClearDifference, "No change bigger than the normal spread between runs")]
    [InlineData(new double[] { 102, 104, 103 }, Verdict.NotEnoughPlay,
        "Three runs each way can't settle a difference this small. Run the test again, standing still in the same spot")]
    public async Task Once_every_run_is_done_the_runs_with_it_on_are_judged_against_those_with_it_off_by_the_verdicts_rules(
        double[] on, Verdict verdict, string reason)
    {
        var result = await PlayTestAsync(TestContext.Current.CancellationToken, 140, 100, on[0], 101, on[1], 99, on[2]);

        Assert.Contains("The spot test is done.", result.Message);
        var compared = result.Test!.Result!;
        Assert.Equal((verdict, reason, 3, 3), (compared.Verdict, compared.Reason, compared.OffRuns, compared.OnRuns));
    }

    [Fact(Timeout = 10_000)]
    public async Task The_result_shows_the_middle_run_and_the_lowest_and_highest_each_way()
    {
        var result = await PlayTestAsync(TestContext.Current.CancellationToken, 140, 100, 108, 101, 110, 99, 109);

        // Each run's average FPS is its rate ÷ 1.02, and its 1% lows half its rate.
        var fps = result.Test!.Result!.AverageFps!;
        Assert.Equal((98.0, 97.0, 99.0, 107.0, 106.0, 108.0), Rounded(fps.Before, fps.BeforeLow, fps.BeforeHigh, fps.After, fps.AfterLow, fps.AfterHigh));
        var lows = result.Test.Result.P1Fps!;
        Assert.Equal((50.0, 54.5), (Math.Round(lows.Before, 1), Math.Round(lows.After, 1)));
    }

    [Fact(Timeout = 10_000)]
    public async Task A_run_far_off_the_others_its_way_is_flagged_and_left_out_and_running_it_again_replaces_it()
    {
        var ct = TestContext.Current.CancellationToken;
        // The last run with the change on came out 10% faster than the other two: something else changed in it.
        var done = await PlayTestAsync(ct, 140, 100, 101, 100, 102, 99, 112);

        Assert.Equal([7], done.Test!.Runs.Where(r => r.Flagged).Select(r => r.Number));
        Assert.Contains("Run 7 is far off the other runs with the change on, so it's left out of the result. You can run it again.", done.Message);
        Assert.Equal((3, 2), (done.Test.Result!.OffRuns, done.Test.Result.OnRuns));

        var again = NewEngine().RunSpotTestAgain(Valorant, 7);

        Assert.True(again.Succeeded, again.Message);
        Assert.Equal("Run 7 goes again at the next press of the hotkey, with the change on, which is on now.", again.Message);
        Assert.Equal((true, 7), (again.Test!.Running, again.Test.NextRun?.Number));
        Assert.True(IsOn(GameMode));
        await PlayRunAsync(NewEngine().RunSpotTestAsync(null, ct), 101, ct);
        var test = Test();
        Assert.Equal((false, 3, 3), (test.Running, test.Result!.OffRuns, test.Result.OnRuns));
        Assert.DoesNotContain(test.Runs, r => r.Flagged);
        Assert.False(IsOn(GameMode));
    }

    [Fact]
    public void Only_a_flagged_run_can_be_run_again()
    {
        NewEngine().StartSpotTest(Valorant, GameMode);

        var again = NewEngine().RunSpotTestAgain(Valorant, 3);

        Assert.Equal((false, "Run 3 isn't flagged, so there is nothing to run again."), (again.Succeeded, again.Message));
    }

    [Fact(Timeout = 10_000)]
    public async Task The_window_is_told_as_each_run_starts_and_ends_for_its_sounds()
    {
        var ct = TestContext.Current.CancellationToken;
        NewEngine().StartSpotTest(Valorant, GameMode);
        _events.Start(1, Valorant, User);
        var told = new List<SpotRunProgress>();

        var running = NewEngine().RunSpotTestAsync(new Collect<SpotRunProgress>(told), ct);
        Assert.Equal([new SpotRunProgress(1, 7, SpotSide.Off, WarmUp: true, Ended: false)], told);
        await PlayRunAsync(running, 100, ct);

        Assert.Equal(new SpotRunProgress(1, 7, SpotSide.Off, WarmUp: true, Ended: true), told[^1]);
        Assert.Equal(2, told.Count);
    }

    [Fact(Timeout = 10_000)]
    public async Task A_press_while_the_game_isnt_being_measured_runs_nothing()
    {
        NewEngine().StartSpotTest(Valorant, GameMode);

        var result = await NewEngine().RunSpotTestAsync(null, TestContext.Current.CancellationToken);

        Assert.Equal(
            (false, "VALORANT isn't being measured right now, so run 1 wasn't timed. Start the game, go to your spot, and press the hotkey in the game again."),
            (result.Succeeded, result.Message));
        Assert.False(Test().Runs[0].Done);
    }

    [Fact(Timeout = 10_000)]
    public async Task A_run_the_game_stopped_drawing_in_isnt_counted_and_the_next_press_runs_it_again()
    {
        var ct = TestContext.Current.CancellationToken;
        NewEngine().StartSpotTest(Valorant, GameMode);
        _events.Start(1, Valorant, User);
        var running = NewEngine().RunSpotTestAsync(null, ct);

        _capture.Play([.. FakeFrameCapture.Steady(100, TimeSpan.FromSeconds(20)), .. FakeFrameCapture.Gap(TimeSpan.FromSeconds(5)),
            .. FakeFrameCapture.Steady(100, TimeSpan.FromSeconds(35))]);
        _clock.Advance(TimeSpan.FromSeconds(60));
        var result = await running.WaitAsync(ct);

        Assert.Equal((false, "Run 1 wasn't counted: VALORANT stopped drawing frames for over a second (a loading screen, or switching " +
            "away from the game). Press the hotkey in the game to run it again."), (result.Succeeded, result.Message));
        Assert.Equal(1, Test().NextRun?.Number);
    }

    [Fact(Timeout = 10_000)]
    public async Task A_run_the_game_closed_during_isnt_counted()
    {
        var ct = TestContext.Current.CancellationToken;
        NewEngine().StartSpotTest(Valorant, GameMode);
        _events.Start(1, Valorant, User);
        var running = NewEngine().RunSpotTestAsync(null, ct);

        _capture.Play(FakeFrameCapture.Steady(100, TimeSpan.FromSeconds(20)));
        _events.Exit(1);
        var result = await running.WaitAsync(ct);

        Assert.Equal((false, "Run 1 wasn't counted: VALORANT closed before it ended. Press the hotkey in the game to run it again."),
            (result.Succeeded, result.Message));
    }

    [Fact(Timeout = 10_000)]
    public async Task Ending_a_test_part_way_puts_the_change_back_off_and_the_hotkey_runs_nothing_more()
    {
        var ct = TestContext.Current.CancellationToken;
        NewEngine().StartSpotTest(Valorant, GameMode);
        _events.Start(1, Valorant, User);
        await PlayRunAsync(NewEngine().RunSpotTestAsync(null, ct), 140, ct);
        await PlayRunAsync(NewEngine().RunSpotTestAsync(null, ct), 100, ct);
        Assert.True(IsOn(GameMode));

        var ended = NewEngine().EndSpotTest();

        Assert.Equal((true, "Ended the spot test of 'Keep Game Mode on' in VALORANT. The change is back off, as you had it."), (ended.Succeeded, ended.Message));
        Assert.False(IsOn(GameMode));
        Assert.Empty(_journal.OpenTemporary(User));
        Assert.Null(NewEngine().GetGameReport(Valorant).SpotTest);
        Assert.Null(NewEngine().ListResults().SpotTest);
        Assert.False((await NewEngine().RunSpotTestAsync(null, ct)).Succeeded);
    }

    [Fact(Timeout = 10_000)]
    public async Task A_change_that_cant_be_switched_back_off_as_the_test_ends_says_so()
    {
        var ct = TestContext.Current.CancellationToken;
        NewEngine().StartSpotTest(Valorant, GameMode);
        _events.Start(1, Valorant, User);
        await PlayRunAsync(NewEngine().RunSpotTestAsync(null, ct), 140, ct);
        await PlayRunAsync(NewEngine().RunSpotTestAsync(null, ct), 100, ct);
        _registry.FailOnceAfter(0);

        var ended = NewEngine().EndSpotTest();

        Assert.StartsWith("Ended the spot test of 'Keep Game Mode on' in VALORANT. Keep Game Mode on couldn't be switched back off: ", ended.Message);
        Assert.True(IsOn(GameMode));
    }

    [Fact]
    public void The_changes_offered_are_the_instant_ones_first_on_now_too_then_those_that_need_a_restart_and_are_off()
    {
        Assert.True(NewEngine().Apply(GamingTweaks.MultiplaneOverlayOff.Id).Succeeded);
        // The app's own change, on now: the test switches it off for the runs with it off.
        Assert.True(NewEngine().Apply(GameMode).Succeeded);

        var changes = NewEngine().ListSpotTestChanges(Valorant);

        var gameMode = Assert.Single(changes, c => c.TweakId == GameMode);
        Assert.Equal(("Keep Game Mode on", "Gaming", false, true), (gameMode.Name, gameMode.Where[..6], gameMode.NeedsRestart, gameMode.OnNow));
        Assert.True(Assert.Single(changes, c => c.TweakId == GamingTweaks.HardwareGpuSchedulingOn.Id).NeedsRestart);
        Assert.Equal(changes.OrderBy(c => c.NeedsRestart).Select(c => c.TweakId), changes.Select(c => c.TweakId));
        // On already, can't be undone, set for one game at a time, or a Security change the test would switch by itself.
        Assert.DoesNotContain(changes, c => c.TweakId == GamingTweaks.MultiplaneOverlayOff.Id
            || Catalogue.Default.Get(c.TweakId) is { Reversibility: Reversibility.Destructive } or { PerGame: true }
            || (!c.NeedsRestart && Catalogue.Default.Get(c.TweakId).Section == Sections.Security));
    }

    [Fact(Timeout = 10_000)]
    public async Task An_instant_change_on_now_is_switched_off_for_the_runs_with_it_off_and_back_on_as_the_users_own_after_the_last()
    {
        var ct = TestContext.Current.CancellationToken;
        // Made before measuring began, so only a spot test or an on-off test can check it.
        Assert.True(NewEngine().Apply(GameMode).Succeeded);

        var started = NewEngine().StartSpotTest(Valorant, GameMode);

        Assert.True(started.Succeeded, started.Message);
        Assert.Contains("It's off now for the runs with it off, and comes back on after, as you have it.", started.Message);
        Assert.True(started.Test!.WasOn);
        Assert.False(IsOn(GameMode));
        _events.Start(1, Valorant, User);
        var onWhileRunning = new List<bool>();
        SpotTestResult? last = null;
        for (var run = 1; run <= 7; run++)
        {
            var running = NewEngine().RunSpotTestAsync(null, ct);
            onWhileRunning.Add(IsOn(GameMode));
            last = await PlayRunAsync(running, 100, ct);
        }

        Assert.Equal([false, false, true, false, true, false, true], onWhileRunning);
        Assert.EndsWith("The spot test is done. The change is back on, as you had it.", last!.Message);
        Assert.True(IsOn(GameMode));
        // The user's own change again, not one a game's profile puts back.
        Assert.Empty(_journal.OpenTemporary(User));
        Assert.False(Test().Running);
    }

    [Fact(Timeout = 10_000)]
    public async Task Ending_a_test_of_a_change_on_now_part_way_puts_it_back_on_as_the_user_had_it()
    {
        var ct = TestContext.Current.CancellationToken;
        Assert.True(NewEngine().Apply(GameMode).Succeeded);
        NewEngine().StartSpotTest(Valorant, GameMode);
        _events.Start(1, Valorant, User);
        await PlayRunAsync(NewEngine().RunSpotTestAsync(null, ct), 140, ct);
        await PlayRunAsync(NewEngine().RunSpotTestAsync(null, ct), 100, ct);

        var ended = NewEngine().EndSpotTest();

        Assert.Equal((true, "Ended the spot test of 'Keep Game Mode on' in VALORANT. The change is back on, as you had it."), (ended.Succeeded, ended.Message));
        Assert.True(IsOn(GameMode));
        Assert.Empty(_journal.OpenTemporary(User));
    }

    [Fact]
    public void A_change_set_by_windows_rather_than_the_app_isnt_spot_tested_since_the_app_cant_switch_it_off()
    {
        foreach (var step in GamingTweaks.GameModeOn.Steps.OfType<RegistryValueStep>())
            _registry.SetValue(step.Location, step.Desired);

        var started = NewEngine().StartSpotTest(Valorant, GameMode);

        Assert.Equal((false, "'Keep Game Mode on' is on, set by Windows or another program rather than by this app, so the app can't " +
            "switch it off for the runs with it off. Nothing was changed."), (started.Succeeded, started.Message));
        Assert.True(IsOn(GameMode));
        Assert.Null(NewEngine().GetGameReport(Valorant).SpotTest);
    }

    [Fact]
    public void A_change_that_needs_a_restart_and_is_on_already_isnt_spot_tested_since_its_test_starts_with_it_off()
    {
        var hags = GamingTweaks.HardwareGpuSchedulingOn.Id;
        Assert.True(NewEngine().Apply(hags).Succeeded);

        var started = NewEngine().StartSpotTest(Valorant, hags);

        Assert.Equal((false, "'Turn on hardware-accelerated GPU scheduling (HAGS)' is on now. It needs a restart, so its spot test starts " +
            "with it off, to compare runs before and after you switch it on. Undo it on its page and restart first, or pick another " +
            "change. Nothing was changed."), (started.Succeeded, started.Message));
        Assert.Null(NewEngine().GetGameReport(Valorant).SpotTest);
    }

    [Fact]
    public void A_change_in_the_games_profile_isnt_spot_tested_since_the_profile_switches_it_on_with_the_game()
    {
        Assert.True(NewEngine().SaveProfile(new Core.Profiles.GameProfile(Valorant) { TweakIds = [GameMode] }).Succeeded);

        var started = NewEngine().StartSpotTest(Valorant, GameMode);

        Assert.Equal((false, "'Keep Game Mode on' is in VALORANT's per-game profile, which switches it on whenever the game runs, so a " +
            "spot test can't switch it off. Take it out of the profile first. Nothing was changed."), (started.Succeeded, started.Message));
    }

    [Fact]
    public void One_spot_test_runs_at_a_time()
    {
        Assert.True(NewEngine().StartSpotTest(Valorant, GameMode).Succeeded);

        var second = NewEngine().StartSpotTest(Valorant, GamingTweaks.HardwareGpuSchedulingOn.Id);

        Assert.Equal((false, "A spot test of 'Keep Game Mode on' in VALORANT is running. End it before starting another. Nothing was changed."),
            (second.Succeeded, second.Message));
    }

    [Fact(Timeout = 10_000)]
    public async Task A_change_that_needs_a_restart_gets_three_runs_then_the_users_change_and_a_restart_then_three_more()
    {
        var ct = TestContext.Current.CancellationToken;
        var hags = GamingTweaks.HardwareGpuSchedulingOn.Id;
        const string name = "'Turn on hardware-accelerated GPU scheduling (HAGS)'";

        var started = NewEngine().StartSpotTest(Valorant, hags);

        Assert.True(started.Succeeded, started.Message);
        Assert.Equal(
            [(1, SpotSide.Off, false), (2, SpotSide.Off, false), (3, SpotSide.Off, false), (4, SpotSide.On, false), (5, SpotSide.On, false), (6, SpotSide.On, false)],
            started.Test!.Runs.Select(r => (r.Number, r.Side, r.WarmUp)));
        _events.Start(1, Valorant, User);
        foreach (var fps in new[] { 100, 101, 99 })
            await PlayRunAsync(NewEngine().RunSpotTestAsync(null, ct), fps, ct);

        Assert.True(Test().MakeTheChange);
        Assert.Equal($"Next: switch on {name} on its page and restart the PC. Then press the hotkey in the game for run 4 of 6.", Test().Next);
        Assert.Equal($"Switch on {name} on its page and restart the PC first, then press the hotkey in the game for run 4. Nothing was measured.",
            (await NewEngine().RunSpotTestAsync(null, ct)).Message);

        // The user makes the change, which takes effect once the PC restarts.
        Assert.True(NewEngine().Apply(hags).Succeeded);
        Assert.Equal($"Next: restart the PC so {name} takes effect. Then press the hotkey in the game for run 4 of 6.", Test().Next);
        Assert.Equal($"Restart the PC first: {name} takes effect after a restart. Then press the hotkey in the game for run 4. Nothing was measured.",
            (await NewEngine().RunSpotTestAsync(null, ct)).Message);

        // The restart: Windows starts again, then the game, and the service reads where the test is from its files.
        _events.Exit(1);
        _clock.Advance(TimeSpan.FromMinutes(2));
        _system.BootTime = _clock.GetUtcNow();
        _clock.Advance(TimeSpan.FromMinutes(3));
        _events.Start(2, Valorant, User);
        Assert.Equal((false, "Next: run 4 of 6, with the change on. Press the hotkey in the game to start it."), (Test().MakeTheChange, Test().Next));
        foreach (var fps in new[] { 110, 109, 108 })
            await PlayRunAsync(NewEngine().RunSpotTestAsync(null, ct), fps, ct);

        var done = Test();
        Assert.Equal((false, Verdict.Better), (done.Running, done.Result!.Verdict));
        // The user's own change: it stays, for them to keep or undo.
        Assert.True(IsOn(hags));
    }

    [Fact]
    public void A_play_session_a_spot_test_ran_during_is_left_out_of_before_and_after()
    {
        PlaySession(100);
        PlaySession(101);
        PlaySession(99);
        Assert.True(NewEngine().Apply(GamingTweaks.MultiplaneOverlayOff.Id).Succeeded);
        PlaySession(100);
        PlaySession(101);
        Assert.True(NewEngine().StartSpotTest(Valorant, GameMode).Succeeded);

        PlaySession(140);

        var report = NewEngine().GetGameReport(Valorant);
        Assert.Equal(["A spot test of 'Keep Game Mode on' was running"], report.Sessions[0].Marks);
        Assert.Equal(2, report.Comparisons[0].After.Sessions);
    }

    [Fact(Timeout = 10_000)]
    public async Task The_change_on_for_the_next_run_stays_on_as_the_window_connects_again_and_goes_back_off_after_a_restart()
    {
        var ct = TestContext.Current.CancellationToken;
        NewEngine().StartSpotTest(Valorant, GameMode);
        _events.Start(1, Valorant, User);
        await PlayRunAsync(NewEngine().RunSpotTestAsync(null, ct), 140, ct);
        await PlayRunAsync(NewEngine().RunSpotTestAsync(null, ct), 100, ct);
        Assert.True(IsOn(GameMode));

        // Each connection from the window puts back per-game profile changes left behind: the test's isn't one.
        var connected = NewEngine().RecoverTemporaryChanges();

        Assert.Equal((true, "No per-game profile changes were left behind."), (connected.Succeeded, connected.Message));
        Assert.True(IsOn(GameMode));

        // A restart puts it back like any change left behind, and the next run switches it on again.
        _clock.Advance(TimeSpan.FromMinutes(1));
        _system.BootTime = _clock.GetUtcNow();
        _clock.Advance(TimeSpan.FromMinutes(1));
        Assert.True(NewEngine().RecoverTemporaryChanges().Succeeded);
        Assert.False(IsOn(GameMode));
        var running = NewEngine().RunSpotTestAsync(null, ct);
        Assert.True(IsOn(GameMode));
        await PlayRunAsync(running, 110, ct);
    }

    /// <summary>A whole play session of VALORANT: its warm-up, then 7 minutes at about <paramref name="fps"/>.</summary>
    private void PlaySession(double fps)
    {
        var rows = FakeFrameCapture.Session(fps, fps * 0.7, TimeSpan.FromMinutes(7)).ToList();
        _capture.Next(rows);
        _events.Start(++_pid, Valorant, User);
        _clock.Advance(TimeSpan.FromMilliseconds(rows.Sum(f => f.FrameTimeMs)));
        _events.Exit(_pid);
        _clock.Advance(TimeSpan.FromHours(20));
    }

    private int _pid = 100;

    /// <summary>Starts a spot test of Game Mode in VALORANT and plays each run at its rate in turn.</summary>
    private async Task<SpotTestResult> PlayTestAsync(CancellationToken ct, params double[] fps)
    {
        NewEngine().StartSpotTest(Valorant, GameMode);
        _events.Start(1, Valorant, User);
        SpotTestResult? result = null;
        foreach (var rate in fps)
            result = await PlayRunAsync(NewEngine().RunSpotTestAsync(null, ct), rate, ct);
        return result!;
    }

    private static (double, double, double, double, double, double) Rounded(double a, double b, double c, double d, double e, double f) =>
        (Math.Round(a), Math.Round(b), Math.Round(c), Math.Round(d), Math.Round(e), Math.Round(f));

    /// <summary>Plays a run's 60 seconds at <paramref name="fps"/>, with 1 frame in 50 at half the rate, and waits for its answer.</summary>
    private async Task<SpotTestResult> PlayRunAsync(Task<SpotTestResult> running, double fps, CancellationToken ct)
    {
        _capture.Play(FakeFrameCapture.Steady(fps, TimeSpan.FromSeconds(60), (i, f) => i % 50 == 25 ? f with { FrameTimeMs = 2000 / fps, DisplayedTimeMs = 2000 / fps } : f));
        _clock.Advance(TimeSpan.FromSeconds(60));
        var result = await running.WaitAsync(ct);
        Assert.True(result.Succeeded, result.Message);
        return result;
    }

    private bool IsOn(string tweakId) => NewEngine().ListTweaks().Single(t => t.Id == tweakId).State == TweakState.On;

    /// <summary>The account's newest spot test, as the game's report shows it.</summary>
    private SpotTest Test() => NewEngine().GetGameReport(Valorant).SpotTest!;

    /// <summary>Keeps what the command reports, in order, as it reports it.</summary>
    private sealed class Collect<T>(List<T> into) : IProgress<T>
    {
        public void Report(T value) => into.Add(value);
    }
}
