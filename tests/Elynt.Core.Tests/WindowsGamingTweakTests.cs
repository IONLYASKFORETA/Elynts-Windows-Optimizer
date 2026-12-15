using Elynt.Core.Journal;
using Elynt.Core.Power;
using Elynt.Core.Profiles;
using Elynt.Core.Registry;
using Elynt.Core.Tweaks;

namespace Elynt.Core.Tests;

/// <summary>
/// The Windows gaming tweaks decided in #95 (spec #103, "New Windows gaming tweaks"), each shown only on PCs it fits,
/// driven through the Engine over the fakes.
/// </summary>
public class WindowsGamingTweakTests
{
    private readonly FakeRegistry _registry = new();
    private readonly FakeSystemInfo _system = new();
    private readonly FakePowerPlans _power = new();
    private readonly ChangeJournal _journal = new(new InMemoryJournalStore());

    private Engine NewEngine() => new(Catalogue.Default, new SystemAdapters(_registry, _system) { Power = _power }, _journal, "S-1-5-21-test");

    private TweakView View(string id) => NewEngine().ListTweaks().Single(t => t.Id == id);

    private static readonly RegistryLocation DirectXSettings =
        new(RegistryRoot.CurrentUser, @"Software\Microsoft\DirectX\UserGpuPreferences", "DirectXUserGlobalSettings");

    [Fact]
    public void Variable_refresh_rate_is_switched_on_inside_the_DirectX_settings_keeping_the_others()
    {
        _system.Hardware |= HardwareTraits.VrrDisplay;
        _registry.SetValue(DirectXSettings, RegistryValue.String("SwapEffectUpgradeEnable=1;AutoHDREnable=1;"));

        var result = NewEngine().Apply(GamingTweaks.VariableRefreshRateOn.Id);

        Assert.True(result.Succeeded, result.Message);
        Assert.Equal(RegistryValue.String("SwapEffectUpgradeEnable=1;AutoHDREnable=1;VRROptimizeEnable=1;"), _registry.GetValue(DirectXSettings));
        Assert.Equal((EvidenceTier.Situational, TweakState.On), (result.Tweak!.Tier, result.Tweak.State));
    }

    [Fact]
    public void Variable_refresh_rate_doesnt_apply_without_a_VRR_display()
    {
        var view = View(GamingTweaks.VariableRefreshRateOn.Id);

        Assert.False(view.Applicable);
        Assert.Contains("variable refresh rate", view.NotApplicableReason);
        Assert.False(NewEngine().Apply(GamingTweaks.VariableRefreshRateOn.Id).Succeeded);
        Assert.Null(_registry.GetValue(DirectXSettings));
    }

    [Fact]
    public void Auto_HDR_for_all_games_is_labelled_a_picture_setting_and_switched_on_keeping_the_other_settings()
    {
        _system.Hardware |= HardwareTraits.HdrDisplay;
        _registry.SetValue(DirectXSettings, RegistryValue.String("SwapEffectUpgradeEnable=1;"));

        var result = NewEngine().Apply(GamingTweaks.AutoHdrOn.Id);

        Assert.True(result.Succeeded, result.Message);
        Assert.Equal(RegistryValue.String("SwapEffectUpgradeEnable=1;AutoHDREnable=1;"), _registry.GetValue(DirectXSettings));
        Assert.Equal((EvidenceTier.Situational, TweakPurpose.Picture), (result.Tweak!.Tier, result.Tweak.Purpose));
    }

    [Fact]
    public void Auto_HDR_switched_on_in_Settings_is_already_set()
    {
        _system.Hardware |= HardwareTraits.HdrDisplay;
        _registry.SetValue(DirectXSettings, RegistryValue.String("SwapEffectUpgradeEnable=1;AutoHDREnable=1;"));

        var view = View(GamingTweaks.AutoHdrOn.Id);

        Assert.Equal((TweakState.On, true, false), (view.State, view.AlreadySet, view.CanUndo));
    }

    [Fact]
    public void Auto_HDR_doesnt_apply_without_an_HDR_display()
    {
        var view = View(GamingTweaks.AutoHdrOn.Id);

        Assert.False(view.Applicable);
        Assert.Contains("HDR", view.NotApplicableReason);
    }

    private const string Game = @"C:\Games\Example\example.exe";

