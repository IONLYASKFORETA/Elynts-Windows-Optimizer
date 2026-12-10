using Elynt.Core.Games;
using Elynt.Core.Journal;
using Elynt.Core.Measuring;
using Elynt.Core.Tests.Profiles;
using Elynt.Core.Tweaks;

namespace Elynt.Core.Tests.Measuring;

/// <summary>
/// Play sessions recorded as games start and close, driven by fake process events and a scripted frame capture, and
/// read back through the Results commands.
/// </summary>
public sealed class ResultsTests : IDisposable
{
    private const string User = "S-1-5-21-test";
    private const string Valorant = @"C:\Riot Games\VALORANT\live\VALORANT.exe";
    private const string Cs2Folder = @"C:\Steam\steamapps\common\Counter-Strike Global Offensive";
    private const string Cs2 = Cs2Folder + @"\game\bin\win64\cs2.exe";

    private static readonly TimeSpan WarmUp = TimeSpan.FromMinutes(2);

    private readonly FakeGameSources _pc = new FakeGameSources()
        .Key(@"SOFTWARE\WOW6432Node\Valve\Steam", ("InstallPath", @"C:\Steam"))
        .File(@"C:\Steam\steamapps\libraryfolders.vdf", """
            "libraryfolders" { "0" { "path" "C:\\Steam" "apps" { "730" "1" } } }
            """)
        .File(@"C:\Steam\steamapps\appmanifest_730.acf", """
            "AppState" { "appid" "730" "name" "Counter-Strike 2" "installdir" "Counter-Strike Global Offensive" }
            """)
        .Directory(Cs2Folder)
        .File(Valorant);
    private readonly InMemoryGameStore _gameStore = new();
    private readonly InMemorySessionStore _sessions = new();
    private readonly ChangeJournal _journal = new(new InMemoryJournalStore());
    private readonly FakeClock _clock = new(new DateTimeOffset(2026, 11, 20, 19, 0, 0, TimeSpan.Zero));
    private readonly FakeProcessEvents _events = new();
    private readonly FakeFrameCapture _capture = new();
    private readonly SessionRecorder _recorder;
    private int _nextPid = 100;

    public ResultsTests()
    {
        _recorder = new SessionRecorder(_events, _capture, EngineFor, _clock);
        Assert.True(Engine.AddGame(Valorant).Succeeded);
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
        sessions: _sessions);

    /// <summary>
    /// Starts the .exe, lets the capture play the frames, and closes the game once they have played (or after
    /// <paramref name="lasts"/>, for a game that draws nothing).
    /// </summary>
    private void Play(string exe, IEnumerable<FrameRow> frames, string? stopsEarly = null, TimeSpan? lasts = null)
    {
        var rows = frames.ToList();
        _capture.Next(rows, stopsEarly);
        var pid = _nextPid++;
        _events.Start(pid, exe, User);
        _clock.Advance(lasts ?? TimeSpan.FromMilliseconds(rows.Sum(f => f.FrameTimeMs)));
        _events.Exit(pid);
    }

    /// <summary>The first 2 minutes at 25 FPS (40 ms a frame, so they add up to exactly 2 minutes), which are left out.</summary>
    private static IEnumerable<FrameRow> WarmUpFrames() => FakeFrameCapture.Steady(25, WarmUp);

    /// <summary>A game played with its 2 minutes of warm-up, then these frames.</summary>
    private void PlayAfterWarmUp(string exe, params IEnumerable<FrameRow>[] parts) => Play(exe, [.. WarmUpFrames(), .. parts.SelectMany(p => p)]);

    /// <summary><paramref name="count"/> frames of one frame time.</summary>
    private static IEnumerable<FrameRow> Frames(int count, double frameMs, Func<FrameRow, FrameRow>? shape = null) =>
        Enumerable.Range(0, count).Select(_ =>
        {
            var row = new FrameRow(frameMs, DisplayedTimeMs: frameMs, PresentMode: "Hardware: Independent Flip", FrameType: "Application");
            return shape is null ? row : shape(row);
        });

    private GameReport Report(string gameId) => Engine.GetGameReport(gameId);

    [Fact]
    public void A_game_is_measured_from_its_first_play_with_no_setup_and_its_first_two_minutes_left_out()
    {
        // VALORANT has no per-game profile: measuring doesn't need one.
        Play(Valorant, [.. FakeFrameCapture.Steady(25, WarmUp), .. FakeFrameCapture.Steady(100, TimeSpan.FromMinutes(3))]);

        var game = Assert.Single(Engine.ListResults().Games);
        Assert.Equal((Valorant, "VALORANT", 1), (game.GameId, game.Name, game.Sessions));
        var minutes = Report(Valorant).LastMeasured!.Minutes;
        Assert.Equal(3, minutes.Count);
        Assert.All(minutes, m => Assert.Equal(100, m.AverageFps, 0.01));
    }

