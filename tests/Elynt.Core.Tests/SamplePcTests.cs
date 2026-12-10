using Elynt.Core.Checks;
using Elynt.Core.Connection;
using Elynt.Core.Drift;
using Elynt.Core.Games;
using Elynt.Core.Measuring;
using Elynt.Core.Services;
using Elynt.Core.Tweaks;

namespace Elynt.Core.Tests;

/// <summary>
/// The screenshot tour only draws a row template when its list has rows, so a binding error in an empty list never
/// fails CI (the Drivers page carried one until the sample PC got a GPU). These keep every list on the sample PC
/// filled, with at least two rows, and every state the tour shows reachable.
/// </summary>
public sealed class SamplePcTests : IDisposable
{
    private readonly string _scratch = Directory.CreateTempSubdirectory("elynt-sample-pc-").FullName;

    public void Dispose() => Directory.Delete(_scratch, recursive: true);

    private Engine NewEngine() => SamplePc.NewEngine(_scratch);

    [Fact]
    public void A_tweak_Windows_set_by_itself_is_already_set_so_the_tour_draws_its_locked_switch()
    {
        var tweak = NewEngine().ListTweaks().Single(t => t.Id == SamplePc.SetByWindows);

        Assert.Equal((TweakState.On, true), (tweak.State, tweak.AlreadySet));
    }

    [Fact]
    public void Gaming_has_a_picture_setting_on_from_Settings_and_a_fix_so_the_tour_draws_both_labels()
    {
        var gaming = NewEngine().ListTweaks().Where(t => t.Section == Sections.Gaming).ToList();

        var autoHdr = Assert.Single(gaming, t => t.Id == GamingTweaks.AutoHdrOn.Id);
        Assert.Equal((TweakPurpose.Picture, TweakState.On, true, true), (autoHdr.Purpose, autoHdr.State, autoHdr.AlreadySet, autoHdr.Applicable));
        Assert.Contains(gaming, t => t.Purpose == TweakPurpose.Fix);
    }

    [Fact]
    public void Gaming_has_NVIDIA_driver_settings_one_set_in_NVIDIAs_app_and_one_for_Fortnite_so_the_tour_draws_their_labels()
    {
        var tweaks = NewEngine().ListTweaks();

        var setInApp = Assert.Single(tweaks, t => t.Id == SamplePc.SetInNvidiaApp);
        Assert.Equal((TweakState.On, true, true, TakesEffect.NextGameStart), (setInApp.State, setInApp.AlreadySet, setInApp.AllGames, setInApp.TakesEffect));
        var forGame = Assert.Single(tweaks, t => t.Id == SamplePc.NvidiaForFortnite);
        Assert.Equal((TweakState.On, false, "Graphics driver · NVIDIA GeForce RTX 3080"), (forGame.State, forGame.AllGames, forGame.Group));
    }

    [Fact]
    public void Gaming_shows_no_Intel_driver_settings_on_the_sample_PC_which_has_NVIDIA_graphics_only() =>
        Assert.DoesNotContain(NewEngine().ListTweaks(), t =>
            t.Id.StartsWith("gaming.intel-", StringComparison.Ordinal) || t.Group?.Contains("Intel", StringComparison.Ordinal) == true);

    [Fact]
    public void Gaming_shows_no_AMD_driver_settings_on_the_sample_PC_whose_graphics_card_is_NVIDIAs() =>
        Assert.DoesNotContain(NewEngine().ListTweaks(), t =>
            t.Id.StartsWith("gaming.amd-", StringComparison.Ordinal) || t.Group?.Contains("AMD", StringComparison.Ordinal) == true);

    [Fact]
    public void Gaming_has_a_Network_group_with_Wi_Fi_off_a_OneDrive_cap_and_notes_so_the_tour_draws_them()
    {
        var engine = NewEngine();

        var network = engine.ListTweaks().Where(t => t.Group == NetworkTweaks.NetworkGroup && t.Tier != EvidenceTier.PossiblePlacebo).ToList();
        Assert.Contains(network, t => t.Id == NetworkTweaks.WifiMaximumPerformance.Id && t.State == TweakState.Off);
        Assert.Contains(network, t => t.TakesEffect == TakesEffect.OneDriveRestart);
        Assert.True(engine.ListAdvice().Count(a => a.Group == NetworkTweaks.NetworkGroup) >= 2);
    }

