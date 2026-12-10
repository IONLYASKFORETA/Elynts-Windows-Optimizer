using Elynt.Core.Drivers;
using Elynt.Core.Games;
using Elynt.Core.Journal;
using Elynt.Core.Measuring;
using Elynt.Core.Tests.Profiles;
using Elynt.Core.Tweaks;

namespace Elynt.Core.Tests.Measuring;

/// <summary>
/// Before-and-after verdicts: play sessions recorded from scripted frames as the game starts and closes, changes made
/// between them through the Engine, and the verdicts read back through the Results commands. The random source is
/// seeded, so every range is the same on every run.
/// </summary>
public sealed class VerdictTests : IDisposable
{
    private const string User = "S-1-5-21-test";
    private const string Valorant = @"C:\Riot Games\VALORANT\live\VALORANT.exe";

    private static readonly TweakDefinition PointerPrecision = GamingTweaks.EnhancePointerPrecisionOff;
    private static readonly TweakDefinition Multiplane = GamingTweaks.MultiplaneOverlayOff;

    private readonly FakeGameSources _pc = new FakeGameSources().File(Valorant).Version(Valorant, "9.11.0.2735");
    private readonly FakeSystemInfo _windows = new() { OsBuild = "26100.4652" };
    private readonly FakeDriverInventory _gpus = new()
    {
        Adapters = [new DisplayAdapter("NVIDIA GeForce RTX 3080", @"PCI\VEN_10DE&DEV_2206", "32.0.15.9174")],
    };
    private readonly FakeRegistry _registry = new();
    private readonly InMemoryGameStore _gameStore = new();
    private readonly InMemorySessionStore _sessions = new();
    private readonly Core.Profiles.InMemoryProfileStore _profiles = new();
    private readonly ChangeJournal _journal = new(new InMemoryJournalStore());
    private readonly FakeClock _clock = new(new DateTimeOffset(2026, 11, 2, 19, 0, 0, TimeSpan.Zero));
    private readonly FakeProcessEvents _events = new();
    private readonly FakeFrameCapture _capture = new();
    private readonly SessionRecorder _recorder;
    private int _nextPid = 100;

    public VerdictTests()
    {
        _recorder = new SessionRecorder(_events, _capture, _ => Engine, _clock);
        Assert.True(Engine.AddGame(Valorant).Succeeded);
    }

    public void Dispose() => _recorder.Dispose();

    private Engine Engine => new(
        Catalogue.Default,
        new SystemAdapters(_registry, _windows, Games: _pc, Drivers: new DriverAdapters(
            _gpus, [], Path.GetTempPath(), new FakeDownloader(), new FakeSignatureVerifier(), new FakeInstallerRunner())),
        _journal,
        User,
        clock: _clock,
        gameStore: _gameStore,
        profiles: _profiles,
        sessions: _sessions,
        random: new Random(1));

    /// <summary>
    /// Plays one session per (FPS, 1% lows) pair, each with its warm-up and then <paramref name="minutes"/> of play, a
    /// day apart.
    /// </summary>
    private void Play(int minutes, params (double Fps, double Lows)[] sessions)
    {
        foreach (var (fps, lows) in sessions)
            PlayFrames(FakeFrameCapture.Session(fps, lows, TimeSpan.FromMinutes(minutes)));
    }

    private void PlayFrames(IEnumerable<FrameRow> frames)
    {
        var rows = frames.ToList();
        _capture.Next(rows);
        var pid = _nextPid++;
        _events.Start(pid, Valorant, User);
        _clock.Advance(TimeSpan.FromMilliseconds(rows.Sum(f => f.FrameTimeMs)));
        _events.Exit(pid);
        _clock.Advance(TimeSpan.FromDays(1));
    }

    private void Apply(TweakDefinition tweak) => Assert.True(Engine.Apply(tweak.Id).Succeeded);

    private GameReport Report() => Engine.GetGameReport(Valorant);