    private static readonly RegistryLocation GameGraphicsSettings =
        new(RegistryRoot.CurrentUser, @"Software\Microsoft\DirectX\UserGpuPreferences", Game);

    [Fact]
    public void Running_a_game_on_the_graphics_card_is_a_proven_per_game_choice()
    {
        _system.Hardware |= HardwareTraits.MultipleGpus;

        var view = View(GamingTweaks.GpuPreferenceHighPerformance.Id);

        Assert.Equal((true, EvidenceTier.Proven, true), (view.PerGame, view.Tier, view.Applicable));
    }

    [Fact]
    public void Running_a_game_on_the_graphics_card_sets_its_GPU_preference_to_high_performance()
    {
        _system.Hardware |= HardwareTraits.MultipleGpus;
        var engine = NewEngine();

        var result = engine.Apply(GamingTweaks.GpuPreferenceHighPerformance.IdFor(Game));

        Assert.True(result.Succeeded, result.Message);
        Assert.Equal(RegistryValue.String("GpuPreference=2;"), _registry.GetValue(GameGraphicsSettings));
        Assert.Contains("example.exe", result.Tweak!.Name);
        Assert.Contains(engine.ListTweaks(), t => t.Id == GamingTweaks.GpuPreferenceHighPerformance.IdFor(Game) && t.CanUndo);
    }

    [Fact]
    public void Running_a_game_on_the_graphics_card_doesnt_apply_with_one_GPU()
    {
        var view = View(GamingTweaks.GpuPreferenceHighPerformance.Id);
        var result = NewEngine().Apply(GamingTweaks.GpuPreferenceHighPerformance.IdFor(Game));

        Assert.False(view.Applicable);
        Assert.Contains("two", view.NotApplicableReason);
        Assert.False(result.Succeeded);
        Assert.Null(_registry.GetValue(GameGraphicsSettings));
    }

    [Fact]
    public void A_games_GPU_preference_and_its_Auto_HDR_share_one_value_and_each_undo_keeps_the_other()
    {
        _system.Hardware |= HardwareTraits.MultipleGpus | HardwareTraits.HdrDisplay;
        var engine = NewEngine();

        Assert.True(engine.Apply(GamingTweaks.GpuPreferenceHighPerformance.IdFor(Game)).Succeeded);
        var autoHdr = engine.Apply(GamingTweaks.AutoHdrForGame.IdFor(Game));

        Assert.True(autoHdr.Succeeded, autoHdr.Message);
        Assert.Equal(TweakPurpose.Picture, autoHdr.Tweak!.Purpose);
        Assert.Equal(RegistryValue.String("GpuPreference=2;AutoHDREnable=1;"), _registry.GetValue(GameGraphicsSettings));

        Assert.True(engine.UndoTweak(GamingTweaks.GpuPreferenceHighPerformance.IdFor(Game)).Succeeded);
        Assert.Equal(RegistryValue.String("AutoHDREnable=1;"), _registry.GetValue(GameGraphicsSettings));
        Assert.True(engine.UndoTweak(GamingTweaks.AutoHdrForGame.IdFor(Game)).Succeeded);
        Assert.Null(_registry.GetValue(GameGraphicsSettings));
    }

    [Fact]
    public void A_GPU_choice_made_in_Settings_for_the_game_is_put_back_on_undo()
    {
        _system.Hardware |= HardwareTraits.MultipleGpus;
        _registry.SetValue(GameGraphicsSettings, RegistryValue.String("GpuPreference=1;"));
        var engine = NewEngine();

        engine.Apply(GamingTweaks.GpuPreferenceHighPerformance.IdFor(Game));
        Assert.Equal(RegistryValue.String("GpuPreference=2;"), _registry.GetValue(GameGraphicsSettings));
        engine.UndoTweak(GamingTweaks.GpuPreferenceHighPerformance.IdFor(Game));

        Assert.Equal(RegistryValue.String("GpuPreference=1;"), _registry.GetValue(GameGraphicsSettings));
    }

    [Fact]
    public void Best_performance_sets_the_power_mode_plugged_in_and_on_battery_and_keeps_the_Balanced_plan()
    {
        var result = NewEngine().Apply(GamingTweaks.BestPerformancePowerMode.Id);

        Assert.True(result.Succeeded, result.Message);
        Assert.Equal(PowerModes.BestPerformance, _power.GetMode(PowerSource.Ac));
        Assert.Equal(PowerModes.BestPerformance, _power.GetMode(PowerSource.Dc));
        Assert.Equal(PowerPlans.Balanced, _power.Active);
        Assert.Equal(EvidenceTier.Situational, result.Tweak!.Tier);
        // Instant: no restart, so it can go in a per-game profile.
        Assert.Equal((true, false), (result.Tweak.ProfileEligible, result.Tweak.PendingReboot));
    }

