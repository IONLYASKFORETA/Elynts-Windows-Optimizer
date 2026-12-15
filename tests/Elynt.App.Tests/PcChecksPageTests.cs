using System.IO.Pipes;
using Elynt.App.ViewModels;
using Elynt.Core.Checks;
using Elynt.Core.Ipc;
using Elynt.Core.Tests;
using Elynt.Core.Tests.Checks;
using Elynt.Core.Tweaks;

namespace Elynt.App.Tests;

/// <summary>
/// The PC checks page against the screenshot tour's made-up PC, served over a real pipe as the app sees it: its
/// sections, its findings for Home, "This is on purpose" and Show again, each finding's fix, and the tests' cards.
/// </summary>
public sealed class PcChecksPageTests : IAsyncLifetime
{
    private readonly string _pipeName = $"elynt-test-{Guid.NewGuid():N}";
    private readonly DirectoryInfo _scratch = Directory.CreateTempSubdirectory("elynt-pc-checks-page-");
    private readonly CancellationTokenSource _stop = new();
    private readonly List<FixView> _fixes = [];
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

    private async Task<PcChecksPageViewModel> RunAsync(CancellationToken cancellation, IDisplays? displays = null)
    {
        var page = new PcChecksPageViewModel(() => _client, displays ?? SamplePc.Displays(), fix =>
        {
            _fixes.Add(fix);
            return Task.CompletedTask;
        });
        await page.RunAsync().WaitAsync(cancellation);
        return page;
    }

    private static List<string> Titles(PcChecksPageViewModel page, string section) =>
        page.Checks.Where(c => c.Section == section).Select(c => c.Title).ToList();

    [Fact(Timeout = 10_000)]
    public async Task The_rows_are_listed_found_then_cant_tell_then_OK_then_dismissed()
    {
        var page = await RunAsync(TestContext.Current.CancellationToken);

        Assert.Equal(
            [
                "LG 27GL850 runs at 60 Hz", "Variable refresh rate is off", "The slot holds the card back to PCIe 3.0 x16",
                "NVIDIA GeForce RTX 3080 throttled from heat in VALORANT", "iCUE.exe kept the processor busy in VALORANT",
                "The Witcher 3: Wild Hunt is on a hard drive",
                "Microsoft OneDrive uploaded 1.2 GB during your last VALORANT match",
            ],
            Titles(page, PcChecksPageViewModel.FoundSection));
        var cantTell = Titles(page, PcChecksPageViewModel.CantTellSection);
        Assert.Equal(4, cantTell.Count);
        Assert.Equal(2, cantTell.Count(title => title.Contains("ASUS ZenScreen MB16AC")));
        Assert.Equal(["Can't tell whether Resizable BAR is on", "Memory channels"], cantTell.Where(title => !title.Contains("ZenScreen")));
        Assert.Equal(2, Titles(page, PcChecksPageViewModel.DismissedSection).Count);
        Assert.True(Titles(page, PcChecksPageViewModel.OkSection).Count >= 4);

        string[] order = [PcChecksPageViewModel.FoundSection, PcChecksPageViewModel.CantTellSection, PcChecksPageViewModel.OkSection, PcChecksPageViewModel.DismissedSection];
        var sections = page.Checks.Select(c => Array.IndexOf(order, c.Section)).ToList();
        Assert.Equal(sections.Order(), sections);
        Assert.Equal($"{Titles(page, PcChecksPageViewModel.OkSection).Count} checks found nothing to fix.", page.OkSummary);
        Assert.True(page.HasTests);
        Assert.True(page.HasChecked);
        Assert.False(page.IsWaiting);
    }

    [Fact(Timeout = 10_000)]
    public async Task The_first_finding_is_selected_and_shows_what_it_read_what_it_can_cost_and_how_to_fix_it()
    {
        var page = await RunAsync(TestContext.Current.CancellationToken);

        var row = Assert.IsType<CheckRow>(page.SelectedCheck);
        Assert.Equal("LG 27GL850 runs at 60 Hz", row.Title);
        Assert.Equal(("Found", "Display", "Display settings"), (row.StateText, row.Area, row.FixButton));
        Assert.Contains("165 Hz", row.WhatItRead);
        Assert.NotEmpty(row.CostText);
        Assert.NotEmpty(row.Sources);
        Assert.True(row.ShowsFixOnRow && row.CanDismiss && row.IsFinding);
    }