    [Fact]
    public void Better_when_the_1_percent_lows_rise_past_the_normal_spread_and_average_fps_stays_about_the_same()
    {
        Play(7, (150, 100), (152, 101), (149, 99), (151, 100));
        Apply(PointerPrecision);
        Play(7, (151, 115), (150, 116), (152, 114), (149, 115));

        var comparison = Assert.Single(Report().Comparisons);
        Assert.Equal(Verdict.Better, comparison.Verdict);
        Assert.Equal("1% lows up, average FPS about the same", comparison.Reason);
        Assert.Equal([new ComparedChange(PointerPrecision.Id, PointerPrecision.Name)], comparison.Changes);
        Assert.Equal((new ComparedPlay(4, 28), new ComparedPlay(4, 28)), (comparison.Before, comparison.After));
        Assert.Equal((Verdict.Better, Verdict.NoClearDifference), (comparison.P1Fps!.Verdict, comparison.AverageFps!.Verdict));
        Assert.Null(comparison.MoreSessions);
    }

    [Fact]
    public void Worse_when_average_fps_falls_past_the_normal_spread()
    {
        Play(7, (150, 100), (152, 101), (149, 99), (151, 100));
        Apply(PointerPrecision);
        Play(7, (140, 100), (141, 99), (139, 101), (140, 100));

        var comparison = Assert.Single(Report().Comparisons);
        Assert.Equal(Verdict.Worse, comparison.Verdict);
        Assert.Equal("Average FPS down, 1% lows about the same", comparison.Reason);
        var fps = comparison.AverageFps!;
        Assert.True(fps.After < fps.Before);
        Assert.True(fps.DifferenceHigh < -fps.NoiseFloor!.Value);
    }

    [Fact]
    public void No_clear_difference_when_both_ranges_stay_inside_the_normal_spread()
    {
        Play(7, (150, 100), (152, 101), (149, 99), (151, 100));
        Apply(PointerPrecision);
        Play(7, (151, 100), (149, 101), (150, 99), (152, 100));

        var comparison = Assert.Single(Report().Comparisons);
        Assert.Equal(Verdict.NoClearDifference, comparison.Verdict);
        Assert.Equal("No change bigger than the normal session-to-session spread", comparison.Reason);
        Assert.Equal((Verdict.NoClearDifference, Verdict.NoClearDifference), (comparison.AverageFps!.Verdict, comparison.P1Fps!.Verdict));
    }

    [Fact]
    public void Under_3_sessions_after_the_change_is_not_enough_play_yet_and_says_how_much_more()
    {
        Play(7, (150, 100), (152, 101), (149, 99), (151, 100));
        Apply(PointerPrecision);
        // Clearly better, but two sessions are too few to say.
        Play(7, (151, 120), (150, 121));

        var comparison = Assert.Single(Report().Comparisons);
        Assert.Equal(Verdict.NotEnoughPlay, comparison.Verdict);
        Assert.Equal("About 1 more play session after the change", comparison.Reason);
        Assert.Equal(1, comparison.MoreSessions);
        Assert.Equal(new ComparedPlay(2, 14), comparison.After);
        // The ranges so far still show.
        Assert.True(comparison.P1Fps!.After > comparison.P1Fps.Before);
    }

    [Fact]
    public void Under_20_minutes_after_the_change_is_not_enough_play_yet_even_over_3_sessions()
    {
        Play(7, (150, 100), (152, 101), (149, 99), (151, 100));
        Apply(PointerPrecision);
        Play(4, (151, 120), (150, 121), (152, 119), (150, 120));

        var comparison = Assert.Single(Report().Comparisons);
        Assert.Equal((Verdict.NotEnoughPlay, 1), (comparison.Verdict, comparison.MoreSessions));
        Assert.Equal(new ComparedPlay(4, 16), comparison.After);
    }

    [Fact]
    public void Too_little_play_before_the_change_cant_be_made_up_so_an_on_off_test_or_spot_test_is_offered()
    {
        Play(7, (150, 100), (152, 101));
        Apply(PointerPrecision);
        Play(7, (151, 120), (150, 121), (152, 119), (150, 120));

        var comparison = Assert.Single(Report().Comparisons);
        Assert.Equal(Verdict.NotEnoughPlay, comparison.Verdict);
        Assert.Equal("Too little play before the change to compare: an on-off test or a spot test can check it", comparison.Reason);
        Assert.Null(comparison.MoreSessions);
    }