    [Fact]
    public void Undoing_Best_performance_puts_back_each_power_mode_it_found()
    {
        _power.SetMode(PowerSource.Dc, PowerModes.BestPowerEfficiency);
        var engine = NewEngine();
        engine.Apply(GamingTweaks.BestPerformancePowerMode.Id);

        var undone = engine.UndoTweak(GamingTweaks.BestPerformancePowerMode.Id);

        Assert.True(undone.Succeeded, undone.Message);
        Assert.Equal((PowerModes.Balanced, PowerModes.BestPowerEfficiency), (_power.GetMode(PowerSource.Ac), _power.GetMode(PowerSource.Dc)));
    }

    [Fact]
    public void Best_performance_set_in_Settings_is_already_set()
    {
        _power.SetMode(PowerSource.Ac, PowerModes.BestPerformance);
        _power.SetMode(PowerSource.Dc, PowerModes.BestPerformance);

        var view = View(GamingTweaks.BestPerformancePowerMode.Id);

        Assert.Equal((TweakState.On, true), (view.State, view.AlreadySet));
    }

    [Theory]
    [InlineData("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c")] // High performance
    [InlineData("4c1e7a3b-6d2f-4e8a-9b5c-e1a7d0c3b201")] // the app's Ultimate Performance
    [InlineData("a1841308-3541-4fab-bc81-f71556f20b4a")] // Power saver
    public void Best_performance_doesnt_apply_while_a_plan_without_power_modes_is_active(string plan)
    {
        _power.Add(new Guid(plan));
        _power.Active = new Guid(plan);

        var view = View(GamingTweaks.BestPerformancePowerMode.Id);
        var result = NewEngine().Apply(GamingTweaks.BestPerformancePowerMode.Id);

        Assert.False(view.Applicable);
        Assert.Contains("Balanced", view.NotApplicableReason);
        Assert.False(result.Succeeded);
        Assert.Equal(PowerModes.Balanced, _power.GetMode(PowerSource.Ac));
    }

    [Fact]
    public void Choosing_the_High_performance_plan_says_power_modes_stop_applying()
    {
        Assert.Contains("Best performance", View(GamingTweaks.HighPerformancePlan.Id).WhatItDoes);
        Assert.Contains("Best performance", View(GamingTweaks.UltimatePerformancePlan.Id).WhatItDoes);
    }

    [Fact]
    public void Undo_refuses_when_the_power_mode_was_changed_in_Settings_since()
    {
        var engine = NewEngine();
        engine.Apply(GamingTweaks.BestPerformancePowerMode.Id);
        _power.SetMode(PowerSource.Ac, PowerModes.BestPowerEfficiency);

        var undone = engine.UndoTweak(GamingTweaks.BestPerformancePowerMode.Id);

        Assert.False(undone.Succeeded);
        Assert.Contains("power mode", undone.Message);
        Assert.Equal(PowerModes.BestPowerEfficiency, _power.GetMode(PowerSource.Ac));
    }

    [Fact]
    public void A_per_game_profile_can_switch_Best_performance_on_but_not_beside_a_plan_that_hides_power_modes()
    {
        var engine = NewEngine();

        var alone = engine.SaveProfile(new GameProfile(Game) { TweakIds = [GamingTweaks.BestPerformancePowerMode.Id] });
        var withPlan = engine.SaveProfile(new GameProfile(Game)
        {
            TweakIds = [GamingTweaks.BestPerformancePowerMode.Id, GamingTweaks.HighPerformancePlan.Id],
        });

        Assert.True(alone.Succeeded, alone.Message);
        Assert.False(withPlan.Succeeded);
        Assert.Contains("Best performance", withPlan.Message);
    }