    [Fact]
    public void A_gap_over_a_second_is_left_out_and_the_minute_carries_on_after_it()
    {
        PlayAfterWarmUp(Valorant,
            Frames(3000, 10), FakeFrameCapture.Gap(TimeSpan.FromSeconds(5)), Frames(3000, 10),
            // A last part-minute is left out too.
            Frames(1000, 10));

        var minute = Assert.Single(Report(Valorant).LastMeasured!.Minutes);
        Assert.Equal((100, 0), (Math.Round(minute.AverageFps, 6), minute.Stutters));
        Assert.Equal(1, Report(Valorant).Sessions[0].Totals!.Minutes);
    }

    [Fact]
    public void A_minute_spent_mostly_compiling_shaders_is_left_out()
    {
        PlayAfterWarmUp(Valorant,
            Frames(6000, 10, f => f with { ShaderCompile = true }),
            Frames(4000, 10), Frames(2000, 10, f => f with { ShaderCompile = true }),
            Frames(6000, 10));

        Assert.Equal(2, Report(Valorant).LastMeasured!.Minutes.Count);
    }

    [Fact]
    public void Each_measured_minute_keeps_its_fps_1_percent_lows_stutters_input_lag_limit_present_mode_frame_generation_and_cap()
    {
        PlayAfterWarmUp(Valorant,
            // Minute 1: 5,870 frames over exactly 60 s, as a frame cap paces them, with the graphics card as the limit.
            Frames(5800, 10, f => f with { GpuBusyMs = 9.5, CpuBusyMs = 4 }).Select((f, i) => i % 50 == 0 ? f with { InputLagMs = 20 } : f)
                .Select((f, i) => i < 100 ? f with { PresentMode = "Composed: Flip" } : f)
                .Select((f, i) => i % 2 == 1 ? f with { FrameType = "NVIDIA_DLSS_FG" } : f),
            // 60 frames at 40 FPS: just over 1% of the minute's frames, so the 1% lows are 40 FPS.
            Frames(60, 25, f => f with { GpuBusyMs = 23.75, CpuBusyMs = 4 }),
            // 10 frames over 2.5 times the average frame time: stutters.
            Frames(10, 50, f => f with { GpuBusyMs = 47.5, CpuBusyMs = 4 }),
            // Minute 2: frame times that swing between 8 and 12 ms, with the graphics card half idle.
            Enumerable.Range(0, 6000).Select(i => new FrameRow(i % 2 == 0 ? 8 : 12, DisplayedTimeMs: i % 2 == 0 ? 8 : 12,
                GpuBusyMs: i % 2 == 0 ? 4 : 6, CpuBusyMs: 7, PresentMode: "Hardware: Independent Flip", FrameType: "Application")));

        var minutes = Report(Valorant).LastMeasured!.Minutes;
        Assert.Equal(2, minutes.Count);
        var capped = minutes[0];
        Assert.Equal(5870 * 1000 / 60_000.0, capped.AverageFps, 6);
        Assert.Equal((40, 10, 20, 0.95, 4, "Hardware: Independent Flip", true), (Math.Round(capped.P1Fps, 6), capped.Stutters, capped.InputLagMs,
            Math.Round(capped.GpuBusyShare!.Value, 6), capped.CpuBusyMs, capped.PresentMode, capped.Capped));
        Assert.Equal(2900 / 5870.0, capped.GeneratedShare, 6);
        Assert.True(capped.GpuBound);
        var swinging = minutes[1];
        Assert.Equal((100, 0, null, 0.5, 7, 0, false, false), (Math.Round(swinging.AverageFps, 6), swinging.Stutters, swinging.InputLagMs,
            swinging.GpuBusyShare, swinging.CpuBusyMs, swinging.GeneratedShare, swinging.Capped, swinging.GpuBound));
    }

    [Fact]
    public void The_0_1_percent_lows_are_kept_for_the_whole_session_only()
    {
        // Each minute: 10 frames at 20 FPS among 5,950 at 100 FPS. Too few for a minute's 1% lows, but over three
        // minutes they are more than 0.1% of the session's frames.
        var minute = Frames(5950, 10).Concat(Frames(10, 50)).ToList();
        PlayAfterWarmUp(Valorant, minute, minute, minute);

        var report = Report(Valorant);
        Assert.All(report.LastMeasured!.Minutes, m => Assert.Equal(100, m.P1Fps, 6));
        var totals = report.Sessions[0].Totals!;
        Assert.Equal((3, 100, 20), (totals.Minutes, Math.Round(totals.P1Fps, 6), Math.Round(totals.P01Fps, 6)));
        Assert.Equal(10, totals.StuttersPerMinute);
    }