    [Fact(Timeout = 10_000)]
    public async Task Each_finding_not_on_purpose_goes_to_Home_as_a_Worth_a_look_item_that_opens_its_row()
    {
        var page = await RunAsync(TestContext.Current.CancellationToken);

        var findings = Assert.IsAssignableFrom<IReadOnlyList<WorthALookItem>>(page.Findings);
        Assert.Equal(Titles(page, PcChecksPageViewModel.FoundSection), findings.Select(f => f.Title));
        Assert.All(findings, f => Assert.Equal((WorthALookKind.Finding, "Open in PC checks"), (f.Kind, f.Button)));
        var witcher = page.Checks.Single(c => c.Title.Contains("Witcher"));
        Assert.Contains(findings, f => f.Opens == new PageTarget(PcChecksPageViewModel.Page, witcher.Key));

        await page.SelectAsync(witcher.Key).WaitAsync(TestContext.Current.CancellationToken);
        Assert.Same(witcher, page.SelectedCheck);
    }

    [Fact(Timeout = 10_000)]
    public async Task This_is_on_purpose_moves_a_finding_under_dismissed_and_off_Home_and_Show_again_brings_it_back()
    {
        var page = await RunAsync(TestContext.Current.CancellationToken);
        var lg = page.Checks.Single(c => c.Title == "LG 27GL850 runs at 60 Hz");
        page.SelectedCheck = lg;

        await page.DismissAsync(lg).WaitAsync(TestContext.Current.CancellationToken);

        var dismissed = Assert.IsType<CheckRow>(page.SelectedCheck);
        Assert.Equal((lg.Key, PcChecksPageViewModel.DismissedSection, "On purpose"), (dismissed.Key, dismissed.Section, dismissed.StateText));
        Assert.True(dismissed.IsDismissed && !dismissed.CanDismiss && !dismissed.ShowsFixOnRow);
        Assert.DoesNotContain(page.Findings!, f => f.Opens.RowId == lg.Key);
        Assert.StartsWith("Hidden as on purpose", page.CheckMessage);

        await page.ShowAgainAsync(dismissed).WaitAsync(TestContext.Current.CancellationToken);

        Assert.Equal(PcChecksPageViewModel.FoundSection, page.SelectedCheck!.Section);
        Assert.Contains(page.Findings!, f => f.Opens.RowId == lg.Key);
    }

    [Fact(Timeout = 10_000)]
    public async Task A_finding_marked_as_on_purpose_stays_dismissed_on_the_next_run()
    {
        var page = await RunAsync(TestContext.Current.CancellationToken);
        var lg = page.Checks.Single(c => c.Title == "LG 27GL850 runs at 60 Hz");
        await page.DismissAsync(lg).WaitAsync(TestContext.Current.CancellationToken);

        var again = await RunAsync(TestContext.Current.CancellationToken);

        Assert.Equal(PcChecksPageViewModel.DismissedSection, again.Checks.Single(c => c.Key == lg.Key).Section);
    }

    [Fact(Timeout = 10_000)]
    public async Task Each_fix_button_hands_over_its_own_fix()
    {
        var page = await RunAsync(TestContext.Current.CancellationToken);

        foreach (var row in page.Checks.Where(c => c.ShowsFixOnRow))
            await page.FixAsync(row);

        Assert.Equal(
            [
                (CheckFixKind.DisplaySettings, null), (CheckFixKind.Tweak, Sections.Gaming), (CheckFixKind.BiosGuide, Sections.Overclocking),
                (CheckFixKind.CloseInProfile, null), (CheckFixKind.CloseInProfile, null),
            ],
            _fixes.Select(f => (f.Kind, f.Page)));
        Assert.Equal(GamingTweaks.VariableRefreshRateOn.Id, _fixes[1].TweakId);
        Assert.Equal(Elynt.Core.Bios.BiosGuideIds.PcieSlot, _fixes[2].GuideId);
        Assert.Equal(
            [
                (@"C:\Program Files\Corsair\Corsair iCUE5 Software\iCUE.exe", @"C:\Riot Games\VALORANT\live\VALORANT.exe"),
                (@"C:\Users\aden\AppData\Local\Microsoft\OneDrive\OneDrive.exe", @"C:\Riot Games\VALORANT\live\VALORANT.exe"),
            ],
            _fixes.Skip(3).Select(f => (f.App, f.Game)));
    }

    [Fact(Timeout = 10_000)]
    public async Task A_big_transfer_offers_each_fix_that_fits_with_its_own_button_and_says_how_each_one_helps()
    {
        var page = await RunAsync(TestContext.Current.CancellationToken);
        var row = page.Checks.Single(c => c.View.CheckId == PlayChecks.BigTransfers.Id);

        foreach (var other in row.MoreFixes)
            await page.FixAsync(row, other);

        Assert.Equal("Close it in VALORANT's profile", row.FixButton);
        Assert.Equal(["Cap its uploads in VALORANT's profile", "Open the OneDrive cap"], row.MoreFixes.Select(f => f.Button));
        Assert.Equal([CheckFixKind.CapUploadsInProfile, CheckFixKind.Tweak], _fixes.Select(f => f.Kind));
        Assert.Equal(3, row.HowToFix.Split("\n\n").Length);
        Assert.StartsWith("Close Microsoft OneDrive while VALORANT runs", row.HowToFix);
    }