    [Fact]
    public void Drift_includes_a_driver_setting_changed_in_NVIDIAs_app() =>
        Assert.Contains(NewEngine().CheckDrift().Drifted, d => d.TweakId == SamplePc.DriftedDriverSetting);

    [Fact]
    public void Gaming_advises_Xbox_mode_on_its_16_GB_so_the_tour_draws_the_advice() =>
        Assert.Contains(NewEngine().ListAdvice(), a => a.Id == GamingTweaks.XboxModeAdvice.Id && a.Section == Sections.Gaming);

    [Fact]
    public void A_destructive_change_is_applied_so_the_tour_draws_its_locked_switch_and_its_history_row()
    {
        var engine = NewEngine();

        var tweak = engine.ListTweaks().Single(t => t.Id == SamplePc.Destructive);
        Assert.Equal((Reversibility.Destructive, TweakState.On, false), (tweak.Reversibility, tweak.State, tweak.AlreadySet));
        var change = Assert.Single(engine.ListHistory(), c => c.TweakId == SamplePc.Destructive);
        Assert.Equal((ChangeState.Applied, true, false), (change.State, change.Destructive, change.CanUndo));
    }

    [Fact]
    public void Both_pick_one_rows_have_an_option_on_one_chosen_in_the_app_and_one_already_set_so_the_tour_draws_each()
    {
        var tweaks = NewEngine().ListTweaks();

        var plan = Assert.Single(tweaks, t => t.Choice?.Id == GamingTweaks.PowerPlanChoice.Id && t.State == TweakState.On);
        Assert.Equal((SamplePc.ChosenPowerPlan, true), (plan.Id, plan.CanUndo));
        var delay = Assert.Single(tweaks, t => t.Choice?.Id == WindowsUpdateTweaks.UpdateDelayChoice.Id && t.State == TweakState.On);
        Assert.Equal((SamplePc.UpdateDelaySetElsewhere, true), (delay.Id, delay.AlreadySet));
    }

    [Fact]
    public void Home_has_a_restart_waiting_and_more_proven_tweaks_off_than_its_list_shows_so_the_tour_draws_the_fold()
    {
        var engine = NewEngine();

        var off = engine.ListTweaks().Count(t => t is { Tier: EvidenceTier.Proven, Applicable: true, State: TweakState.Off, PerGame: false, Choice: null });
        Assert.True(off >= 4, $"{off} proven tweaks are off");
        Assert.True(engine.GetPcOverview().PendingReboots >= 1);
    }

    [Fact]
    public void Startup_and_services_have_rows()
    {
        var engine = NewEngine();

        Assert.True(engine.ListStartupItems().Count >= 2);
        Assert.True(engine.ListServices().Count >= 2);
    }

    [Fact]
    public void Services_include_a_protected_one_and_one_the_app_changed_so_the_tour_draws_the_lock_and_undo()
    {
        var services = NewEngine().ListServices();

        Assert.Contains(services, s => s.Access == ServiceAccess.Protected);
        Assert.Contains(services, s => s.Access != ServiceAccess.Protected && s.CanUndo);
        Assert.Contains(services, s => s.Access != ServiceAccess.Protected && !s.CanUndo);
    }

    [Fact]
    public void Games_include_one_added_by_its_exe_and_one_with_a_profile()
    {
        var engine = NewEngine();

        var games = engine.ListGames();
        Assert.True(games.Count >= 2);
        Assert.Contains(games, g => g.Launcher == GameLauncher.Manual);
        var profile = Assert.Single(engine.ListProfiles(), p => p.AppsToClose.Count >= 2);
        Assert.Contains(games, g => g.ExePath == profile.ExePath);
    }