    [Fact]
    public void A_session_where_the_graphics_card_was_the_limit_says_so_and_one_where_it_wasnt_doesnt()
    {
        PlayAfterWarmUp(Valorant, Frames(12_000, 10, f => f with { GpuBusyMs = 9.6 }));
        PlayAfterWarmUp(Cs2, Frames(12_000, 10, f => f with { GpuBusyMs = 6 }));

        var valorant = Report(Valorant).Sessions[0].Totals!;
        Assert.Equal((1, true), (valorant.GpuBoundShare, valorant.GpuBound));
        var cs2 = Report(Cs2Folder).Sessions[0].Totals!;
        Assert.Equal((0, false), (cs2.GpuBoundShare, cs2.GpuBound));
    }

    [Fact]
    public void The_last_measured_sessions_frame_times_come_thinned_out_for_the_chart_with_every_spike_kept()
    {
        PlayAfterWarmUp(Valorant, Frames(3000, 10), Frames(1, 900), Frames(8910, 10));

        var chart = Report(Valorant).LastMeasured!.FrameTimes!;
        Assert.Equal(300, chart.SlowestMs.Count);
        Assert.Equal((900, 10), (chart.SlowestMs.Max(), chart.MedianMs));
        Assert.Equal(299, chart.SlowestMs.Count(ms => ms == 10));
    }

    [Fact]
    public void A_steam_game_is_measured_by_its_folder_since_steam_gives_no_exe()
    {
        PlayAfterWarmUp(Cs2, Frames(6000, 10));

        var game = Assert.Single(Engine.ListResults().Games);
        Assert.Equal((Cs2Folder, "Counter-Strike 2"), (game.GameId, game.Name));
    }

    [Fact]
    public void A_program_that_isnt_a_game_is_never_captured()
    {
        _events.Start(7, @"C:\Windows\notepad.exe", User);
        _events.Exit(7);

        Assert.Empty(_capture.Starts);
        Assert.Empty(Engine.ListResults().Games);
    }

    [Fact]
    public void One_game_is_measured_at_a_time_so_a_second_game_started_meanwhile_isnt_recorded()
    {
        _capture.Next(Frames(1000, 10));
        _events.Start(1, Valorant, User);
        _events.Start(2, Cs2, User);
        _events.Exit(2);
        _clock.Advance(TimeSpan.FromMinutes(5));
        _events.Exit(1);

        Assert.Equal([(1, false)], _capture.Starts);
        Assert.Equal(["VALORANT"], Engine.ListResults().Games.Select(g => g.Name));
    }

    [Fact]
    public void A_capture_that_cant_start_is_kept_as_couldnt_measure_this_session_with_the_reason()
    {
        PlayAfterWarmUp(Valorant, Frames(6000, 10));
        _capture.FailNext("Access is denied.");
        Play(Valorant, [], lasts: TimeSpan.FromMinutes(20));

        var report = Report(Valorant);
        Assert.Equal(2, report.Sessions.Count);
        var failed = report.Sessions[0];
        Assert.Equal(("The frame capture couldn't start: Access is denied.", null), (failed.Failure, failed.Totals));
        Assert.Equal(TimeSpan.FromMinutes(20), failed.EndedAt - failed.StartedAt);
        // The report's numbers come from the last session that was measured.
        Assert.Equal(report.Sessions[1].Id, report.LastMeasured!.SessionId);
        Assert.Equal(report.Sessions[0], Engine.ListResults().Games.Single().Latest);
    }

    [Fact]
    public void A_capture_that_stops_early_is_kept_as_couldnt_measure_this_session_with_the_reason_and_none_of_its_minutes()
    {
        PlayAfterWarmUp(Valorant, Frames(12_000, 10));
        _capture.Next(Frames(30_000, 10), stopsEarly: "PresentMon stopped while the game was still running.");
        _events.Start(50, Valorant, User);
        _clock.Advance(TimeSpan.FromMinutes(30));
        _events.Exit(50);

        var report = Report(Valorant);
        Assert.Equal(("PresentMon stopped while the game was still running.", null, false),
            (report.Sessions[0].Failure, report.Sessions[0].Totals, report.Sessions[0].FrameDetail));
        Assert.Equal(2, report.LastMeasured!.Minutes.Count);
    }

    [Fact]
    public void A_game_that_draws_nothing_for_two_minutes_or_more_couldnt_be_measured()
    {
        Play(Valorant, [], lasts: TimeSpan.FromMinutes(10));

        var failed = Assert.Single(Report(Valorant).Sessions);
        Assert.Equal("The capture saw no frames from VALORANT, so something may have blocked it.", failed.Failure);
    }