    [Fact]
    public void A_range_that_reaches_both_past_and_inside_the_normal_spread_is_not_enough_play_yet_and_says_how_much_more()
    {
        Play(7, (150, 100), (152, 101), (149, 99), (151, 100));
        Apply(PointerPrecision);
        // Some sessions much faster, some about the same: up, but not clearly past the spread yet.
        Play(7, (150, 100), (175, 100), (152, 100), (178, 100));

        var comparison = Assert.Single(Report().Comparisons);
        Assert.Equal(Verdict.NotEnoughPlay, comparison.Verdict);
        var fps = comparison.AverageFps!;
        Assert.Equal(Verdict.NotEnoughPlay, fps.Verdict);
        Assert.True(fps.DifferenceLow < fps.NoiseFloor && fps.DifferenceHigh > fps.NoiseFloor);
        Assert.InRange(comparison.MoreSessions!.Value, 1, 50);
        Assert.Equal($"About {comparison.MoreSessions} more play sessions after the change", comparison.Reason);
    }

    [Fact]
    public void The_normal_spread_is_3_percent_for_average_fps_and_5_for_1_percent_lows_until_there_is_enough_play_before()
    {
        Play(7, (150, 100), (152, 101), (149, 99), (151, 100));
        Apply(PointerPrecision);
        Play(7, (151, 115), (150, 116), (152, 114), (149, 115));

        var comparison = Assert.Single(Report().Comparisons);
        Assert.False(comparison.SpreadMeasured);
        Assert.Equal(0.03, comparison.AverageFps!.NoiseFloor!.Value / comparison.AverageFps.Before, 6);
        Assert.Equal(0.05, comparison.P1Fps!.NoiseFloor!.Value / comparison.P1Fps.Before, 6);
    }

    [Fact]
    public void With_enough_play_before_the_change_the_normal_spread_comes_from_splitting_it_in_two()
    {
        // Each half has 3 sessions and 21 minutes. The halves differ: about 148.7 FPS, then about 154.4 (1 frame in 50
        // at 10 ms, the rest swinging around 6.67 ms, then 6.41 ms).
        Play(7, (150, 100), (150, 100), (150, 100), (156, 100), (156, 100), (156, 100));
        Apply(PointerPrecision);
        Play(7, (160, 100), (160, 100), (160, 100));

        var comparison = Assert.Single(Report().Comparisons);
        Assert.True(comparison.SpreadMeasured);
        var fps = comparison.AverageFps!;
        Assert.Equal((154.42 - 148.66) / 148.66, fps.NoiseFloor!.Value / fps.Before, 3);
        // The halves' 1% lows are the same, so there is no spread in them on this PC.
        Assert.Equal(0, comparison.P1Fps!.NoiseFloor);
    }

    /// <summary>Minutes played some other way, at a much lower frame rate, which a before-and-after must not compare.</summary>
    public static TheoryData<string, Func<int, FrameRow, FrameRow>> OtherConditions => new()
    {
        { "capped", (_, f) => f with { FrameTimeMs = 10, DisplayedTimeMs = 10 } },
        { "frame generation", (i, f) => i % 2 == 0 ? f with { FrameType = "NVIDIA_DLSS_FG" } : f },
        { "present mode", (_, f) => f with { PresentMode = "Composed: Flip" } },
        { "GPU-bound", (_, f) => f with { GpuBusyMs = f.FrameTimeMs * 0.95 } },
    };

    [Theory]
    [MemberData(nameof(OtherConditions))]
    public void Only_minutes_played_under_the_same_conditions_are_compared(string condition, Func<int, FrameRow, FrameRow> other)
    {
        Play(7, (150, 100), (152, 101), (149, 99), (151, 100));
        Apply(PointerPrecision);
        // Each session after: 7 minutes as before, then 7 at 100 FPS played another way.
        foreach (var fps in new[] { 151, 149, 150, 152 })
        {
            var asBefore = FakeFrameCapture.Session(fps, 100, TimeSpan.FromMinutes(7)).ToList();
            var otherWay = FakeFrameCapture.Session(100, 70, TimeSpan.FromMinutes(7)).Skip(3000).Select((f, i) => other(i, f with
            {
                // Slower frames throughout, so the minutes would read as much worse if they were compared.
                FrameTimeMs = f.FrameTimeMs * 1.5,
                DisplayedTimeMs = f.FrameTimeMs * 1.5,
            }));
            PlayFrames([.. asBefore, .. otherWay]);
        }

        var comparison = Assert.Single(Report().Comparisons);
        Assert.True(comparison.Verdict == Verdict.NoClearDifference, $"Minutes with another {condition} were compared: {comparison.Reason}");
        Assert.Equal(new ComparedPlay(4, 28), comparison.After);
    }