    [Fact(Timeout = 10_000)]
    public async Task Opening_a_finding_the_list_doesnt_have_yet_runs_the_checks_again_and_selects_it()
    {
        var ct = TestContext.Current.CancellationToken;
        var key = (await RunAsync(ct)).Checks.Single(c => c.Title == "LG 27GL850 runs at 60 Hz").Key;
        var displays = SamplePc.Displays();
        displays.Fails = new InvalidOperationException("Windows wouldn't list the monitors.");
        var page = await RunAsync(ct, displays);
        Assert.DoesNotContain(page.Checks, c => c.Key == key);
        // Found since the list was read, as a tray note's finding from the game that just closed is.
        displays.Fails = null;

        await page.SelectAsync(key).WaitAsync(ct);

        Assert.Equal(key, page.SelectedCheck?.Key);
    }

    [Fact(Timeout = 10_000)]
    public async Task Monitors_the_window_cant_read_make_the_display_checks_cant_tell_and_the_rest_still_run()
    {
        var displays = SamplePc.Displays();
        displays.Fails = new InvalidOperationException("Windows wouldn't list the monitors.");

        var page = await RunAsync(TestContext.Current.CancellationToken, displays);

        Assert.Null(page.Message);
        Assert.All(page.Checks.Where(c => c.Area == CheckCatalogue.Areas.Display && c.Key != "display.variable-refresh-rate"),
            row => Assert.Equal(PcChecksPageViewModel.CantTellSection, row.Section));
        Assert.Contains(page.Checks, c => c.Area == CheckCatalogue.Areas.Display && c.Line.Contains("Windows wouldn't list the monitors."));
        Assert.Contains(page.Checks, c => c.Title.Contains("Witcher"));
    }

    [Fact(Timeout = 10_000)]
    public async Task The_tests_cards_show_their_last_results_so_Home_lists_only_the_driver_latency_test_as_not_run()
    {
        var page = await RunAsync(TestContext.Current.CancellationToken);

        Assert.Equal(["Mouse polling rate", "Driver latency test", "Check my connection", "Bufferbloat test"], page.Tests.Select(test => test.Name));
        Assert.Equal(["Last: 1000 Hz", "Not run yet", "Last: router 1 ms, ISP 9 ms", "Last: +61 ms when busy, bufferbloat"],
            page.Tests.Select(test => test.Line));
        Assert.Equal([("Start", false), ("Run 60-second test", false), ("Run", false), ("Start", true)],
            page.Tests.Select(test => (test.Button, test.HasLinks)));
        var notRun = Assert.Single(page.TestsNotRun);
        Assert.Equal(("Driver latency test not run yet", "Open in PC checks"), (notRun.Title, notRun.Button));
    }

    [Fact(Timeout = 10_000)]
    public async Task Selecting_a_test_card_shows_its_whole_result_in_place_of_the_selected_row_until_a_row_is_selected()
    {
        var page = await RunAsync(TestContext.Current.CancellationToken);
        var bufferbloat = page.Tests.Single(test => test.Id == TestIds.Bufferbloat);

        await page.SelectAsync(bufferbloat.Key).WaitAsync(TestContext.Current.CancellationToken);

        Assert.Equal((bufferbloat, null), (page.SelectedTest, page.SelectedCheck));
        var result = Assert.IsType<TestOutcome>(bufferbloat.Result);
        Assert.Equal(("Bufferbloat", true), (result.Headline, result.IsConcern));
        Assert.Equal(["Idle ping", "Busy ping", "Increase", "Your router"], result.Readings.Select(r => r.Label));
        Assert.Equal("+61 ms", result.Readings[2].Value);
        Assert.Contains("fq_codel", result.Advice);

        await page.RunAsync().WaitAsync(TestContext.Current.CancellationToken);
        Assert.Equal((bufferbloat, null), (page.SelectedTest, page.SelectedCheck));

        page.SelectedCheck = page.Checks[0];
        Assert.Null(page.SelectedTest);
    }

    [Fact(Timeout = 10_000)]
    public async Task Disconnecting_clears_the_rows_Homes_findings_and_the_tests_results()
    {
        var page = await RunAsync(TestContext.Current.CancellationToken);

        page.Clear();

        Assert.Empty(page.Checks);
        Assert.Null(page.Findings);
        Assert.Null(page.SelectedCheck);
        Assert.True(page.IsWaiting);
        Assert.All(page.Tests, test => Assert.Equal("Not run yet", test.Line));
        Assert.Empty(page.TestsNotRun);
    }
}
