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
/// sections, its findings for Home, "This is on purpose" and Show again, and each finding's fix.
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
                "NVIDIA GeForce RTX 3080 throttled from heat in VALORANT", "The Witcher 3: Wild Hunt is on a hard drive",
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
        Assert.False(page.HasTests);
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

        page.Select(witcher.Key);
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
            [(CheckFixKind.DisplaySettings, null), (CheckFixKind.Tweak, Sections.Gaming), (CheckFixKind.BiosGuide, Sections.Overclocking)],
            _fixes.Select(f => (f.Kind, f.Page)));
        Assert.Equal(GamingTweaks.VariableRefreshRateOn.Id, _fixes[1].TweakId);
        Assert.Equal(Elynt.Core.Bios.BiosGuideIds.PcieSlot, _fixes[2].GuideId);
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
    public async Task Disconnecting_clears_the_rows_and_Homes_findings()
    {
        var page = await RunAsync(TestContext.Current.CancellationToken);

        page.Clear();

        Assert.Empty(page.Checks);
        Assert.Null(page.Findings);
        Assert.Null(page.SelectedCheck);
        Assert.True(page.IsWaiting);
    }
}