    [Fact]
    public void Gpu_bound_play_says_so()
    {
        Func<int, FrameRow, FrameRow> gpuBound = (_, f) => f with { GpuBusyMs = f.FrameTimeMs * 0.97 };
        foreach (var fps in new[] { 150, 152, 149, 151 })
            PlayFrames(FakeFrameCapture.Session(fps, 100, TimeSpan.FromMinutes(7), gpuBound));
        Apply(PointerPrecision);
        foreach (var fps in new[] { 151, 149, 150, 152 })
            PlayFrames(FakeFrameCapture.Session(fps, 100, TimeSpan.FromMinutes(7), gpuBound));

        var comparison = Assert.Single(Report().Comparisons);
        Assert.True(comparison.GpuBound);
        Assert.Equal(Verdict.NoClearDifference, comparison.Verdict);
    }

    [Fact]
    public void Changes_made_between_the_same_two_sessions_get_one_verdict_naming_each()
    {
        Play(7, (150, 100), (152, 101), (149, 99), (151, 100));
        Apply(PointerPrecision);
        Apply(Multiplane);
        Play(7, (151, 115), (150, 116), (152, 114), (149, 115));

        var comparison = Assert.Single(Report().Comparisons);
        Assert.Equal(
            [new ComparedChange(PointerPrecision.Id, PointerPrecision.Name), new ComparedChange(Multiplane.Id, Multiplane.Name)],
            comparison.Changes);
        Assert.Equal(Verdict.Better, comparison.Verdict);
    }

    [Fact]
    public void Each_later_change_starts_a_new_before_and_after_and_an_undo_is_a_change_too()
    {
        Play(7, (150, 100), (152, 101), (149, 99), (151, 100));
        Apply(PointerPrecision);
        Play(7, (151, 115), (150, 116), (152, 114), (149, 115));
        Assert.True(Engine.UndoTweak(PointerPrecision.Id).Succeeded);
        Play(7, (150, 100), (149, 100), (151, 101));

        var comparisons = Report().Comparisons;
        Assert.Equal(2, comparisons.Count);
        // Newest first: the undo, compared against the play since the change it undid.
        Assert.Equal([new ComparedChange(PointerPrecision.Id, PointerPrecision.Name, Undone: true)], comparisons[0].Changes);
        Assert.Equal((Verdict.Worse, new ComparedPlay(4, 28), new ComparedPlay(3, 21)), (comparisons[0].Verdict, comparisons[0].Before, comparisons[0].After));
        // The change's own play after it ends at the undo.
        Assert.Equal((Verdict.Better, new ComparedPlay(4, 28)), (comparisons[1].Verdict, comparisons[1].After));
        Assert.True(comparisons[1].ChangedBy < comparisons[0].ChangedBy);
    }

    [Fact]
    public void Changes_made_before_measuring_began_get_no_before_and_after_and_an_instant_one_offers_an_on_off_test()
    {
        Apply(GamingTweaks.GameModeOn);
        Apply(Multiplane);
        Play(7, (150, 100), (152, 101), (149, 99), (151, 100));

        var report = Report();
        Assert.Empty(report.Comparisons);
        Assert.Null(report.Newest);
        // Multiplane overlay needs a restart, so a game's profile can't switch it with each session.
        Assert.Equal(
            [(GamingTweaks.GameModeOn.Id, GamingTweaks.GameModeOn.Name, true), (Multiplane.Id, Multiplane.Name, false)],
            report.WithoutBefore.Select(c => (c.TweakId, c.Name, c.CanTestOnOff)).OrderBy(c => c.Item1 != GamingTweaks.GameModeOn.Id));
        // The .exe whose per-game profile would run the on-off test.
        Assert.Equal(Valorant, report.ExePath);
    }

    /// <summary>Each update that starts a comparison again, made between two sessions.</summary>
    public static TheoryData<string, string> Updates => new()
    {
        { "Windows", "Windows update to 26100.4946" },
        { "driver", "Graphics driver update to 595.02" },
        { "game", "Game update to 9.12.0.1" },
    };

    private void Update(string what)
    {
        switch (what)
        {
            case "Windows":
                _windows.OsBuild = "26100.4946";
                break;
            case "driver":
                _gpus.Adapters = [new DisplayAdapter("NVIDIA GeForce RTX 3080", @"PCI\VEN_10DE&DEV_2206", "32.0.15.9502")];
                break;
            default:
                _pc.Version(Valorant, "9.12.0.1");
                break;
        }
    }

