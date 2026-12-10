using Elynt.Core;
using Elynt.Core.Journal;
using Elynt.Core.Registry;
using Elynt.Core.Tweaks;
using Elynt.Tests.Shared;

namespace Elynt.Windows.Tests;

/// <summary>The same catalogue round trip as the logic tests, against the real registry of the signed-in user.</summary>
public sealed class RealRegistryRoundTripTests : IDisposable
{
    private const string ScratchRoot = @"Software\ElyntOptimizerTests";
    private readonly string _scratchKey = $@"{ScratchRoot}\{Guid.NewGuid():N}\Nested";
    private static readonly string CurrentUserSid =
        OperatingSystem.IsWindows() ? System.Security.Principal.WindowsIdentity.GetCurrent().User!.Value : "";

    // HKEY_USERS\<sid>, as the service sees the signed-in user, not this process's HKEY_CURRENT_USER.
    private readonly WindowsRegistry _registry = new(CurrentUserSid);

    public RealRegistryRoundTripTests() =>
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Needs the real Windows registry.");

    public static TheoryData<string> CatalogueTweaks() => new(CatalogueRoundTrip.ApplicableIds(Catalogue.Default));

    private readonly WindowsBootConfig _boot = new();
    private readonly WindowsPowerPlans _power = new();

    /// <summary>
    /// Machine-wide changes (HKLM, boot settings, power plans) only run on CI's throwaway Windows machines, as admin,
    /// never on a developer's own PC.
    /// </summary>
    internal static bool OnDisposableRunner =>
        OperatingSystem.IsWindows() &&
        string.Equals(Environment.GetEnvironmentVariable("CI"), "true", StringComparison.OrdinalIgnoreCase) &&
        new System.Security.Principal.WindowsPrincipal(System.Security.Principal.WindowsIdentity.GetCurrent())
            .IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);

    [Theory]
    [MemberData(nameof(CatalogueTweaks))]
    public void Every_catalogue_tweak_reverts_to_the_exact_starting_state(string tweakId)
    {
        var tweak = Catalogue.Default.Get(tweakId);
        // This round trip covers registry values, boot settings and power plans: app removals and Windows features
        // are covered by the logic tests, so CI never uninstalls apps from the runner.
        Assert.SkipWhen(tweak.Steps.Any(step => step is AppRemovalStep or AppDeprovisionStep or OptionalFeatureStep),
            "Removes apps or Windows features; covered by the fake-adapter logic tests.");
        Assert.SkipWhen(tweak.Guard is not null,
            "Has an apply guard the user must clear by hand (e.g. Defender's Tamper Protection); covered by its own guarded test, so CI never disables Defender.");
        var machineWide = tweak.Steps.Any(step => step.Target is not RegistryTarget { Location.Root: RegistryRoot.CurrentUser });
        Assert.SkipWhen(machineWide && !OnDisposableRunner,
            "Changes machine-wide settings, so it only runs on CI's throwaway Windows machines as admin.");
        Assert.SkipWhen(tweak.Steps.OfType<Core.Power.PowerPlanStep>().Any(p => p.CreateFrom is null && !_power.Exists(p.Plan)),
            "This machine doesn't have that power plan.");
        Assert.SkipWhen(tweak.Steps.Any(step => step.Target is ScanExclusionTarget) && !DefenderAvailable(),
            "Microsoft Defender doesn't answer on this machine.");

        Assert.SkipWhen(tweak.Steps.Any(step => step is Core.Power.PowerModeStep) && !PowerModesAnswer(),
            "This machine has no power modes (Windows Server, or no Balanced plan); covered by the fake-adapter logic tests.");

        var engine = NewEngine(Catalogue.Default);
        // Hidden tweaks (e.g. a version pin for another build) aren't listed; a per-game copy is listed only once
        // applied, so it is judged by its template (e.g. running a game on the graphics card needs two GPUs).
        var perGameCopy = tweakId.Contains('|');
        var view = engine.ListTweaks().SingleOrDefault(t => t.Id == (perGameCopy ? tweakId[..tweakId.IndexOf('|')] : tweakId));
        Assert.SkipWhen(perGameCopy && view is { Applicable: false }, $"Doesn't apply to this machine: {view?.NotApplicableReason}");
        Assert.SkipWhen(perGameCopy && view is null, "Its per-game tweak is hidden on this machine because it doesn't apply here.");
        if (perGameCopy)
            view = null;
        Assert.SkipWhen(view is null && !perGameCopy, "Hidden on this machine because it doesn't apply here.");
        Assert.SkipWhen(view is { Applicable: false }, $"Doesn't apply to this machine: {view?.NotApplicableReason}");
        Assert.SkipWhen(view?.State == TweakState.On, "Already in the desired state on this machine, so there is nothing to undo.");

        CatalogueRoundTrip.Run(engine, Adapters(), tweak);
    }

    [Fact]
    public void A_forced_useplatformclock_is_removed_and_put_back()
    {
        Assert.SkipUnless(OnDisposableRunner, "Changes the boot configuration, so it only runs on CI's throwaway machines.");
        var before = _boot.Get("useplatformclock");
        try
        {
            _boot.Set("useplatformclock", "Yes");
            Assert.Equal("Yes", _boot.Get("useplatformclock"));

            CatalogueRoundTrip.Run(NewEngine(Catalogue.Default), Adapters(), GamingTweaks.UsePlatformClockRemoved);

            Assert.Equal("Yes", _boot.Get("useplatformclock"));
        }
        finally
        {
            if (before is null)
                _boot.Delete("useplatformclock");
            else
                _boot.Set("useplatformclock", before);
        }
    }

    /// <summary>
    /// Power mode Best performance on top of Balanced, then back, on CI's throwaway machines only. Windows Server
    /// runners have no power slider, so this skips there; the fake-adapter tests cover the logic.
    /// </summary>
    [Fact]
    public void Power_mode_Best_performance_is_set_and_put_back()
    {
        Assert.SkipUnless(OnDisposableRunner, "Changes the PC's power mode, so it only runs on CI's throwaway machines.");
        Assert.SkipUnless(PowerModesAnswer(), "This machine has no power modes (Windows Server, or no Balanced plan).");
        var before = (_power.GetMode(Core.Power.PowerSource.Ac), _power.GetMode(Core.Power.PowerSource.Dc));
        var planBefore = _power.GetActive();
        Assert.SkipWhen(before == (Core.Power.PowerModes.BestPerformance, Core.Power.PowerModes.BestPerformance),
            "Already on Best performance, so there is nothing to undo.");

        CatalogueRoundTrip.Run(NewEngine(Catalogue.Default), Adapters(), GamingTweaks.BestPerformancePowerMode);

        Assert.Equal(before, (_power.GetMode(Core.Power.PowerSource.Ac), _power.GetMode(Core.Power.PowerSource.Dc)));
        Assert.Equal(planBefore, _power.GetActive());
    }

    /// <summary>
    /// Memory compression off and back on through the MMAgent cmdlets, on CI's throwaway machines only. Windows Server
    /// ships with compression off, so this turns it on first to have something to undo, and leaves the machine as it
    /// found it. Either way it only takes effect at a restart, which CI never does.
    /// </summary>
    [Fact]
    public void Memory_compression_is_turned_off_and_put_back()
    {
        Assert.SkipUnless(OnDisposableRunner, "Changes the PC's memory manager, so it only runs on CI's throwaway machines.");
        var before = _memoryCompression.IsEnabled();
        Assert.SkipWhen(before is null, "Windows' memory manager doesn't answer on this machine.");
        try
        {
            if (before == false)
            {
                try
                {
                    _memoryCompression.Enable();
                }
                catch (InvalidOperationException ex)
                {
                    Assert.Skip($"Windows won't turn memory compression on here, so there is nothing to undo: {ex.Message}");
                }
            }
            Assert.True(_memoryCompression.IsEnabled());

            CatalogueRoundTrip.Run(NewEngine(Catalogue.Default), Adapters(), PlaceboTweaks.MemoryCompressionOff);

            Assert.True(_memoryCompression.IsEnabled());
        }
        finally
        {
            if (before == false && _memoryCompression.IsEnabled() == true)
                _memoryCompression.Disable();
        }
    }

    /// <summary>Whether this machine is on a plan with power modes and Windows answers which one is set.</summary>
    private bool PowerModesAnswer()
    {
        try
        {
            _power.GetMode(Core.Power.PowerSource.Ac);
            return !Core.Power.PowerModes.PlansWithoutModes.Contains(_power.GetActive());
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// One bit of a flags value kept as a decimal REG_SZ (as Sticky Keys' are) is cleared and put back, in a scratch key
    /// of the real registry, keeping the other bits and the value's exact bytes.
    /// </summary>
    [Fact]
    public void One_bit_of_a_flags_string_is_cleared_and_put_back_exactly()
    {
        var tweak = ScratchFlagTweak(out var location);
        _registry.SetValue(location, RegistryValue.String("511"));
        var engine = NewEngine(new Catalogue([tweak]));

        Assert.True(engine.Apply(tweak.Id).Succeeded);
        Assert.Equal(RegistryValue.String("507"), _registry.GetValue(location));
        Assert.True(engine.UndoTweak(tweak.Id).Succeeded);

        Assert.Equal(RegistryValue.String("511"), _registry.GetValue(location));
    }

    [Fact]
    public void A_flags_string_the_tweak_created_is_removed_again_with_its_keys()
    {
        var tweak = ScratchFlagTweak(out _);

        CatalogueRoundTrip.Run(NewEngine(new Catalogue([tweak])), Adapters(), tweak);

        Assert.False(_registry.KeyExists(RegistryRoot.CurrentUser, _scratchKey));
    }

    private TweakDefinition ScratchFlagTweak(out RegistryLocation location)
    {
        location = new RegistryLocation(RegistryRoot.CurrentUser, _scratchKey, "Flags");
        return new TweakDefinition(
            "test.flag", Sections.Gaming, "Scratch flag", "Test only.", "None.", [], EvidenceTier.Proven, "Puts it back.",
            [new RegistryFlagStep(location, 4, On: false, WindowsDefault: 510)]);
    }

    /// <summary>Reading the PC's hardware (model, memory, GPUs, monitors' EDIDs) never stops the service starting.</summary>
    [Fact]
    public void The_hardware_traits_are_read_without_failing() =>
        Assert.Null(Record.Exception(() => new WindowsSystemInfo().Hardware));

    private readonly WindowsScanExclusions _scanExclusions = new();
    private readonly WindowsMemoryCompression _memoryCompression = new();
    private readonly WindowsDefenderState _defenderState = new();

    private SystemAdapters Adapters() =>
        new(_registry, new WindowsSystemInfo())
        {
            Boot = _boot, Power = _power, PnpDevices = new WindowsDevices(),
            ScanExclusions = _scanExclusions, DefenderState = _defenderState, Qos = new WindowsQosPolicies(),
            MemoryCompression = _memoryCompression,
        };

    /// <summary>OneDrive's bandwidth caps, which the catalogue hides on a PC without OneDrive (as CI runners are).</summary>
    [Fact]
    public void OneDrives_bandwidth_caps_are_set_and_put_back()
    {
        var tweak = NetworkTweaks.OneDriveBandwidthCap with { ForApp = null, Applicability = Applicability.Always };

        CatalogueRoundTrip.Run(NewEngine(new Catalogue([tweak])), Adapters(), tweak);
    }

    /// <summary>
    /// Turning Microsoft Defender off and back on, against the real registry, but only on a throwaway CI machine where
    /// the user has turned Tamper Protection off. On GitHub runners Tamper Protection is on, so this skips and CI never
    /// disables Defender. The app never turns Tamper Protection off itself; this test doesn't either.
    /// </summary>
    [Fact]
    public void Turning_Defender_off_and_back_on_restores_the_exact_settings_when_Tamper_Protection_is_off()
    {
        Assert.SkipUnless(OnDisposableRunner, "Changes Defender's machine-wide policy, so it only runs on CI's throwaway machines as admin.");

        bool tamperOn;
        try
        {
            tamperOn = _defenderState.TamperProtectionOn;
        }
        catch (Exception ex)
        {
            Assert.Skip($"Microsoft Defender doesn't answer on this machine: {ex.Message}");
            return;
        }
        Assert.SkipWhen(tamperOn,
            "Tamper Protection is on (as it is on GitHub runners). The app refuses while it is on, so CI never disables Defender.");

        CatalogueRoundTrip.Run(NewEngine(Catalogue.Default), Adapters(), SecurityTweaks.DefenderOff);
    }

    /// <summary>Whether Defender answers here; a runner without it has no exclusion list to change.</summary>
    private bool DefenderAvailable()
    {
        try
        {
            _scanExclusions.Contains(@"C:\ElyntOptimizerTests");
            return true;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    [Fact]
    public void Keys_and_values_the_tweak_created_are_removed_again()
    {
        var tweak = ScratchTweak();

        CatalogueRoundTrip.Run(NewEngine(new Catalogue([tweak])), Adapters(), tweak);

        Assert.False(_registry.KeyExists(RegistryRoot.CurrentUser, _scratchKey));
    }

    [Fact]
    public void A_value_of_a_different_type_comes_back_with_its_type_and_bytes()
    {
        var tweak = ScratchTweak();
        var location = ((RegistryValueStep)tweak.Steps[0]).Location;
        _registry.SetValue(location, RegistryValue.DWord(7));

        CatalogueRoundTrip.Run(NewEngine(new Catalogue([tweak])), Adapters(), tweak);

        Assert.Equal(RegistryValue.DWord(7), _registry.GetValue(location));
    }

    [Fact]
    public void Undo_leaves_a_value_alone_that_something_else_changed_since()
    {
        var tweak = ScratchTweak();
        var location = ((RegistryValueStep)tweak.Steps[0]).Location;
        var engine = NewEngine(new Catalogue([tweak]));
        Assert.True(engine.Apply(tweak.Id).Succeeded);
        _registry.SetValue(location, RegistryValue.String("changed elsewhere"));

        var result = engine.UndoTweak(tweak.Id);

        Assert.False(result.Succeeded);
        Assert.Contains(location.ToString(), result.Message);
        Assert.Equal(RegistryValue.String("changed elsewhere"), _registry.GetValue(location));
    }

    public void Dispose()
    {
        if (!OperatingSystem.IsWindows())
            return;
        Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(ScratchRoot, throwOnMissingSubKey: false);
    }

    private TweakDefinition ScratchTweak() => new(
        "test.scratch", Sections.Gaming, "Scratch", "Test only.", "None.", [], EvidenceTier.Proven, "Puts it back.",
        [new RegistryValueStep(new(RegistryRoot.CurrentUser, _scratchKey, "Value"), RegistryValue.String("0"))]);

    private Engine NewEngine(Catalogue catalogue) => new(
        catalogue,
        Adapters(),
        new ChangeJournal(new InMemoryJournalStore()),
        CurrentUserSid);
}