    [Fact]
    public void An_on_off_test_is_part_way_in_a_game_whose_profile_was_made_for_it()
    {
        var engine = NewEngine();

        var test = Assert.Single(engine.ListOnOffTests());
        Assert.Equal((SamplePc.OnOffTested, "The Witcher 3: Wild Hunt"), (test.TweakId, test.Game));
        Assert.Equal((2, 3), (test.On.Sessions, test.Off.Sessions));
        Assert.True(test.AboutSessions > test.Sessions);
        // Its game's report shows it, and its play is left out of the game's before-and-after.
        var report = engine.GetGameReport(test.ExePath);
        Assert.True(Assert.Single(report.OnOffTests).Running);
        Assert.Empty(engine.ListProfiles().Single(p => p.ExePath == test.ExePath).TweakIds);
    }

    [Fact]
    public void PC_checks_has_two_or_more_rows_found_cant_tell_OK_and_dismissed_with_a_fix_button_and_a_soft_note()
    {
        var checks = NewEngine().ListChecks(SamplePc.Displays().Readings()).Checks;

        foreach (var state in Enum.GetValues<CheckState>())
            Assert.True(checks.Count(c => c.State == state) >= 2, $"{state} has fewer than two rows.");
        var found = checks.Where(c => c.State == CheckState.Found).ToList();
        Assert.Contains(found, c => c.Fix.Button is not null);
        Assert.Contains(checks, c => c is { State: CheckState.Dismissed, Note: true });
        Assert.All(checks, c => Assert.NotEmpty(c.Sources));
    }

    [Fact]
    public void PC_checks_has_three_tests_run_one_with_router_advice_the_driver_latency_test_not_yet_and_plays_on_a_cable()
    {
        var report = NewEngine().ListChecks(SamplePc.Displays().Readings());

        var mouse = Assert.Single(Assert.IsType<MousePollingResult>(report.Tests.MousePolling).Mice);
        Assert.Equal((SamplePc.Mouse, 1000.0), (mouse.Name, mouse.Hz));
        Assert.Null(report.Tests.DriverLatency);

        var connection = Assert.IsType<ConnectionTestResult>(report.Tests.Connection);
        Assert.Equal((ConnectionProblem.None, 1.0, 9.0), (connection.Problem, connection.Router.Numbers!.MedianMs, connection.Isp.Numbers!.MedianMs));
        var bufferbloat = Assert.IsType<BufferbloatResult>(report.Tests.Bufferbloat);
        Assert.Equal((BufferbloatGrade.Bufferbloat, 61.0), (bufferbloat.Grade, bufferbloat.IncreaseMs));
        Assert.NotNull(bufferbloat.SmartQueue);
        Assert.Contains(report.Checks, c => c is { CheckId: "network.wifi-or-cable", State: CheckState.Ok, Title: "Playing on Ethernet" });
    }

    [Fact]
    public void The_driver_latency_sample_names_the_graphics_driver_past_1_ms_with_four_more_drivers_and_hard_faults()
    {
        var result = SamplePc.DriverLatencyTested;

        Assert.Equal((true, DriverLatencyGrade.High), (result.Finished, result.Grade));
        Assert.Equal(["nvlddmkm.sys", "ndis.sys", "storport.sys", "Wdf01000.sys", "RTKVHD64.sys"], result.Drivers.Select(d => d.Driver));
        Assert.Equal((1.25, 14, 2), (result.Drivers[0].LongestDpcMs, result.Drivers[0].OverHalfMs, result.Drivers[0].OverOneMs));
        Assert.Equal(212, result.HardFaults);
        Assert.NotNull(result.Advice);
    }

    [Fact]
    public void Results_has_two_games_one_gpu_bound_and_one_whose_newest_session_failed()
    {
        var engine = NewEngine();

        var results = engine.ListResults();
        Assert.True(results.MeasureEveryGame);
        Assert.True(results.Games.Count >= 2);
        var failed = Assert.Single(results.Games, g => g.Latest?.Failure is not null);
        Assert.Equal(SamplePc.StoppedCapture, failed.Latest!.Failure);
        var bound = Assert.Single(results.Games, g => g.Latest?.Totals?.GpuBound == true);

        // Each game's report has a session list of two or more and a last measured session with its chart.
        foreach (var game in new[] { failed, bound })
        {
            var report = engine.GetGameReport(game.GameId);
            Assert.True(report.Sessions.Count >= 2);
            Assert.NotNull(report.LastMeasured?.FrameTimes);
        }
    }