    [Theory]
    [MemberData(nameof(Updates))]
    public void An_update_starts_the_comparison_again_and_the_report_says_so(string update, string what)
    {
        Play(7, (150, 100), (152, 101), (149, 99), (151, 100));
        // A change made with the update has no before: play from before the update isn't compared.
        Update(update);
        Apply(PointerPrecision);
        Play(7, (151, 115), (150, 116), (152, 114));

        var report = Report();
        Assert.Empty(report.Comparisons);
        Assert.Equal(what, report.StartedAgain!.What);
        Assert.Equal(report.Sessions[2].StartedAt, report.StartedAgain.At);
        Assert.Equal([(PointerPrecision.Id, PointerPrecision.Name)], report.WithoutBefore.Select(c => (c.TweakId, c.Name)));
        var row = Engine.ListResults().Games.Single();
        Assert.Equal((null, report.StartedAgain), (row.Newest, row.StartedAgain));

        // A later change is compared with the play since the update only.
        Apply(Multiplane);
        Play(7, (150, 115), (152, 116), (151, 115));
        var comparison = Report().Newest!;
        Assert.Equal([Multiplane.Name], comparison.Changes.Select(c => c.Name));
        Assert.Equal((new ComparedPlay(3, 21), new ComparedPlay(3, 21)), (comparison.Before, comparison.After));
    }

    [Fact]
    public void A_failed_capture_and_a_marked_session_are_left_out()
    {
        Play(7, (150, 100), (152, 101), (149, 99), (151, 100));
        Apply(PointerPrecision);
        _capture.FailNext("Access is denied.");
        _events.Start(99, Valorant, User);
        _clock.Advance(TimeSpan.FromMinutes(20));
        _events.Exit(99);
        Play(7, (151, 115), (150, 116), (152, 114), (149, 115));
        // A session an in-game finding marked: much slower, but it says nothing about the change.
        Engine.SavePlaySession(new PlaySession(Guid.NewGuid(), Valorant, "VALORANT", Valorant, _clock.GetUtcNow(), _clock.GetUtcNow().AddMinutes(30))
        {
            Blocks = [.. Enumerable.Repeat(new PlayBlock(60, 30, 20, null, null, null, "Hardware: Independent Flip", 0, false), 30)],
            Totals = new SessionTotals(30, 60, 30, 20, 20, null, null),
            Marks = ["The CPU was throttling from heat."],
        }, []);

        var report = Report();
        Assert.Equal(10, report.Sessions.Count);
        var comparison = Assert.Single(report.Comparisons);
        Assert.Equal((Verdict.Better, new ComparedPlay(4, 28)), (comparison.Verdict, comparison.After));
    }

    [Fact]
    public void The_results_list_shows_each_games_newest_verdict_with_the_same_ranges_as_its_report()
    {
        Play(7, (150, 100), (152, 101), (149, 99), (151, 100));
        Apply(PointerPrecision);
        Play(7, (151, 115), (150, 116), (152, 114), (149, 115));
        Apply(Multiplane);
        Play(7, (150, 115), (151, 116));

        var row = Engine.ListResults().Games.Single();
        var report = Report();

        Assert.Equal(Verdict.NotEnoughPlay, row.Newest!.Verdict);
        Assert.Equal("About 1 more play session after the change", row.Newest.Reason);
        Assert.Equivalent(report.Newest, row.Newest, strict: true);
        // Read again, the same sessions give the same ranges.
        Assert.Equivalent(report.Comparisons, Report().Comparisons, strict: true);
    }

    [Fact]
    public void Editing_the_games_per_game_profile_is_a_change_too()
    {
        Play(7, (150, 100), (152, 101), (149, 99), (151, 100));
        var saved = Engine.SaveProfile(new Core.Profiles.GameProfile(Valorant) { RaiseTimerResolution = true });
        Assert.True(saved.Succeeded, saved.Message);
        Play(7, (151, 115), (150, 116), (152, 114), (149, 115));

        var comparison = Assert.Single(Report().Comparisons);
        Assert.Equal([new ComparedChange(null, "VALORANT's per-game profile")], comparison.Changes);
        Assert.Equal(Verdict.Better, comparison.Verdict);
    }
}