    [Fact]
    public void Best_performance_can_still_be_undone_after_the_service_restarts()
    {
        var file = Path.Combine(Path.GetTempPath(), $"elynt-journal-{Guid.NewGuid():N}.json");
        var adapters = new SystemAdapters(_registry, _system) { Power = _power };
        try
        {
            new Engine(Catalogue.Default, adapters, new ChangeJournal(new JsonFileJournalStore(file)), "S-1-5-21-test")
                .Apply(GamingTweaks.BestPerformancePowerMode.Id);

            var restarted = new Engine(Catalogue.Default, adapters, new ChangeJournal(new JsonFileJournalStore(file)), "S-1-5-21-test");
            var undone = restarted.UndoTweak(GamingTweaks.BestPerformancePowerMode.Id);

            Assert.True(undone.Succeeded, undone.Message);
            Assert.Equal(PowerModes.Balanced, _power.GetMode(PowerSource.Ac));
        }
        finally
        {
            File.Delete(file);
        }
    }

    private static readonly RegistryLocation UserPresenceQos =
        new(RegistryRoot.LocalMachine, @"SYSTEM\CurrentControlSet\Control\Power\PowerThrottling", "DisableUserPresenceQos");

    [Theory]
    [InlineData(HardwareTraits.Laptop)]
    [InlineData(HardwareTraits.Handheld)]
    public void An_idle_game_is_kept_at_full_speed_on_battery_on_laptops_and_handhelds_after_a_restart(HardwareTraits portable)
    {
        _system.Hardware |= portable;

        var result = NewEngine().Apply(GamingTweaks.IdleGameFullSpeedOnBattery.Id);

        Assert.True(result.Succeeded, result.Message);
        Assert.Equal(RegistryValue.DWord(1), _registry.GetValue(UserPresenceQos));
        Assert.Equal(EvidenceTier.Situational, result.Tweak!.Tier);
        Assert.True(result.Tweak.Risks.HasFlag(RiskFlags.NeedsReboot));
        Assert.Equal((true, false), (result.Tweak.PendingReboot, result.Tweak.ProfileEligible));
    }

    [Fact]
    public void Keeping_an_idle_game_at_full_speed_on_battery_doesnt_apply_to_a_desktop()
    {
        var view = View(GamingTweaks.IdleGameFullSpeedOnBattery.Id);

        Assert.False(view.Applicable);
        Assert.Contains("laptop", view.NotApplicableReason);
    }

    [Fact]
    public void Communications_ducking_off_stops_Windows_lowering_game_sound_during_voice_chat()
    {
        var engine = NewEngine();

        var result = engine.Apply(GamingTweaks.CommunicationsDuckingOff.Id);

        Assert.True(result.Succeeded, result.Message);
        Assert.Equal(RegistryValue.DWord(3), _registry.GetValue(new(RegistryRoot.CurrentUser, @"Software\Microsoft\Multimedia\Audio", "UserDuckingPreference")));
        Assert.Equal((EvidenceTier.Situational, RiskFlags.None), (result.Tweak!.Tier, result.Tweak.Risks));
        Assert.True(engine.UndoTweak(GamingTweaks.CommunicationsDuckingOff.Id).Succeeded);
        Assert.Null(_registry.GetValue(new(RegistryRoot.CurrentUser, @"Software\Microsoft\Multimedia\Audio", "UserDuckingPreference")));
    }

    [Fact]
    public void Multiplane_overlay_off_is_labelled_a_fix_and_waits_for_a_restart()
    {
        var result = NewEngine().Apply(GamingTweaks.MultiplaneOverlayOff.Id);

        Assert.True(result.Succeeded, result.Message);
        Assert.Equal(RegistryValue.DWord(1), _registry.GetValue(
            new(RegistryRoot.LocalMachine, @"SYSTEM\CurrentControlSet\Control\GraphicsDrivers", "DisableOverlays")));
        Assert.Equal((TweakPurpose.Fix, EvidenceTier.Situational), (result.Tweak!.Purpose, result.Tweak.Tier));
        Assert.True(result.Tweak.Risks.HasFlag(RiskFlags.NeedsReboot));
        Assert.True(result.Tweak.PendingReboot);
    }

    private static readonly RegistryLocation StickyKeys =
        new(RegistryRoot.CurrentUser, @"Control Panel\Accessibility\StickyKeys", "Flags");

    private static readonly RegistryLocation FilterKeys =
        new(RegistryRoot.CurrentUser, @"Control Panel\Accessibility\Keyboard Response", "Flags");