    [Fact]
    public void A_program_that_closes_within_two_minutes_without_drawing_isnt_a_play_session()
    {
        // A launcher or crash reporter with the game's .exe.
        Play(Valorant, [], lasts: TimeSpan.FromSeconds(40));

        Assert.Empty(Engine.ListResults().Games);
    }

    [Fact]
    public void Measuring_is_on_by_default_and_a_games_own_switch_stops_only_that_game()
    {
        Assert.True(Engine.ListResults().MeasureEveryGame);

        var result = Engine.SetMeasuring(Valorant, on: false);
        PlayAfterWarmUp(Valorant, Frames(6000, 10));
        PlayAfterWarmUp(Cs2, Frames(6000, 10));

        Assert.True(result.Succeeded);
        Assert.Equal(["Counter-Strike 2"], Engine.ListResults().Games.Select(g => g.Name));
        Assert.Equal((false, true), (Report(Valorant).Measured, Report(Valorant).MeasureEveryGame));
        Assert.Single(_capture.Starts);

        Engine.SetMeasuring(Valorant, on: true);
        PlayAfterWarmUp(Valorant, Frames(6000, 10));
        Assert.True(Report(Valorant).Measured);
        Assert.Single(Report(Valorant).Sessions);
    }

    [Fact]
    public void A_game_is_the_same_game_whichever_way_its_ids_slashes_lean_and_in_any_case()
    {
        var written = Valorant.Replace('\\', '/').ToLowerInvariant();
        PlayAfterWarmUp(Valorant, Frames(6000, 10));

        Assert.Single(Report(written).Sessions);

        Engine.SetMeasuring(written, on: false);
        PlayAfterWarmUp(Valorant, Frames(6000, 10));
        Assert.False(Report(Valorant).Measured);
        Assert.Single(Report(Valorant).Sessions);
    }

    [Fact]
    public void The_switch_for_every_game_stops_them_all_and_keeps_the_sessions_so_far()
    {
        PlayAfterWarmUp(Valorant, Frames(6000, 10));

        Engine.SetMeasuring(null, on: false);
        PlayAfterWarmUp(Valorant, Frames(6000, 10));
        PlayAfterWarmUp(Cs2, Frames(6000, 10));

        var results = Engine.ListResults();
        Assert.False(results.MeasureEveryGame);
        Assert.Equal(1, Assert.Single(results.Games).Sessions);
        // The game's own switch is still on: both must be on for it to be measured.
        Assert.Equal((true, false), (Report(Valorant).Measured, Report(Valorant).MeasureEveryGame));
    }

    [Fact]
    public void A_summary_of_every_session_is_kept_but_frame_detail_only_for_each_games_last_10()
    {
        PlayAfterWarmUp(Cs2, Frames(6000, 10));
        for (var i = 0; i < 11; i++)
        {
            PlayAfterWarmUp(Valorant, Frames(6000, 10));
            _clock.Advance(TimeSpan.FromHours(1));
        }

        var sessions = Report(Valorant).Sessions;
        Assert.Equal(11, sessions.Count);
        Assert.All(sessions, s => Assert.Equal(1, s.Totals!.Minutes));
        Assert.Equal([.. Enumerable.Repeat(true, 10), false], sessions.Select(s => s.FrameDetail));
        Assert.True(Report(Cs2Folder).Sessions.Single().FrameDetail);
    }

    [Fact]
    public void Clearing_a_game_deletes_its_play_sessions_and_leaves_the_other_games()
    {
        PlayAfterWarmUp(Valorant, Frames(6000, 10));
        PlayAfterWarmUp(Valorant, Frames(6000, 10));
        PlayAfterWarmUp(Cs2, Frames(6000, 10));

        var result = Engine.ClearSessions(Valorant);

        Assert.Equal((true, "Cleared VALORANT's 2 play sessions. Its next play starts afresh."), (result.Succeeded, result.Message));
        Assert.Equal(["Counter-Strike 2"], Engine.ListResults().Games.Select(g => g.Name));
        Assert.Empty(Report(Valorant).Sessions);
        Assert.Null(Report(Valorant).LastMeasured);
        Assert.False(Engine.ClearSessions(Valorant).Succeeded);
    }

    [Fact]
    public void Games_are_listed_newest_played_first()
    {
        PlayAfterWarmUp(Valorant, Frames(6000, 10));
        PlayAfterWarmUp(Cs2, Frames(6000, 10));

        Assert.Equal(["Counter-Strike 2", "VALORANT"], Engine.ListResults().Games.Select(g => g.Name));
    }
}
