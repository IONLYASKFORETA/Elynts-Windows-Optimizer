using Elynt.Core.Drivers;
using Elynt.Core.Games;
using Elynt.Core.Journal;
using Elynt.Core.Measuring;
using Elynt.Core.Power;
using Elynt.Core.Profiles;
using Elynt.Core.Tests.Profiles;
using Elynt.Core.Tweaks;
using Microsoft.Extensions.Time.Testing;

namespace Elynt.Core.Tests.Measuring;

/// <summary>
/// On-off tests: a game's per-game profile switching one instant change on in random play sessions and off in the
/// rest. The profile runner and the session recorder follow the same fake process events, as in the service, and the
/// random source is seeded, so the same sessions are on on every run.
/// </summary>
public sealed class OnOffTestTests : IDisposable
{
    private const string User = "S-1-5-21-test";
    private const string Valorant = @"C:\Riot Games\VALORANT\live\VALORANT.exe";
    private const string Cs2 = @"C:\Steam\steamapps\common\Counter-Strike Global Offensive\game\bin\win64\cs2.exe";

    /// <summary>The change under test: instant, and easy to see on the fake power plans.</summary>
    private static readonly TweakDefinition Plan = GamingTweaks.HighPerformancePlan;

    private readonly FakeGameSources _pc = new FakeGameSources().File(Valorant).Version(Valorant, "9.11.0.2735");
    private readonly FakeSystemInfo _windows = new() { OsBuild = "26100.4652" };
    private readonly FakeDriverInventory _gpus = new()
    {
        Adapters = [new DisplayAdapter("NVIDIA GeForce RTX 3080", @"PCI\VEN_10DE&DEV_2206", "32.0.15.9174")],
    };
    private readonly FakeRegistry _registry = new();
    private readonly FakePowerPlans _power = new();
    private readonly FakeProcesses _processes = new();
    private readonly FakeTimerResolution _timer = new();
    private readonly InMemoryGameStore _gameStore = new();
    private readonly InMemorySessionStore _sessions = new();
    private readonly InMemoryProfileStore _profiles = new();
    private readonly ChangeJournal _journal = new(new InMemoryJournalStore());
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 11, 2, 19, 0, 0, TimeSpan.Zero));
    private readonly Random _random = new(7);
    private readonly FakeProcessEvents _events = new();
    private readonly ProfileNotes _notes = new();
    private readonly ChangeAwareCapture _capture;
    private readonly ProfileRunner _runner;
    private readonly SessionRecorder _recorder;
    private int _nextPid = 100;

    public OnOffTestTests()
    {
        _capture = new ChangeAwareCapture(() => _power.Active == PowerPlans.HighPerformance);
        // The runner first, as in the service, so a profile's changes are made before the capture starts.
        _runner = new ProfileRunner(_events, EngineFor, _notes, _clock);
        _recorder = new SessionRecorder(_events, _capture, EngineFor, _clock);
        Assert.True(Engine.AddGame(Valorant).Succeeded);
    }

    public void Dispose()
    {
        _recorder.Dispose();
        _runner.Dispose();
    }

    private Engine Engine => EngineFor(User);

    private Engine EngineFor(string user) => new(
        Catalogue.Default,
        new SystemAdapters(_registry, _windows, Games: _pc, Drivers: new DriverAdapters(
            _gpus, [], Path.GetTempPath(), new FakeDownloader(), new FakeSignatureVerifier(), new FakeInstallerRunner()))
        {
            Power = _power,
            Processes = _processes,
            Timer = _timer,
        },
        _journal,
        user,
        clock: _clock,
        gameStore: _gameStore,
        profiles: _profiles,
        profileNotes: _notes,
        sessions: _sessions,
        random: _random);

    /// <summary>Plays <paramref name="count"/> sessions of the game, each its warm-up and then <paramref name="minutes"/> of play, a day apart.</summary>
    private void Play(int count = 1, int minutes = 3, string exe = Valorant)
    {
        for (var i = 0; i < count; i++)
        {
            var pid = Launch(minutes, exe);
            Close(pid);
            _clock.Advance(TimeSpan.FromDays(1));
        }
    }

    /// <summary>Plays sessions until the test ends, at most 40; returns how many it took.</summary>
    private int PlayUntilTheTestEnds(int minutes = 7)
    {
        for (var played = 1; played <= 40; played++)
        {
            Play(minutes: minutes);
            if (Engine.ListOnOffTests().Count == 0)
                return played;
        }
        throw new InvalidOperationException("The on-off test never ended.");
    }

    /// <summary>The game starts and plays its warm-up and <paramref name="minutes"/>, and is still running.</summary>
    private int Launch(int minutes = 3, string exe = Valorant)
    {
        var pid = _nextPid++;
        _capture.Minutes = minutes;
        _processes.Run(exe, pid);
        _events.Start(pid, exe, User);
        _clock.Advance(SessionCutter.WarmUp + TimeSpan.FromMinutes(minutes) + TimeSpan.FromSeconds(1));
        return pid;
    }

    /// <summary>Plays sessions with the change off until one starts with it on, and leaves that one running.</summary>
    private int LaunchAnOnSession()
    {
        for (var tries = 0; tries < 20; tries++)
        {
            var pid = Launch();
            if (_capture.WasOn[^1])
                return pid;
            Close(pid);
            _clock.Advance(TimeSpan.FromDays(1));
        }
        throw new InvalidOperationException("No session drew the change on.");
    }

    /// <summary>The game closes, and its profile is undone once the grace period has passed.</summary>
    private void Close(int pid)
    {
        _processes.Exit(pid);
        _events.Exit(pid);
        _clock.Advance(ProfileRunner.Grace + TimeSpan.FromSeconds(1));
    }

    private OnOffTestView Running() => Assert.Single(Engine.ListOnOffTests());

    [Fact]
    public void Starting_a_test_creates_the_games_profile_and_each_session_switches_the_change_on_or_off_at_random()
    {
        var started = Engine.StartOnOffTest(Valorant, Plan.Id);

        Assert.True(started.Succeeded, started.Message);
        Assert.Contains("off in the rest", started.Message);
        Assert.Equal(Plan.Id, Engine.ProfileFor(Valorant)?.OnOffTest?.TweakId);

        Play(count: 8);

        // Seed 7 draws this order; the change was on in exactly the sessions the test counts as on.
        Assert.Equal([false, true, false, false, true, false, false, false], _capture.WasOn);
        var test = Running();
        Assert.Equal((Plan.Id, 2, 6), (test.TweakId, test.On.Sessions, test.Off.Sessions));
        Assert.Equal((6, 18), (test.On.Minutes, test.Off.Minutes));
        // A temporary change: back as it was once each game closed, with nothing new for the user to undo.
        Assert.Equal(PowerPlans.Balanced, _power.Active);
        Assert.False(Engine.ListTweaks().Single(t => t.Id == Plan.Id).CanUndo);
    }

    [Fact]
    public void The_change_is_on_only_while_an_on_session_plays_and_a_crash_mid_game_still_puts_it_back()
    {
        Assert.True(Engine.StartOnOffTest(Valorant, Plan.Id).Succeeded);

        var pid = LaunchAnOnSession();
        Assert.Equal(PowerPlans.HighPerformance, _power.Active);
        Close(pid);
        Assert.Equal(PowerPlans.Balanced, _power.Active);

        // The service stops mid-game in another session with it on; its next start undoes what was left behind.
        _clock.Advance(TimeSpan.FromDays(1));
        LaunchAnOnSession();
        var recovered = Engine.RecoverTemporaryChanges();

        Assert.True(recovered.Succeeded, recovered.Message);
        Assert.Equal(PowerPlans.Balanced, _power.Active);
        Assert.NotNull(Engine.ProfileFor(Valorant)?.OnOffTest);
    }

    [Fact]
    public void A_session_where_another_games_profile_was_in_charge_doesnt_count()
    {
        // CS2 isn't measured, but its profile takes charge when it starts first.
        Assert.True(Engine.SaveProfile(new GameProfile(Cs2) { TweakIds = [GamingTweaks.GameModeOn.Id] }).Succeeded);
        Assert.True(Engine.StartOnOffTest(Valorant, Plan.Id).Succeeded);
        Play();

        var cs2 = Launch(exe: Cs2);
        Play(count: 3);
        Close(cs2);

        Assert.Equal(1, Running().Sessions);
        // VALORANT's profile never ran, so the change stayed as the user has it.
        Assert.Equal([false, false, false], _capture.WasOn[1..]);
        Assert.Equal(4, Engine.GetGameReport(Valorant).Sessions.Count);
    }

    [Fact]
    public void Windows_driver_and_game_updates_dont_restart_the_test()
    {
        _capture.On = (150, 115);
        Assert.True(Engine.StartOnOffTest(Valorant, Plan.Id).Succeeded);
        Play(count: 3, minutes: 7);

        _windows.OsBuild = "26100.4946";
        _gpus.Adapters = [new DisplayAdapter("NVIDIA GeForce RTX 3080", @"PCI\VEN_10DE&DEV_2206", "32.0.15.9502")];
        _pc.Version(Valorant, "9.12.0.2810");
        var played = 3 + PlayUntilTheTestEnds();

        // Every session counted, on both sides of the updates, and the verdict is still given.
        var test = Assert.Single(Engine.GetGameReport(Valorant).OnOffTests);
        Assert.Equal(played, test.Sessions);
        Assert.Equal(Verdict.Better, test.Result?.Verdict);
    }

    [Fact]
    public void The_test_ends_with_a_verdict_once_both_sides_reach_the_minimum_and_puts_the_change_back()
    {
        _capture.On = (150, 115);
        Assert.True(Engine.StartOnOffTest(Valorant, Plan.Id).Succeeded);
        _notes.Take(User);

        PlayUntilTheTestEnds();

        var test = Assert.Single(Engine.GetGameReport(Valorant).OnOffTests);
        Assert.False(test.Running);
        var result = test.Result!;
        Assert.Equal(Verdict.Better, result.Verdict);
        Assert.StartsWith("1% lows up", result.Reason);
        Assert.Equal([new ComparedChange(Plan.Id, Plan.Name)], result.Changes);
        // It ended at the first session that gave both sides the minimum: 3 sessions and 20 minutes each.
        Assert.True(result.Before.Sessions >= 3 && result.After.Sessions >= 3);
        Assert.True(result.Before.Sessions == 3 || result.After.Sessions == 3);
        // The change is back as the user had it, the profile stays without the test, and a tray note tells the verdict.
        Assert.Equal(PowerPlans.Balanced, _power.Active);
        Assert.Null(Engine.ProfileFor(Valorant)?.OnOffTest);
        Assert.NotNull(Engine.ProfileFor(Valorant));
        var note = Assert.Single(_notes.Take(User), n => n.Title.StartsWith("On-off test finished", StringComparison.Ordinal));
        Assert.StartsWith($"{Plan.Name}: better with it on (1% lows up", note.Message);
        Assert.Equal(Valorant, note.GameId);
    }

    [Fact]
    public void While_it_runs_the_test_says_about_how_many_sessions_it_needs()
    {
        Assert.True(Engine.StartOnOffTest(Valorant, Plan.Id).Succeeded);
        // At least 3 a side before any play.
        Assert.Equal((0, 6), (Running().Sessions, Running().AboutSessions));

        // 3-minute sessions: 7 a side make 20 minutes. Seed 7 drew 2 on and 6 off, so the on side needs 5 more, about 10.
        Play(count: 8);

        Assert.Equal((8, 18), (Running().Sessions, Running().AboutSessions));
    }

    [Fact]
    public void Stopping_between_games_ends_the_test_and_keeps_the_change_off_as_the_user_had_it()
    {
        Assert.True(Engine.StartOnOffTest(Valorant, Plan.Id).Succeeded);
        Play(count: 2);

        var stopped = Engine.StopOnOffTest(Valorant);

        Assert.True(stopped.Succeeded, stopped.Message);
        Assert.Contains("off again, as you had it", stopped.Message);
        Assert.Equal(PowerPlans.Balanced, _power.Active);
        Assert.Null(Engine.ProfileFor(Valorant)?.OnOffTest);
        Play();
        Assert.False(_capture.WasOn[^1]);
        // Its play so far stays on Results, as a test stopped early.
        var test = Assert.Single(Engine.GetGameReport(Valorant).OnOffTests);
        Assert.Equal((false, 2, Verdict.NotEnoughPlay), (test.Running, test.Sessions, test.Result?.Verdict));
        Assert.Equal("Stopped before both sides had enough play", test.Result?.Reason);
    }

    [Fact]
    public void Stopping_mid_game_switches_off_only_the_tests_change()
    {
        Assert.True(Engine.SaveProfile(new GameProfile(Valorant) { TweakIds = [GamingTweaks.GameModeOn.Id] }).Succeeded);
        Assert.True(Engine.StartOnOffTest(Valorant, Plan.Id).Succeeded);
        var pid = LaunchAnOnSession();

        Assert.True(Engine.StopOnOffTest(Valorant).Succeeded);

        Assert.Equal(PowerPlans.Balanced, _power.Active);
        Assert.Equal(TweakState.On, Tweak(GamingTweaks.GameModeOn).State);
        Close(pid);
        Assert.Equal(TweakState.Off, Tweak(GamingTweaks.GameModeOn).State);
    }

    [Fact]
    public void A_change_that_cant_be_switched_back_off_as_the_test_stops_mid_game_says_so()
    {
        Assert.True(Engine.StartOnOffTest(Valorant, Plan.Id).Succeeded);
        LaunchAnOnSession();
        _power.Remove(PowerPlans.Balanced);

        var stopped = Engine.StopOnOffTest(Valorant);

        Assert.False(stopped.Succeeded);
        Assert.StartsWith("Stopped the on-off test of Use the High performance power plan in VALORANT. Use the High performance power " +
            "plan couldn't be switched back off: ", stopped.Message);
        Assert.Equal(PowerPlans.HighPerformance, _power.Active);
    }

    [Fact]
    public void A_change_the_user_has_on_is_off_while_the_test_runs_and_on_again_once_it_stops()
    {
        Assert.True(Engine.Apply(Plan.Id).Succeeded);

        var started = Engine.StartOnOffTest(Valorant, Plan.Id);

        Assert.True(started.Succeeded, started.Message);
        Assert.Equal(PowerPlans.Balanced, _power.Active);
        Play(count: 4);
        Assert.Contains(false, _capture.WasOn);
        Assert.Equal(PowerPlans.Balanced, _power.Active);

        // Stopped mid-game in a session with it on: the test's change becomes the user's own again.
        LaunchAnOnSession();
        var stopped = Engine.StopOnOffTest(Valorant);

        Assert.True(stopped.Succeeded, stopped.Message);
        Assert.Contains("on again, as you had it", stopped.Message);
        Close(_nextPid - 1);
        Assert.Equal(PowerPlans.HighPerformance, _power.Active);
        Assert.True(Tweak(Plan).CanUndo);
    }

    [Fact]
    public void Deleting_the_profile_ends_its_test_and_puts_the_change_back()
    {
        Assert.True(Engine.StartOnOffTest(Valorant, Plan.Id).Succeeded);
        LaunchAnOnSession();

        var deleted = Engine.DeleteProfile(Valorant);

        Assert.True(deleted.Succeeded, deleted.Message);
        Assert.Contains("stopped its on-off test", deleted.Message);
        Assert.Equal(PowerPlans.Balanced, _power.Active);
        Assert.Empty(Engine.ListOnOffTests());
    }

    [Fact]
    public void Saving_the_profile_from_the_editor_keeps_the_test_and_refuses_its_change_in_the_profile()
    {
        Assert.True(Engine.StartOnOffTest(Valorant, Plan.Id).Succeeded);

        // The editor sends the profile without the test, as an older window would.
        Assert.True(Engine.SaveProfile(new GameProfile(Valorant) { TweakIds = [GamingTweaks.GameModeOn.Id] }).Succeeded);
        var withTheChange = Engine.SaveProfile(new GameProfile(Valorant) { TweakIds = [Plan.Id] });
        var withAClash = Engine.SaveProfile(new GameProfile(Valorant) { TweakIds = [GamingTweaks.UltimatePerformancePlan.Id] });

        Assert.Equal(Plan.Id, Engine.ProfileFor(Valorant)?.OnOffTest?.TweakId);
        Assert.Equal([GamingTweaks.GameModeOn.Id], Engine.ProfileFor(Valorant)?.TweakIds);
        Assert.False(withTheChange.Succeeded);
        Assert.Contains("on-off test", withTheChange.Message);
        Assert.False(withAClash.Succeeded);
    }

    [Fact]
    public void Sessions_played_during_a_test_are_left_out_of_before_and_after()
    {
        _capture.On = (150, 115);
        Play(count: 3, minutes: 7);
        Assert.True(Engine.StartOnOffTest(Valorant, Plan.Id).Succeeded);
        PlayUntilTheTestEnds();
        Play(count: 3, minutes: 7);

        Assert.True(Engine.Apply(GamingTweaks.GameModeOn.Id).Succeeded);
        Play(count: 3, minutes: 7);

        // Only play after the test is compared with Game Mode's; the test's own play and the play before it aren't.
        var comparison = Assert.Single(Engine.GetGameReport(Valorant).Comparisons);
        Assert.Equal([new ComparedChange(GamingTweaks.GameModeOn.Id, GamingTweaks.GameModeOn.Name)], comparison.Changes);
        Assert.Equal((3, 3), (comparison.Before.Sessions, comparison.After.Sessions));
        var change = Assert.Single(Engine.ListResultsByChange());
        Assert.True(change.CanTestOnOff);
        // The game's .exe names the profile an on-off test there would run in.
        Assert.Equal(Valorant, Assert.Single(change.Games).ExePath);
    }

    [Fact]
    public void A_change_that_isnt_instant_is_refused()
    {
        var result = Engine.StartOnOffTest(Valorant, GamingTweaks.HardwareGpuSchedulingOn.Id);

        Assert.False(result.Succeeded);
        Assert.Contains("reboot", result.Message);
        Assert.Null(Engine.ProfileFor(Valorant));
    }

    [Fact]
    public void A_game_runs_one_test_at_a_time()
    {
        Assert.True(Engine.StartOnOffTest(Valorant, Plan.Id).Succeeded);

        var second = Engine.StartOnOffTest(Valorant, GamingTweaks.GameModeOn.Id);

        Assert.False(second.Succeeded);
        Assert.Contains("one on-off test at a time", second.Message);
        Assert.Equal(Plan.Id, Running().TweakId);
    }

    [Fact]
    public void A_change_already_in_the_games_profile_is_refused()
    {
        Assert.True(Engine.SaveProfile(new GameProfile(Valorant) { TweakIds = [Plan.Id] }).Succeeded);

        var result = Engine.StartOnOffTest(Valorant, Plan.Id);

        Assert.False(result.Succeeded);
        Assert.Contains("on in every session", result.Message);
    }

    [Fact]
    public void A_change_set_outside_the_app_is_refused_since_the_off_sessions_couldnt_switch_it_off()
    {
        _power.Active = PowerPlans.HighPerformance;

        var result = Engine.StartOnOffTest(Valorant, Plan.Id);

        Assert.False(result.Succeeded);
        Assert.Contains("set by Windows or another program", result.Message);
        Assert.Equal(PowerPlans.HighPerformance, _power.Active);
    }

    private TweakView Tweak(TweakDefinition tweak) => Engine.ListTweaks().Single(t => t.Id == tweak.Id);

    /// <summary>
    /// A capture whose frames depend on whether the change is on when the game starts, as a change that does something
    /// would: steady play at the side's FPS and 1% lows, wobbling a little from session to session.
    /// </summary>
    private sealed class ChangeAwareCapture(Func<bool> isOn) : IFrameCapture
    {
        /// <summary>Whether the change was on as each session started, in order.</summary>
        public List<bool> WasOn { get; } = [];

        public (double Fps, double Lows) Off { get; set; } = (150, 100);

        public (double Fps, double Lows) On { get; set; } = (150, 100);

        /// <summary>How many minutes the next session plays after its warm-up.</summary>
        public int Minutes { get; set; } = 3;

        public IFrameRecording Start(int processId, bool trackPcLatency, Action<FrameRow> frame)
        {
            var on = isOn();
            WasOn.Add(on);
            var (fps, lows) = on ? On : Off;
            var wobble = WasOn.Count % 3 - 1;
            foreach (var row in FakeFrameCapture.Session(fps + wobble, lows + wobble, TimeSpan.FromMinutes(Minutes)))
                frame(row);
            return new Finished();
        }

        private sealed class Finished : IFrameRecording
        {
            public Task<string?> Ended { get; } = Task.FromResult<string?>(null);

            public void Dispose() { }
        }
    }
}
