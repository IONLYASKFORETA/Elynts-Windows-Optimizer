using Elynt.App.ViewModels;
using Elynt.Core;
using Elynt.Core.Drivers;
using Elynt.Core.Tweaks;

namespace Elynt.App.Tests;

/// <summary>
/// Home's Worth a look list: proven tweaks that fit this PC and are off, and checks not yet run, each with one button
/// that opens its page with the row selected. A list, never a score or a count of problems.
/// </summary>
public class WorthALookTests
{
    [Fact]
    public void Lists_each_proven_tweak_that_fits_this_PC_and_is_off_with_a_button_that_opens_its_row()
    {
        var list = Build([Tweak("gaming.mouse-off", "Turn off Enhance pointer precision"), Tweak("gaming.on", state: TweakState.On)]);

        var item = Assert.Single(list.Items);
        Assert.Equal(WorthALookKind.Tweak, item.Kind);
        Assert.Equal("Turn off Enhance pointer precision", item.Title);
        Assert.Equal("A proven tweak that fits this PC and is off.", item.Line);
        Assert.Equal("Open in Gaming", item.Button);
        Assert.Equal(new PageTarget(Sections.Gaming, "gaming.mouse-off"), item.Opens);
        Assert.Equal(WorthALookStart.Nothing, item.Starts);
    }

    [Fact]
    public void Leaves_out_tweaks_that_do_not_fit_are_not_proven_or_are_not_one_switch()
    {
        var list = Build(
        [
            Tweak("gaming.newer-build") with { NotApplicableReason = "Needs Windows 11 25H2." },
            Tweak("gaming.situational", tier: EvidenceTier.Situational),
            Tweak("gaming.placebo", tier: EvidenceTier.PossiblePlacebo),
            Tweak("gaming.per-game") with { PerGame = true },
            Tweak("gaming.high-performance-plan") with { Choice = PowerPlan },
            Tweak("security.defender-off", section: Sections.Security) with { BlockedReason = "Tamper Protection is on." },
            Tweak("gaming.listed"),
        ]);

        Assert.Equal(["gaming.listed"], list.Items.Select(i => i.Opens.RowId));
    }

    [Fact]
    public void Never_suggests_a_change_that_cannot_be_undone_lowers_security_or_can_stop_Windows_starting()
    {
        var list = Build(
        [
            Tweak("debloat.remove-apps", section: Sections.DebloatAndPrivacy) with { Reversibility = Reversibility.Destructive },
            Tweak("security.memory-integrity-off", section: Sections.Security) with { Risks = RiskFlags.SecurityRisk | RiskFlags.NeedsReboot },
            Tweak("gaming.boot-setting") with { Risks = RiskFlags.CanStopBoot },
            Tweak("gaming.needs-reboot") with { Risks = RiskFlags.NeedsReboot },
        ]);

        Assert.Equal(["gaming.needs-reboot"], list.Items.Select(i => i.Opens.RowId));
    }

    [Fact]
    public void Drivers_not_checked_yet_offer_a_check_that_names_the_installed_driver()
    {
        var gpu = new InstalledGpu("NVIDIA GeForce RTX 3080", @"PCI\VEN_10DE&DEV_2206", GpuVendor.Nvidia, "591.74", "32.0.15.9174");

        var item = Assert.Single(WorthALook.Build([], driversNotChecked: true, gpu: gpu).Items);

        Assert.Equal(WorthALookKind.NotRun, item.Kind);
        Assert.Equal("Drivers not checked yet", item.Title);
        Assert.Equal("The newest NVIDIA driver may be newer than 591.74.", item.Line);
        Assert.Equal("Check drivers", item.Button);
        Assert.Equal(new PageTarget(Sections.Drivers), item.Opens);
        Assert.Equal(WorthALookStart.DriverCheck, item.Starts);
    }