    [Fact]
    public void The_Sticky_and_Filter_Keys_shortcuts_are_turned_off_keeping_every_other_accessibility_setting()
    {
        // 511: Sticky Keys itself on, with Windows' default options; 127: Filter Keys on likewise.
        _registry.SetValue(StickyKeys, RegistryValue.String("511"));
        _registry.SetValue(FilterKeys, RegistryValue.String("127"));

        var result = NewEngine().Apply(GamingTweaks.AccessibilityShortcutsOff.Id);

        Assert.True(result.Succeeded, result.Message);
        // Only the shortcut bit (4) goes: Sticky Keys and Filter Keys stay on.
        Assert.Equal(RegistryValue.String("507"), _registry.GetValue(StickyKeys));
        Assert.Equal(RegistryValue.String("123"), _registry.GetValue(FilterKeys));
        Assert.Equal(TweakState.On, result.Tweak!.State);
        // The signed-in session re-reads them, so the shortcuts stop at once.
        Assert.Equal(SessionRefresh.AccessibilityShortcuts, result.Tweak.Refresh);
    }

    [Fact]
    public void A_fresh_account_without_the_values_gets_Windows_defaults_minus_the_shortcuts()
    {
        var engine = NewEngine();

        Assert.True(engine.Apply(GamingTweaks.AccessibilityShortcutsOff.Id).Succeeded);

        Assert.Equal(RegistryValue.String("506"), _registry.GetValue(StickyKeys));
        Assert.Equal(RegistryValue.String("122"), _registry.GetValue(FilterKeys));
        Assert.True(engine.UndoTweak(GamingTweaks.AccessibilityShortcutsOff.Id).Succeeded);
        Assert.Null(_registry.GetValue(StickyKeys));
        Assert.Null(_registry.GetValue(FilterKeys));
        Assert.False(_registry.KeyExists(RegistryRoot.CurrentUser, @"Control Panel\Accessibility\StickyKeys"));
    }

    [Fact]
    public void Shortcuts_already_off_in_Settings_are_already_set()
    {
        _registry.SetValue(StickyKeys, RegistryValue.String("506"));
        _registry.SetValue(FilterKeys, RegistryValue.String("122"));

        var view = View(GamingTweaks.AccessibilityShortcutsOff.Id);

        Assert.Equal((TweakState.On, true), (view.State, view.AlreadySet));
    }

    [Fact]
    public void Undo_keeps_Sticky_Keys_switched_on_in_Settings_since_and_only_puts_the_shortcut_back()
    {
        _registry.SetValue(StickyKeys, RegistryValue.String("510"));
        _registry.SetValue(FilterKeys, RegistryValue.String("126"));
        var engine = NewEngine();
        engine.Apply(GamingTweaks.AccessibilityShortcutsOff.Id);

        // The user turns Sticky Keys itself on in Settings afterwards.
        _registry.SetValue(StickyKeys, RegistryValue.String("507"));
        var undone = engine.UndoTweak(GamingTweaks.AccessibilityShortcutsOff.Id);

        Assert.True(undone.Succeeded, undone.Message);
        Assert.Equal(RegistryValue.String("511"), _registry.GetValue(StickyKeys));
        Assert.Equal(RegistryValue.String("126"), _registry.GetValue(FilterKeys));
    }

    [Fact]
    public void The_shortcuts_tweak_can_still_be_undone_after_the_service_restarts()
    {
        _registry.SetValue(StickyKeys, RegistryValue.String("510"));
        var file = Path.Combine(Path.GetTempPath(), $"elynt-journal-{Guid.NewGuid():N}.json");
        var adapters = new SystemAdapters(_registry, _system) { Power = _power };
        try
        {
            new Engine(Catalogue.Default, adapters, new ChangeJournal(new JsonFileJournalStore(file)), "S-1-5-21-test")
                .Apply(GamingTweaks.AccessibilityShortcutsOff.Id);

            var restarted = new Engine(Catalogue.Default, adapters, new ChangeJournal(new JsonFileJournalStore(file)), "S-1-5-21-test");
            var undone = restarted.UndoTweak(GamingTweaks.AccessibilityShortcutsOff.Id);

            Assert.True(undone.Succeeded, undone.Message);
            Assert.Equal(RegistryValue.String("510"), _registry.GetValue(StickyKeys));
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public void Speed_tweaks_carry_no_purpose_label()
    {
        Assert.Equal(TweakPurpose.Speed, View(GamingTweaks.GameModeOn.Id).Purpose);
    }
}
