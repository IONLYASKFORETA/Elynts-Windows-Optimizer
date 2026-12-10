using System.IO.Pipes;
using Elynt.App.ViewModels;
using Elynt.Core.Ipc;
using Elynt.Core.Tests;

namespace Elynt.App.Tests;

/// <summary>
/// The Results page against the screenshot tour's made-up PC, served over a real pipe as the app sees it: the games
/// with play sessions and their verdicts, the selected game's report in the detail pane, its switches and Clear.
/// </summary>
public sealed class ResultsPageTests : IAsyncLifetime
{
    private readonly string _pipeName = $"elynt-test-{Guid.NewGuid():N}";
    private readonly DirectoryInfo _scratch = Directory.CreateTempSubdirectory("elynt-results-page-");
    private readonly CancellationTokenSource _stop = new();
    private Task _server = Task.CompletedTask;
    private EnginePipeClient _client = null!;

    public async ValueTask InitializeAsync()
    {
        var engine = SamplePc.NewEngine(_scratch.FullName);
        var server = new EnginePipeServer(
            () => new NamedPipeServerStream(_pipeName, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte, PipeOptions.Asynchronous),
            _ => engine,
            new FakeAdministratorCheck());
        _server = server.RunAsync(_stop.Token);
        _client = await EnginePipeClient.ConnectAsync(_pipeName, cancellation: TestContext.Current.CancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        await _client.DisposeAsync();
        await _stop.CancelAsync();
        await _server;
        _scratch.Delete(recursive: true);
    }

    private async Task<ResultsPageViewModel> OpenAsync(CancellationToken cancellation)
    {
        var page = new ResultsPageViewModel(() => _client);
        await page.LoadAsync().WaitAsync(cancellation);
        return page;
    }

    /// <summary>
    /// US 30's order, read from the report's XAML because WPF doesn't run here: "Start a spot test…" comes at the end
    /// of the game's report, after its play sessions. The tour's spot-test shots show how it looks.
    /// </summary>
    [Fact]
    public void A_games_spot_test_comes_after_its_play_sessions()
    {
        var report = File.ReadAllText(Path.Combine(WidthRuleTests.RepoRoot(), "src", "Elynt.App", "Pages", "ResultsReport.xaml"));

        var sessions = report.IndexOf("Text=\"PLAY SESSIONS\"", StringComparison.Ordinal);
        var spotTest = report.IndexOf("<local:SpotTestPanel", StringComparison.Ordinal);

        Assert.InRange(sessions, 0, int.MaxValue);
        Assert.True(spotTest > sessions, "The spot test comes before the play sessions.");
    }

    [Fact(Timeout = 10_000)]
    public async Task The_page_lists_games_newest_played_first_with_their_newest_verdicts()
    {
        var page = await OpenAsync(TestContext.Current.CancellationToken);

        Assert.Equal(["VALORANT", "Fortnite", "Counter-Strike 2", "The Witcher 3: Wild Hunt"], page.Games.Select(g => g.Name));
        Assert.True(page.MeasureEveryGame);
        Assert.False(page.HasNoGames);
        Assert.Equal(
            [PillLook.Dim, PillLook.Better, PillLook.Worse, PillLook.Dim],
            page.Games.Select(g => g.Pill!.Look));

        var valorant = page.Games[0];
        Assert.True(valorant.LastFailed);
        Assert.Equal(("Not enough play yet", "About 4 more play sessions after the changes"), (valorant.Pill!.Text, valorant.Detail));
        // Played within the last hour, so just after midnight it started yesterday.
        Assert.Matches("^(Today|Yesterday), ", valorant.When);

        var fortnite = page.Games[1];
        Assert.Equal("1% lows up, average FPS about the same", fortnite.Detail);
        Assert.Equal("Average FPS down, 1% lows about the same", page.Games[2].Detail);
        var witcher = page.Games[3];
        Assert.Equal("Started again after an update", witcher.Pill!.Text);
        Assert.Matches("^Game update to 4.0.4.71 on .+: earlier play sessions aren't compared$", witcher.Detail);
    }

    [Fact(Timeout = 10_000)]
    public async Task A_game_whose_newest_session_failed_shows_why_under_its_verdict()
    {
        var page = await OpenAsync(TestContext.Current.CancellationToken);

        // The newest played game is selected first.
        var report = page.Report!;
        Assert.Equal("VALORANT", report.Name);
        Assert.Equal("6 play sessions", report.Summary);
        Assert.Equal((PillLook.Dim, "About 4 more play sessions after the changes"), (report.Pill!.Look, report.VerdictReason));
        Assert.Equal(SamplePc.StoppedCapture, report.LatestFailure);
        Assert.False(report.GpuBound);
        Assert.Equal([true, false, false, false, false, false], report.Sessions.Select(s => s.Failed));
        Assert.Contains("Couldn't measure this session", report.Sessions[0].Text);
    }

    [Fact(Timeout = 10_000)]
    public async Task A_games_report_names_what_else_used_the_connection_in_its_last_session_and_an_ordinary_one_nothing()
    {
        var ct = TestContext.Current.CancellationToken;
        var page = await OpenAsync(ct);
        var valorant = page.Report!;
        await page.SelectAsync(page.Games.Single(g => g.Name == "Fortnite")).WaitAsync(ct);

        Assert.Equal(["Microsoft OneDrive uploaded 1.2 GB during this match"], valorant.Transfers);
        Assert.False(page.Report!.HasTransfers);
    }

    [Fact(Timeout = 10_000)]
    public async Task A_game_with_a_verdict_leads_its_report_with_it_the_changes_compared_and_range_bars()
    {
        var ct = TestContext.Current.CancellationToken;
        var page = await OpenAsync(ct);

        await page.SelectAsync(page.Games.Single(g => g.Name == "Fortnite")).WaitAsync(ct);

        var report = page.Report!;
        Assert.Equal((PillLook.Better, "1% lows up, average FPS about the same"), (report.Pill!.Look, report.VerdictReason));
        Assert.Equal("Low Latency Mode: On, Turn off multiplane overlay", report.ChangesCompared);
        Assert.Equal(["Average FPS", "1% lows", "Stutters", "Input lag"], report.Ranges.Select(r => r.Label));
        Assert.StartsWith("Bars show the likely range.", report.RangeNote);
        Assert.Equal("4 play sessions compared from before the changes, 4 from after.", report.SessionsCompared);
        Assert.False(report.ShowLastSession);
    }

    [Fact(Timeout = 10_000)]
    public async Task A_spot_test_running_when_the_page_opens_listens_for_the_hotkey_at_once_and_shows_the_change_to_make_next()
    {
        var ct = TestContext.Current.CancellationToken;
        var hotkey = new FakeSpotTestHotkey();
        var page = new ResultsPageViewModel(() => _client, spotTest: hotkey);

        await page.LoadAsync().WaitAsync(ct);

        Assert.True(hotkey.Listening);
        var spot = page.Spot;
        Assert.Equal("VALORANT", page.Report!.Name);
        var test = spot.Test!;
        Assert.Equal(("Make timer resolution requests system-wide", true, true), (test.Change, test.Running, test.MakeTheChange));
        Assert.Equal(
            "Next: switch on 'Make timer resolution requests system-wide' on its page and restart the PC. Then press the hotkey in the game for run 4 of 6.",
            test.Next);
        Assert.Equal(["Off", "Off", "Off", "On", "On", "On"], test.Runs.Select(r => r.Side));
        var far = Assert.Single(test.Runs, r => r.Flagged);
        Assert.Equal((2, true), (far.Number, far.CanRunAgain));
        Assert.False(spot.CanStart);
        Assert.False(test.HasResult);
    }

    [Fact(Timeout = 10_000)]
    public async Task A_finished_spot_test_shows_its_verdict_with_range_bars_and_another_games_running_test_keeps_Start_away()
    {
        var ct = TestContext.Current.CancellationToken;
        var page = await OpenAsync(ct);

        await page.SelectAsync(page.Games.Single(g => g.Name == "Counter-Strike 2")).WaitAsync(ct);

        var test = page.Spot.Test!;
        Assert.Equal(("Use the Ultimate Performance power plan", false, PillLook.Better), (test.Change, test.Running, test.Pill!.Look));
        Assert.Equal("Average FPS up, 1% lows up, over 3 runs with the change off and 3 with it on.", test.Reason);
        Assert.Equal([RangeBar.AverageFps, RangeBar.P1Fps], test.Ranges.Select(r => r.Label));
        Assert.StartsWith("Finished ", test.Status);
        Assert.False(page.Spot.CanStart);
        Assert.Equal("A spot test of 'Make timer resolution requests system-wide' in VALORANT is running. End it there to start one here.",
            page.Spot.RunningElsewhere);
    }

    [Fact(Timeout = 10_000)]
    public async Task A_worse_verdict_shows_the_card_running_slower_and_hotter_beside_it_with_the_last_sessions_temperatures_and_clocks()
    {
        var ct = TestContext.Current.CancellationToken;
        var page = await OpenAsync(ct);

        await page.SelectAsync(page.Games.Single(g => g.Name == "Counter-Strike 2")).WaitAsync(ct);

        var report = page.Report!;
        Assert.Equal(PillLook.Worse, report.Pill!.Look);
        Assert.True(report.HasThrottling);
        Assert.Equal(
            "NVIDIA GeForce RTX 3080's clock fell from 1,935 to 1,800 MHz after the changes, and its temperature rose from 68 to 79 °C: " +
            "the PC was likely throttling, so the changes may not be what made the game slower.",
            report.Throttling);
        Assert.Equal(
            [("NVIDIA GeForce RTX 3080 temperature", "79 °C"), ("NVIDIA GeForce RTX 3080 clock", "1,800 MHz"), ("CPU clock", "4,950 MHz")],
            report.Sensors.Select(s => (s.Label, s.Value)));
    }

    [Fact(Timeout = 10_000)]
    public async Task A_better_verdict_shows_no_throttling()
    {
        var ct = TestContext.Current.CancellationToken;
        var page = await OpenAsync(ct);

        await page.SelectAsync(page.Games.Single(g => g.Name == "Fortnite")).WaitAsync(ct);

        Assert.False(page.Report!.HasThrottling);
    }

    [Fact(Timeout = 10_000)]
    public async Task A_gpu_bound_game_says_so_and_draws_its_frame_times()
    {
        var ct = TestContext.Current.CancellationToken;
        var page = await OpenAsync(ct);

        await page.SelectAsync(page.Games.Single(g => g.Name == "Fortnite")).WaitAsync(ct);

        var report = page.Report!;
        Assert.True(report.GpuBound);
        Assert.Null(report.LatestFailure);
        Assert.Equal("The graphics card was the limit 100% of the time.", report.Limit);
        Assert.Equal(
            ["Average FPS", "1% lows", "0.1% lows", "Stutters", "Input lag"],
            report.Numbers.Select(n => n.Label));
        Assert.Equal("25 ms (est.)", report.Numbers[4].Value);
        Assert.True(report.HasChart);
        Assert.Equal(300, report.ChartPoints!.Split(' ').Length);
        Assert.StartsWith("Dashed line: 6.9 ms (144 fps)", report.ChartNote);
    }

    [Fact(Timeout = 10_000)]
    public async Task Each_online_games_row_has_its_last_sessions_pings_and_an_offline_game_none()
    {
        var page = await OpenAsync(TestContext.Current.CancellationToken);

        Assert.Equal(
            ["Ping 1 ms router · 9 ms ISP · 34 ms server", "Ping 1 ms router · 9 ms ISP · 28 ms server", "Ping 1 ms router · 9 ms ISP · 31 ms* relay", null],
            page.Games.Select(g => g.Ping));
    }

    [Fact(Timeout = 10_000)]
    public async Task A_games_report_shows_its_last_sessions_connection_check_with_jitter_named_in_full()
    {
        var ct = TestContext.Current.CancellationToken;
        var page = await OpenAsync(ct);

        var connection = page.Report!.Connection!;
        Assert.Equal([("ROUTER", "1 ms"), ("ISP", "9 ms"), ("GAME SERVER", "34 ms")], connection.Targets.Select(t => (t.Label, t.Value)));
        Assert.Equal(
            "Jitter 22 ms · loss 4%. Only the server spikes, so the problem is the route to it or the server itself, which nothing on this PC can fix.",
            connection.Summary);
        Assert.Contains("Jitter is the 95th-percentile ping minus the lowest.", connection.Note);

        Assert.False(connection.HasFootnote);

        await page.SelectAsync(page.Games.Single(g => g.Name == "The Witcher 3: Wild Hunt")).WaitAsync(ct);
        Assert.False(page.Report!.HasConnection);
    }

    [Fact(Timeout = 10_000)]
    public async Task A_relay_that_doesnt_answer_ping_shows_the_last_router_before_it_in_its_place()
    {
        var ct = TestContext.Current.CancellationToken;
        var page = await OpenAsync(ct);

        await page.SelectAsync(page.Games.Single(g => g.Name == "Counter-Strike 2")).WaitAsync(ct);

        var connection = page.Report!.Connection!;
        Assert.Equal([("ROUTER", "1 ms"), ("ISP", "9 ms"), ("VALVE RELAY", "31 ms*")], connection.Targets.Select(t => (t.Label, t.Value)));
        Assert.Equal("*Valve's relay doesn't answer ping, so this is the last router before it.", connection.Footnote);
        Assert.StartsWith("Jitter 2 ms · loss 0%. Steady all the way to Valve's relay", connection.Summary);
    }

    [Fact(Timeout = 10_000)]
    public async Task Switching_a_game_off_and_measuring_off_for_every_game_reach_the_service()
    {
        var ct = TestContext.Current.CancellationToken;
        var page = await OpenAsync(ct);

        page.MeasureThisGame = false;
        await WaitUntilAsync(() => page.ReportMessage is not null, ct);
        Assert.Equal("VALORANT isn't measured any more. Its play sessions so far stay until you clear them.", page.ReportMessage);

        page.MeasureEveryGame = false;
        await WaitUntilAsync(() => page.Message is not null && page.Report!.EveryGameOff, ct);
        Assert.StartsWith("Measuring is off", page.Message);

        // Both stay as switched when the page is read again.
        var again = await OpenAsync(ct);
        Assert.False(again.MeasureEveryGame);
        Assert.False(again.MeasureThisGame);
    }

    [Fact(Timeout = 10_000)]
    public async Task Clear_takes_the_game_off_the_page()
    {
        var ct = TestContext.Current.CancellationToken;
        var page = await OpenAsync(ct);
        await page.SelectAsync(page.Games.Single(g => g.Name == "Counter-Strike 2")).WaitAsync(ct);

        await page.ClearAsync().WaitAsync(ct);

        Assert.Equal("Cleared Counter-Strike 2's 8 play sessions. Its next play starts afresh.", page.Message);
        Assert.Equal(["VALORANT", "Fortnite", "The Witcher 3: Wild Hunt"], page.Games.Select(g => g.Name));
        Assert.Equal("VALORANT", page.Report?.Name);
    }

    [Fact(Timeout = 10_000)]
    public async Task The_game_being_played_says_playing_now_and_its_report_shows_its_live_readout()
    {
        var ct = TestContext.Current.CancellationToken;
        var page = await OpenAsync(ct);
        Assert.Equal([true, false, false, false], page.Games.Select(g => g.Playing));

        page.Active = true;
        await WaitUntilAsync(() => page.Live?.HasFrames == true, ct);

        var live = page.Live!;
        Assert.Equal(("236", "4.2 ms", "Slowest frame in that second: 14 ms."), (live.Fps, live.FrameTime, live.Slowest));
        Assert.Equal(["1 ms", "9 ms", "34 ms"], live.Connection!.Targets.Select(t => t.Value));
        Assert.Equal(["Steam: 12 MB/s down"], live.Transfers);
        page.Active = false;
        Assert.Null(page.Live);
    }

    [Fact(Timeout = 10_000)]
    public async Task The_live_readout_shows_only_in_the_report_of_the_game_being_played()
    {
        var ct = TestContext.Current.CancellationToken;
        var page = await OpenAsync(ct);
        page.Active = true;
        await WaitUntilAsync(() => page.HasLive, ct);

        await page.SelectAsync(page.Games.Single(g => g.Name == "Fortnite")).WaitAsync(ct);
        Assert.False(page.HasLive);

        await page.SelectAsync(page.Games.Single(g => g.Playing)).WaitAsync(ct);
        Assert.True(page.Live!.HasFrames);
        page.Active = false;
    }

    [Fact(Timeout = 10_000)]
    public async Task By_change_lists_each_change_where_it_lives_and_its_verdict_in_each_game()
    {
        var page = await OpenAsync(TestContext.Current.CancellationToken);

        // By game is the tab the page opens on.
        Assert.Equal(ResultsPageViewModel.ByGameTab, page.SelectedTab);
        Assert.Equal(["Turn off multiplane overlay", "Low Latency Mode: On"], page.Changes.Select(c => c.Name));
        Assert.Equal(["Gaming", "Gaming · Graphics driver"], page.Changes.Select(c => c.Where));
        // The Witcher 3 updated with the changes, so nothing compared them there.
        Assert.All(page.Changes, change => Assert.Equal(
            [("VALORANT", "Not enough play yet"), ("Fortnite", "Better"), ("Counter-Strike 2", "Worse")],
            change.Games.Select(g => (g.Game, g.Pill.Text))));
    }

    [Fact(Timeout = 10_000)]
    public async Task Selecting_a_change_shows_its_result_in_each_game_made_with_another_change()
    {
        var page = await OpenAsync(TestContext.Current.CancellationToken);

        page.SelectedTab = ResultsPageViewModel.ByChangeTab;
        page.SelectedChange = page.Changes.Single(c => c.Name == "Low Latency Mode: On");

        Assert.True(page.HasChange);
        var change = page.SelectedChange!;
        Assert.True(change.CanUndo);
        var fortnite = change.Games.Single(g => g.Game == "Fortnite");
        Assert.Equal((PillLook.Better, "with 1 other change"), (fortnite.Pill.Look, fortnite.With));
        Assert.Equal(
            "1% lows up, average FPS about the same, over 8 play sessions. Made together with 1 other change, so this can't say which one did it.",
            fortnite.Detail);
        Assert.Equal(["Average FPS", "1% lows"], fortnite.Ranges.Select(r => r.Label));
        var valorant = change.Games.Single(g => g.Game == "VALORANT");
        Assert.StartsWith("About 4 more play sessions after the changes", valorant.Detail);
        Assert.Empty(valorant.Ranges);
    }

    [Fact(Timeout = 10_000)]
    public async Task Undo_this_change_undoes_it_keeps_its_result_and_says_what_was_done()
    {
        var ct = TestContext.Current.CancellationToken;
        var page = await OpenAsync(ct);
        page.SelectedTab = ResultsPageViewModel.ByChangeTab;
        page.SelectedChange = page.Changes.Single(c => c.Name == "Turn off multiplane overlay");

        await page.UndoChangeAsync().WaitAsync(ct);

        Assert.NotNull(page.ChangeMessage);
        var change = page.SelectedChange!;
        Assert.Equal(("Turn off multiplane overlay", false), (change.Name, change.CanUndo));
        Assert.Equal(3, change.Games.Count);
        Assert.Equal(Core.TweakState.Off, (await _client.ListTweaksAsync(ct)).Single(t => t.Id == "gaming.multiplane-overlay-off").State);
    }

    [Fact(Timeout = 10_000)]
    public async Task A_games_report_shows_its_on_off_test_and_how_far_along_it_is()
    {
        var ct = TestContext.Current.CancellationToken;
        var page = await OpenAsync(ct);

        await page.SelectAsync(page.Games.Single(g => g.Name == "The Witcher 3: Wild Hunt")).WaitAsync(ct);

        var report = page.Report!;
        Assert.True(report.HasOnOffTests);
        var test = Assert.Single(report.OnOffTests);
        Assert.Equal(
            ("Testing: Use the Ultimate Performance power plan", "5 of about 15 play sessions so far", "On in 2, off in 3", true, false),
            (test.Title, test.Progress, test.Sides, test.Running, test.HasPill));
        await page.SelectAsync(page.Games.Single(g => g.Name == "Fortnite")).WaitAsync(ct);
        Assert.False(page.Report!.HasOnOffTests);
    }

    [Fact(Timeout = 10_000)]
    public async Task Run_an_on_off_test_starts_one_in_that_games_profile_and_says_so()
    {
        var ct = TestContext.Current.CancellationToken;
        var page = await OpenAsync(ct);
        page.SelectedTab = ResultsPageViewModel.ByChangeTab;
        // Neither of the sample PC's changes can be switched with each session: multiplane overlay needs a restart, and
        // NVIDIA's driver takes Low Latency Mode at the game's next start.
        Assert.All(page.Changes.SelectMany(c => c.Games), g => Assert.False(g.CanTestOnOff));
        var cs2 = page.Changes[0].Games.Single(g => g.Game == "Counter-Strike 2");
        Assert.EndsWith("cs2.exe", cs2.ExePath);
        // An instant change in the same game, as the By change tab offers one.
        var game = cs2 with { TweakId = Core.Tweaks.GamingTweaks.UltimatePerformancePlan.Id, CanTestOnOff = true };
        Assert.Equal("Run an on-off test in Counter-Strike 2…", game.RunOnOffTestIn);

        await page.RunOnOffTestAsync(game).WaitAsync(ct);

        Assert.StartsWith("Started an on-off test of Use the Ultimate Performance power plan in Counter-Strike 2.", page.ChangeMessage);
        var test = Assert.Single(await _client.ListOnOffTestsAsync(ct), t => t.Game == "Counter-Strike 2");
        Assert.Equal((game.TweakId, true, 0), (test.TweakId, test.Running, test.Sessions));
    }

    [Fact(Timeout = 10_000)]
    public async Task A_games_report_lists_the_changes_on_since_before_it_was_measured_and_an_instant_one_runs_an_on_off_test()
    {
        var ct = TestContext.Current.CancellationToken;
        var page = await OpenAsync(ct);
        await page.SelectAsync(page.Games.Single(g => g.Name == "Counter-Strike 2")).WaitAsync(ct);

        var report = page.Report!;
        Assert.True(report.HasWithoutBefore);
        // Made before the sample PC's games were first measured: an on-off test can check the instant ones alone.
        Assert.Equal(["Keep Game Mode on", "Use the High performance power plan"], report.OnOffTestable.Select(c => c.Name));
        Assert.StartsWith("Also on: Turn off Enhance pointer precision, Stop these apps being installed for new accounts, ", report.AlsoWithoutBefore);
        Assert.EndsWith(". A game's profile can't switch these on and off with each play session, so an on-off test can't check them.", report.AlsoWithoutBefore);
        var instant = report.OnOffTestable[0];
        Assert.EndsWith("cs2.exe", instant.ExePath);

        await page.RunOnOffTestAsync(instant).WaitAsync(ct);

        Assert.StartsWith($"Started an on-off test of {instant.Name} in Counter-Strike 2.", page.ReportMessage);
        var test = Assert.Single(await _client.ListOnOffTestsAsync(ct), t => t.Game == "Counter-Strike 2");
        Assert.Equal((instant.TweakId, true), (test.TweakId, test.Running));
    }

    [Fact(Timeout = 10_000)]
    public async Task A_tweak_with_results_shows_each_games_verdict_on_this_PC_and_one_without_shows_none()
    {
        var ct = TestContext.Current.CancellationToken;
        var page = await OpenAsync(ct);
        var rows = TweakItemViewModel.Rows(await _client.ListTweaksAsync(ct), (_, _) => Task.CompletedTask, (_, _) => Task.CompletedTask);

        foreach (var row in rows)
            row.ShowResults(page.Changes);

        var multiplane = rows.Single(r => r.View.Id == "gaming.multiplane-overlay-off");
        Assert.True(multiplane.HasResults);
        Assert.Equal(
            [("VALORANT", "Not enough play yet"), ("Fortnite", "Better"), ("Counter-Strike 2", "Worse")],
            multiplane.OnThisPc.Select(g => (g.Game, g.Pill.Text)));
        Assert.EndsWith("Made together with 1 other change, so this can't say which one did it.", multiplane.OnThisPc[1].Detail);
        var gameMode = rows.Single(r => r.View.Id == "gaming.game-mode-on");
        Assert.False(gameMode.HasResults);
        Assert.Empty(gameMode.OnThisPc);
    }

    [Fact(Timeout = 10_000)]
    public async Task This_PC_is_the_first_row_with_its_verdict_its_boot_time_and_how_many_fewer_programs_run()
    {
        var page = await OpenAsync(TestContext.Current.CancellationToken);

        var row = Assert.Single(page.ThisPcRows);
        Assert.Equal(("This PC", PillLook.Better, "Better"), (row.Name, row.Pill!.Look, row.Pill.Text));
        Assert.Equal("Boot time 41 s → 33 s · 38 fewer programs running at idle", row.Detail);
        // The newest played game's report still opens first.
        Assert.Equal((null, false, "VALORANT"), (page.SelectedThisPc, page.HasThisPc, page.Report?.Name));
    }

    [Fact(Timeout = 10_000)]
    public async Task Selecting_This_PC_shows_its_boot_time_and_background_load_each_with_its_verdict_ranges_and_last_reading()
    {
        var page = await OpenAsync(TestContext.Current.CancellationToken);

        page.SelectedThisPc = page.ThisPcRows[0];

        Assert.True(page.HasThisPc);
        Assert.Equal((null, false), (page.SelectedGame, page.HasGame));
        var report = page.ThisPcReport!;
        var boot = report.BootTime;
        Assert.Equal(("BOOT TIME", PillLook.Better), (boot.Title, boot.Pill!.Look));
        Assert.Equal("Boot time down, over 12 restarts.", boot.Reason);
        Assert.Equal(
            "Stop these apps being installed for new accounts, Startup item: Discord, SysMain: start type, Stop Edge running in the background",
            boot.ChangesCompared);
        Assert.Equal([("Boot time", "41 → 33 s")], boot.Ranges.Select(r => (r.Label, r.Values)));
        Assert.Equal("6 restarts compared from before the changes, 6 from after.", boot.Compared);
        Assert.StartsWith("Bars show the likely range of the middle reading. A difference counts once its whole range is past the normal spread: the usual 10%", boot.RangeNote);
        Assert.Matches("^Last restart: (Today|Yesterday), ", boot.LastWhen);
        Assert.Equal([("Boot time", "32.6 s")], boot.Last.Select(r => (r.Label, r.Value)));

        var background = report.BackgroundLoad;
        Assert.Equal(("BACKGROUND LOAD", PillLook.Better), (background.Title, background.Pill!.Look));
        Assert.Equal("Programs running down, memory in use down, idle CPU about the same, over 15 sign-ins.", background.Reason);
        Assert.Equal(
            [("Programs", "212 → 174 running"), ("Memory", "6.1 → 4.9 GB in use"), ("Idle CPU", "2.1 → 2.0%")],
            background.Ranges.Select(r => (r.Label, r.Values)));
        Assert.Equal("8 sign-ins compared from before the changes, 7 from after.", background.Compared);
        Assert.Equal(
            [("Programs running", "175"), ("Memory in use", "5.0 GB"), ("Idle CPU", "2.0%")],
            background.Last.Select(r => (r.Label, r.Value)));

        Assert.Equal(
            "Left out of boot time: 2 starts from Fast Startup, which wakes a saved Windows rather than starting it afresh, and 1 restart that finished an update, which takes longer than usual.",
            report.LeftOut);
        Assert.False(report.HasBootLogUnread);
    }

    [Fact(Timeout = 10_000)]
    public async Task Selecting_a_game_after_This_PC_shows_the_games_report_and_reading_again_keeps_This_PC_selected()
    {
        var ct = TestContext.Current.CancellationToken;
        var page = await OpenAsync(ct);
        page.SelectedThisPc = page.ThisPcRows[0];

        await page.LoadAsync().WaitAsync(ct);

        Assert.Equal((page.ThisPcRows[0], null), (page.SelectedThisPc, page.SelectedGame));
        await page.SelectAsync(page.Games.Single(g => g.Name == "Fortnite")).WaitAsync(ct);
        Assert.Equal((null, false, "Fortnite"), (page.SelectedThisPc, page.HasThisPc, page.Report?.Name));
    }

    [Fact(Timeout = 10_000)]
    public async Task The_newest_result_is_the_settled_verdict_of_the_game_played_last()
    {
        var page = await OpenAsync(TestContext.Current.CancellationToken);

        // VALORANT was played since, but has no verdict yet.
        var newest = page.Newest!;
        Assert.Equal(("Fortnite", PillLook.Better), (newest.Game, newest.Pill.Look));
        Assert.Equal("1% lows 81 → 93 fps after 2 changes, over 8 play sessions. Average FPS about the same.", newest.Line);
        Assert.Equal(ResultsPageViewModel.Page, newest.Opens.Page);
        Assert.Equal(page.Games.Single(g => g.Name == "Fortnite").GameId, newest.Opens.RowId);
    }

    private static async Task WaitUntilAsync(Func<bool> condition, CancellationToken cancellation)
    {
        while (!condition())
            await Task.Delay(10, cancellation);
    }
}