    [Fact]
    public void Drivers_with_no_known_maker_still_offer_a_check_and_checked_ones_are_not_listed()
    {
        var unknown = new InstalledGpu("Microsoft Basic Display Adapter", @"ROOT\BasicDisplay", GpuVendor.Unknown, "10.0.26100.1", "10.0.26100.1");

        var notChecked = Assert.Single(WorthALook.Build([], driversNotChecked: true, gpu: unknown).Items);

        Assert.Equal("A newer graphics or chipset driver may be out.", notChecked.Line);
        Assert.Empty(WorthALook.Build([], driversNotChecked: false, gpu: unknown).Items);
    }

    [Fact]
    public void Cleanup_not_run_yet_offers_a_scan_on_the_Cleanup_page()
    {
        var item = Assert.Single(WorthALook.Build([], cleanupNotRun: true).Items);

        Assert.Equal(WorthALookKind.NotRun, item.Kind);
        Assert.Equal("Cleanup not run yet", item.Title);
        Assert.Equal("A scan shows how much space caches and leftovers take. Nothing is deleted until you press Clean.", item.Line);
        Assert.Equal("Scan", item.Button);
        Assert.Equal(new PageTarget(Sections.Cleanup), item.Opens);
        Assert.Equal(WorthALookStart.CleanupScan, item.Starts);
    }

    [Fact]
    public void Findings_come_first_then_tweaks_in_sidebar_order_then_checks_not_yet_run()
    {
        var finding = new WorthALookItem(WorthALookKind.Finding, "Your monitor runs at 60 Hz", "It can do 165 Hz.", "Display settings",
            new PageTarget("PC checks", "display.refresh-rate"));
        var test = new WorthALookItem(WorthALookKind.NotRun, "Driver latency test not run", "A 60-second test.", "Run the test",
            new PageTarget("PC checks", "test.driver-latency"));

        var list = WorthALook.Build(
            [Tweak("update.no-auto-restart", "Update tweak", Sections.WindowsUpdate), Tweak("debloat.widgets-off", "Debloat tweak", Sections.DebloatAndPrivacy),
             Tweak("gaming.game-mode-on", "Gaming tweak")],
            driversNotChecked: true, cleanupNotRun: true, findings: [finding], testsNotRun: [test]);

        Assert.Equal(
            ["Your monitor runs at 60 Hz", "Gaming tweak", "Debloat tweak", "Update tweak", "Drivers not checked yet", "Cleanup not run yet",
             "Driver latency test not run"],
            list.Items.Select(i => i.Title));
    }

    [Fact]
    public void After_three_tweaks_the_rest_go_in_a_fold_so_the_checks_stay_in_view()
    {
        var list = WorthALook.Build(
            [Tweak("gaming.a", "A"), Tweak("gaming.b", "B"), Tweak("gaming.c", "C"), Tweak("gaming.d", "D"), Tweak("gaming.e", "E")],
            driversNotChecked: true);

        Assert.Equal(["A", "B", "C", "Drivers not checked yet"], list.Items.Select(i => i.Title));
        Assert.Equal(["D", "E"], list.MoreTweaks.Select(i => i.Title));
        Assert.True(list.HasMoreTweaks);
        Assert.False(WorthALook.Build([Tweak("gaming.a")]).HasMoreTweaks);
    }

    [Fact]
    public void With_every_proven_tweak_on_and_the_checks_run_there_is_nothing_to_suggest()
    {
        var list = WorthALook.Build([Tweak("gaming.on", state: TweakState.On)], driversNotChecked: false, cleanupNotRun: false);

        Assert.True(list.IsEmpty);
        Assert.False(WorthALook.Build([], cleanupNotRun: true).IsEmpty);
    }

    private static readonly ChoiceGroup PowerPlan = new(
        "gaming.power-plan", "Power plan", "Which plan Windows runs.", "Windows default", [new("gaming.high-performance-plan", "High performance")]);

    private static WorthALookList Build(IEnumerable<TweakView> tweaks) => WorthALook.Build(tweaks);

    private static TweakView Tweak(
        string id, string name = "Some tweak", string section = Sections.Gaming, EvidenceTier tier = EvidenceTier.Proven,
        TweakState state = TweakState.Off) => new(
        id, section, name, "Does a thing.", "Measured.", [], tier,
        [@"Set HKCU\Some\Value to 1 (REG_DWORD)"], "Puts it back.", SessionRefresh.None, state, CanUndo: false);
}