    [Fact(Timeout = 10_000)]
    public async Task Results_has_a_game_playing_now_with_a_live_readout_that_holds_still_for_the_shots()
    {
        var engine = NewEngine();
        var playing = Assert.Single(engine.ListResults().Games, g => g.Playing);
        var readouts = new List<LiveReadout>();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);

        var watching = engine.WatchLiveAsync(playing.GameId, new Collect(readouts), stop.Token);
        await Task.Delay(200, TestContext.Current.CancellationToken);
        await stop.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => watching);
        var readout = Assert.Single(readouts);
        Assert.Equal(("VALORANT", 236, 4.2, 14), (readout.Game, Math.Round(readout.Frames!.Fps), Math.Round(readout.Frames.FrameTimeMs, 1), readout.Frames.SlowestMs));
        Assert.Equal(ConnectionProblem.RouteOrServer, readout.Connection?.Problem);
    }

    [Fact]
    public void Results_has_a_steady_connection_one_that_spikes_at_the_server_a_silent_relay_and_a_game_played_offline()
    {
        var games = NewEngine().ListResults().Games.ToDictionary(g => g.Name);

        Assert.Equal(ConnectionProblem.None, games["Fortnite"].Latest?.Connection?.Problem);
        Assert.Equal(ConnectionProblem.RouteOrServer, games["VALORANT"].Latest?.Connection?.Problem);
        var cs2 = games["Counter-Strike 2"].Latest?.Connection;
        Assert.Equal((true, true, 31d), (cs2?.Relay, cs2?.Server.Silent, cs2?.LastRouter?.Numbers?.MedianMs));
        Assert.Null(games["The Witcher 3: Wild Hunt"].Latest?.Connection);
    }

    private sealed class Collect(List<LiveReadout> into) : IProgress<LiveReadout>
    {
        public void Report(LiveReadout value)
        {
            lock (into)
                into.Add(value);
        }
    }

    [Fact]
    public void Results_has_a_finished_spot_test_and_one_part_way_waiting_for_the_change_with_a_run_to_run_again()
    {
        var engine = NewEngine();
        var games = engine.ListResults().Games.ToDictionary(g => g.Name, g => g.GameId);

        var finished = engine.GetGameReport(games["Counter-Strike 2"]).SpotTest!;
        Assert.Equal((SamplePc.SpotTestedFinished, false, Verdict.Better), (finished.TweakId, finished.Running, finished.Result?.Verdict));
        var partWay = engine.GetGameReport(games["VALORANT"]).SpotTest!;
        Assert.Equal((SamplePc.SpotTestedPartWay, true, true), (partWay.TweakId, partWay.Running, partWay.MakeTheChange));
        Assert.Equal([2], partWay.Runs.Where(r => r.Flagged).Select(r => r.Number));
        Assert.Equal(partWay.Id, engine.ListResults().SpotTest?.Id);
    }

    [Fact]
    public void Results_has_a_better_a_worse_a_not_enough_play_and_a_started_again_game()
    {
        var engine = NewEngine();

        var games = engine.ListResults().Games.ToDictionary(g => g.Name);
        Assert.Equal(Verdict.Better, games["Fortnite"].Newest?.Verdict);
        Assert.Equal(Verdict.Worse, games["Counter-Strike 2"].Newest?.Verdict);
        Assert.Equal(Verdict.NotEnoughPlay, games["VALORANT"].Newest?.Verdict);
        var witcher = games["The Witcher 3: Wild Hunt"];
        Assert.Null(witcher.Newest);
        Assert.StartsWith("Game update to ", witcher.StartedAgain?.What);

        // Fortnite's report names both changes and draws a range bar for every measure.
        var fortnite = engine.GetGameReport(games["Fortnite"].GameId).Newest!;
        Assert.Equal(SamplePc.ChangedBetweenSessions, fortnite.Changes.Select(c => c.TweakId));
        Assert.All(new[] { fortnite.AverageFps, fortnite.P1Fps, fortnite.Stutters, fortnite.InputLagMs }, Assert.NotNull);
    }

    [Fact]
    public void The_worse_game_shows_throttling_and_every_report_its_last_sessions_temperatures_and_clocks()
    {
        var engine = NewEngine();

        var games = engine.ListResults().Games.ToDictionary(g => g.Name);
        var cs2 = engine.GetGameReport(games["Counter-Strike 2"].GameId);
        Assert.StartsWith("NVIDIA GeForce RTX 3080's clock fell from 1,935 to 1,800 MHz after the changes", cs2.Newest!.Throttling);
        Assert.Null(engine.GetGameReport(games["Fortnite"].GameId).Newest!.Throttling);
        Assert.All(games.Values.Where(g => g.Latest?.Failure is null), game =>
            Assert.True(engine.GetGameReport(game.GameId).LastMeasured!.Sensors.Count >= 2, $"{game.Name} has no temperatures and clocks."));
    }

    [Fact]
    public void The_last_game_found_heat_throttling_and_a_busy_background_program_and_the_rest_kept_up()
    {
        var engine = NewEngine();

        var checks = engine.ListChecks(SamplePc.Displays().Readings()).Checks;
        (CheckState, string)[] Rows(CheckDefinition check) => [.. checks.Where(c => c.CheckId == check.Id).Select(c => (c.State, c.Title))];
        Assert.Equal([(CheckState.Found, "NVIDIA GeForce RTX 3080 throttled from heat in VALORANT")], Rows(PlayChecks.GpuThrottling));
        Assert.Equal([(CheckState.Found, "iCUE.exe kept the processor busy in VALORANT")], Rows(PlayChecks.BackgroundCpu));
        Assert.Equal([(CheckState.Ok, "No processor throttling in your last game")], Rows(PlayChecks.CpuThrottling));
        Assert.Equal([(CheckState.Ok, "NVIDIA GeForce RTX 3080 kept its full PCIe link while it worked")], Rows(PlayChecks.PcieUnderLoad));
        Assert.Equal([(CheckState.Ok, "Full power in your last game")], Rows(PlayChecks.PowerSaving));
        Assert.Equal([(CheckState.Ok, "Memory to spare in your last game")], Rows(PlayChecks.RunningOutOfMemory));
        // Its hardware doesn't count two graphics chips, so the check doesn't fit it.
        Assert.Empty(Rows(PlayChecks.IntegratedGpu));
        var valorant = engine.GetGameReport(engine.ListResults().Games.Single(g => g.Name == "VALORANT").GameId);
        Assert.Equal(["NVIDIA GeForce RTX 3080 throttled from heat in VALORANT", "iCUE.exe kept the processor busy in VALORANT"], valorant.Sessions[0].Marks);
    }

    [Fact]
    public void This_PC_compares_restarts_and_sign_ins_either_side_of_startup_services_and_debloat_changes_both_better()
    {
        var report = NewEngine().GetThisPcReport();

        var boot = report.BootTime.Newest ?? throw new InvalidOperationException("This PC has no boot time before-and-after.");
        Assert.Equal((Verdict.Better, 6, 6), (boot.Verdict, boot.Before, boot.After));
        Assert.Equal(SamplePc.ChangedBetweenRestarts.Order(), boot.Changes.Select(c => c.TweakId!).Order());
        var range = Assert.Single(boot.Ranges).Range;
        Assert.Equal((41, 33), (Math.Round(range.Before), Math.Round(range.After)));
        var background = report.BackgroundLoad.Newest ?? throw new InvalidOperationException("This PC has no background load before-and-after.");
        Assert.Equal((Verdict.Better, 8, 7), (background.Verdict, background.Before, background.After));
        Assert.Equal(
            [(PcMeasure.Programs, 212d, 174d), (PcMeasure.MemoryInUse, 6.1, 4.9), (PcMeasure.IdleCpu, 2.1, 2.0)],
            background.Ranges.Select(r => (r.Measure, Math.Round(r.Range.Before, 1), Math.Round(r.Range.After, 1))));
        // A start from Fast Startup on each side and a restart that finished an update, left out of boot time.
        Assert.Equal((2, 1, null), (report.FastStartups, report.UpdateRestarts, report.BootLogUnread));
    }

    [Fact]
    public void Results_by_change_lists_both_changes_made_between_sessions_with_a_verdict_in_three_games()
    {
        var changes = NewEngine().ListResultsByChange();

        Assert.Equal(SamplePc.ChangedBetweenSessions.Order(), changes.Select(c => c.TweakId).Order());
        Assert.All(changes, change =>
        {
            Assert.True(change.CanUndo);
            Assert.Equal(
                [("Counter-Strike 2", Verdict.Worse), ("Fortnite", Verdict.Better), ("VALORANT", Verdict.NotEnoughPlay)],
                change.Games.Select(g => (g.Game, g.Comparison.Verdict)).Order());
        });
    }

    [Fact]
    public void The_undo_history_has_an_undone_row_and_drift_whose_undo_is_refused()
    {
        var engine = NewEngine();

        var history = engine.ListHistory();
        Assert.True(history.Count >= 2);
        Assert.Contains(history, c => c.TweakId == SamplePc.Undone && c.State == ChangeState.Undone);
        Assert.Contains(engine.CheckDrift().Drifted, d => d.TweakId == SamplePc.Drifted);

        var drifted = history.First(c => c.TweakId == SamplePc.Drifted && c.CanUndo);
        Assert.False(engine.UndoChange(drifted.Id).Succeeded);
    }

    [Fact]
    public void The_undo_history_has_changes_from_today_yesterday_and_an_earlier_day()
    {
        var today = DateTime.Today;

        var days = NewEngine().ListHistory().Select(c => c.ChangedAt.LocalDateTime.Date).ToHashSet();

        Assert.Contains(today, days);
        Assert.Contains(today.AddDays(-1), days);
        Assert.Contains(days, d => d < today.AddDays(-1));
    }

    [Fact]
    public void Drift_has_two_rows_one_of_them_a_startup_item_switched_back_on()
    {
        var drifted = NewEngine().CheckDrift().Drifted;

        Assert.True(drifted.Count >= 2);
        Assert.Contains(drifted, d => d.Kind == DriftKind.StartupItemSwitchedBack && d.TweakId == $"startup:{SamplePc.DriftedStartupItem}");
    }

    [Fact]
    public async Task A_cleanup_scan_finds_something_in_several_categories()
    {
        var scan = await NewEngine().ScanCleanupAsync(cancellation: TestContext.Current.CancellationToken);

        Assert.True(scan.Categories.Count(c => c.SizeBytes > 0) >= 2);
        Assert.Contains(scan.Categories, c => c.SizeBytes > 0 && c.NeedsConfirmation);
    }

    [Fact]
    public void Drivers_have_problem_drivers_and_a_backup()
    {
        var cleaning = NewEngine().GetDriverCleaning();

        Assert.True(cleaning.ProblemDrivers.Count >= 2);
        Assert.NotEmpty(cleaning.Backups);
    }

    [Fact]
    public void Overclocking_has_sliders_for_the_gpu_and_the_cpu()
    {
        var engine = NewEngine();

        var gpu = Assert.Single(engine.GetGpuTuning().Gpus);
        Assert.True(gpu.Controls.Count >= 2);
        var cpu = engine.GetCpuTuning(advanced: false);
        Assert.True(cpu.Available, cpu.Notice);
        Assert.True(cpu.Controls.Count >= 2);
    }

    [Fact]
    public void Apps_have_installed_apps_with_updates_and_search_results()
    {
        var engine = NewEngine();

        var installed = engine.ListInstalledApps();
        Assert.True(installed.Apps.Count >= 2);
        Assert.Contains(installed.Apps, a => a.CanUpdate);
        Assert.True(engine.SearchApps(SamplePc.AppSearch).Results.Count >= 2);
    }
}
