using Elynt.Core.Drivers;
using Elynt.Core.Journal;
using Elynt.Core.Profiles;
using Elynt.Core.Tweaks;

namespace Elynt.Core.Tests;

/// <summary>
/// AMD's driver settings as tweaks, through the Engine's commands on fake ADLX 3D settings: for all games only, clash
/// groups saved and undone as one change, AMD Software's own changes, drift reported live by ADLX's settings-changed
/// event, and where they show.
/// </summary>
public class AmdDriverSettingTests
{
    private readonly FakeAdlx3dSettings _amd = new();
    private readonly FakeRegistry _registry = new();
    private readonly FakeSystemInfo _system = new() { Hardware = HardwareTraits.AmdGpu | HardwareTraits.AmdCpu | HardwareTraits.VrrDisplay };
    private readonly ChangeJournal _journal = new(new InMemoryJournalStore());

    private static string AntiLag => AmdDriverTweaks.AntiLagOn.Id;

    [Fact]
    public void Anti_Lag_goes_on_at_its_Anti_Lag_level_and_undo_puts_back_the_level_and_switch_it_had()
    {
        _amd.SetInAmdSoftware(AmdAdlxSettings.AntiLag, enabled: false, AmdAdlxSettings.AntiLagNextLevel);
        var before = _amd.Describe();
        var engine = NewEngine();

        var on = engine.Apply(AntiLag);

        Assert.True(on.Succeeded, on.Message);
        Assert.Equal(TweakState.On, on.Tweak!.State);
        Assert.Equal(new Adlx3dFeature(true, AmdAdlxSettings.AntiLagLevel), _amd.Get(AmdAdlxSettings.AntiLag));

        var off = engine.UndoTweak(AntiLag);

        Assert.True(off.Succeeded, off.Message);
        Assert.Equal(before, _amd.Describe());
    }

    [Fact]
    public void Anti_Lag_switches_Chill_off_and_undo_puts_both_back_as_one_change()
    {
        _amd.SetInAmdSoftware(AmdAdlxSettings.Chill, enabled: true);
        var before = _amd.Describe();
        var engine = NewEngine();

        var on = engine.Apply(AntiLag);

        Assert.True(on.Succeeded, on.Message);
        Assert.False(_amd.Get(AmdAdlxSettings.Chill)!.Enabled);

        var off = engine.UndoTweak(AntiLag);

        Assert.True(off.Succeeded, off.Message);
        Assert.Equal(before, _amd.Describe());
        Assert.Single(engine.ListHistory(), change => change.TweakId == AntiLag);
    }

    [Fact]
    public void A_clash_group_saved_in_the_journal_file_is_still_put_back_whole_after_a_service_restart()
    {
        _amd.SetInAmdSoftware(AmdAdlxSettings.Chill, enabled: true);
        var before = _amd.Describe();
        var journalFile = Path.Combine(Path.GetTempPath(), $"elynt-journal-{Guid.NewGuid():N}.json");
        try
        {
            new Engine(Catalogue.Default, Adapters(), new ChangeJournal(new JsonFileJournalStore(journalFile)), "S-1-5-21-test").Apply(AntiLag);

            var restarted = new Engine(Catalogue.Default, Adapters(), new ChangeJournal(new JsonFileJournalStore(journalFile)), "S-1-5-21-test");
            var off = restarted.UndoTweak(AntiLag);

            Assert.True(off.Succeeded, off.Message);
            Assert.Equal(before, _amd.Describe());
        }
        finally
        {
            File.Delete(journalFile);
        }
    }

    [Fact]
    public void Turning_Chill_on_in_AMD_Software_is_drift_and_undo_leaves_it_alone()
    {
        var engine = NewEngine();
        engine.Apply(AntiLag);
        _amd.SetInAmdSoftware(AmdAdlxSettings.Chill, enabled: true);
        var after = _amd.Describe();

        var drift = engine.CheckDrift();
        var off = engine.UndoTweak(AntiLag);

        Assert.Contains(drift.Drifted, d => d.TweakId == AntiLag);
        Assert.False(off.Succeeded);
        Assert.Contains("AMD's own app", off.Message);
        Assert.Equal(after, _amd.Describe());
    }

    [Fact]
    public void Undo_is_refused_when_a_setting_in_the_clash_group_was_changed_in_AMD_Software_even_with_the_apps_value_still_on()
    {
        _amd.SetInAmdSoftware(AmdAdlxSettings.WaitForVerticalRefresh, enabled: true, AmdAdlxSettings.VsyncOnUnlessAppSpecifies);
        var engine = NewEngine();
        engine.Apply(AmdDriverTweaks.EnhancedSyncOn.Id);
        // VSync stays off while Enhanced Sync is on; only its mode changes.
        _amd.SetInAmdSoftware(AmdAdlxSettings.WaitForVerticalRefresh, enabled: false, AmdAdlxSettings.VsyncAlwaysOff);
        var after = _amd.Describe();

        var off = engine.UndoTweak(AmdDriverTweaks.EnhancedSyncOn.Id);

        Assert.Equal(TweakState.On, engine.ListTweaks().Single(t => t.Id == AmdDriverTweaks.EnhancedSyncOn.Id).State);
        Assert.False(off.Succeeded);
        Assert.Contains("can't be on together with \"Radeon Enhanced Sync\"", off.Message);
        Assert.Equal(after, _amd.Describe());
    }

    [Fact]
    public void Enhanced_Sync_switches_VSync_off_and_undo_lets_VSync_come_back_in_the_mode_it_had()
    {
        _amd.SetInAmdSoftware(AmdAdlxSettings.WaitForVerticalRefresh, enabled: true, AmdAdlxSettings.VsyncOnUnlessAppSpecifies);
        var before = _amd.Describe();
        var engine = NewEngine();

        var on = engine.Apply(AmdDriverTweaks.EnhancedSyncOn.Id);

        Assert.True(on.Succeeded, on.Message);
        Assert.Equal(new Adlx3dFeature(false, AmdAdlxSettings.VsyncOnUnlessAppSpecifies), _amd.Get(AmdAdlxSettings.WaitForVerticalRefresh));

        var off = engine.UndoTweak(AmdDriverTweaks.EnhancedSyncOn.Id);

        Assert.True(off.Succeeded, off.Message);
        Assert.Equal(before, _amd.Describe());
    }

    [Fact]
    public void Anti_Lag_turned_on_in_AMD_Software_shows_as_already_set_with_nothing_of_the_apps_to_undo()
    {
        _amd.SetInAmdSoftware(AmdAdlxSettings.AntiLag, enabled: true, AmdAdlxSettings.AntiLagLevel);

        var view = NewEngine().ListTweaks().Single(t => t.Id == AntiLag);

        Assert.Equal((TweakState.On, true, false), (view.State, view.AlreadySet, view.CanUndo));
    }

    [Fact]
    public void Anti_Lag_Next_on_in_AMD_Software_isnt_the_Anti_Lag_level_so_the_switch_shows_off()
    {
        _amd.SetInAmdSoftware(AmdAdlxSettings.AntiLag, enabled: true, AmdAdlxSettings.AntiLagNextLevel);

        var view = NewEngine().ListTweaks().Single(t => t.Id == AntiLag);

        Assert.Equal(TweakState.Off, view.State);
    }

    [Fact]
    public void ADLXs_settings_changed_event_tells_the_window_to_check_for_drift_straight_away()
    {
        var engine = NewEngine();
        engine.Apply(AntiLag);
        var seen = engine.DriverSettingsChanges();
        Assert.Equal(seen, engine.DriverSettingsChanges());

        _amd.SetInAmdSoftware(AmdAdlxSettings.Chill, enabled: true);

        Assert.NotEqual(seen, engine.DriverSettingsChanges());
        Assert.Contains(engine.CheckDrift().Drifted, d => d.TweakId == AntiLag);
    }

    [Fact]
    public void A_PC_whose_drivers_report_no_changes_counts_none()
    {
        var engine = new Engine(Catalogue.Default, new SystemAdapters(_registry, _system), _journal, "S-1-5-21-test");

        Assert.Equal(0, engine.DriverSettingsChanges());
    }

    [Fact]
    public void The_latency_frame_cap_and_sync_settings_are_situational_and_Chill_is_a_power_and_heat_setting()
    {
        var tweaks = AmdTweaks(NewEngine());

        Assert.Equal(
            ["Anti-Lag: On", "Max frame rate: 60 fps", "Max frame rate: 117 fps", "Max frame rate: 141 fps", "Max frame rate: 162 fps",
             "Max frame rate: 237 fps", "Enhanced Sync: On", "Vertical sync: Off", "Vertical sync: On", "Radeon Chill: On"],
            tweaks.Select(t => t.Name));
        Assert.All(tweaks, t => Assert.Equal(EvidenceTier.Situational, t.Tier));
        Assert.Equal(["Radeon Chill: On"], tweaks.Where(t => t.Purpose == TweakPurpose.PowerAndHeat).Select(t => t.Name));
    }

    [Fact]
    public void Each_AMD_setting_is_for_all_games_only_and_says_a_games_own_value_is_set_in_AMD_Software()
    {
        var tweaks = AmdTweaks(NewEngine());

        Assert.All(tweaks, t =>
        {
            Assert.Equal((true, false), (t.AllGames, t.PerGame));
            Assert.Contains("set a game's own value in AMD Software", t.WhatItDoes);
        });
        Assert.DoesNotContain(Catalogue.Default.Tweaks, t => t.DriverVendor == GpuVendor.Amd && t.PerGame);
        Assert.Contains("for one game", new AmdDriverSettings(_amd).WhyNotOffered(AmdAdlxSettings.AntiLag, @"C:\Games\Shooter\shooter.exe"));
    }

    [Fact]
    public void Anti_Lag_Next_and_Reset_Shader_Cache_are_not_offered()
    {
        var amd = Catalogue.Default.Tweaks.Where(t => t.DriverVendor == GpuVendor.Amd).ToList();
        var steps = amd.SelectMany(t => t.Steps).OfType<DriverSettingStep>().ToList();

        Assert.NotEmpty(steps);
        Assert.All(steps, step => Assert.Contains(step.Setting, (uint[])
            [AmdAdlxSettings.AntiLag, AmdAdlxSettings.Chill, AmdAdlxSettings.EnhancedSync, AmdAdlxSettings.WaitForVerticalRefresh, AmdAdlxSettings.FrameRateTargetControl]));
        Assert.All(steps.Where(step => step.Setting == AmdAdlxSettings.AntiLag),
            step => Assert.Equal(AmdAdlxSettings.AntiLagLevel, AmdAdlxSettings.Feature(step.Value).Value));
        Assert.DoesNotContain(amd, t => t.Name.Contains("Next", StringComparison.OrdinalIgnoreCase) || t.Name.Contains("shader", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void AMDs_settings_take_effect_when_a_game_next_starts_and_stay_out_of_per_game_profiles()
    {
        var engine = NewEngine();

        var view = engine.ListTweaks().Single(t => t.Id == AntiLag);
        var saved = engine.SaveProfile(new GameProfile(@"C:\Games\Shooter\shooter.exe") { TweakIds = [AntiLag] });

        Assert.Equal((false, TakesEffect.NextGameStart), (view.ProfileEligible, view.TakesEffect));
        Assert.False(saved.Succeeded);
    }

    [Fact]
    public void A_frame_cap_is_picked_from_common_caps_and_the_default_puts_back_the_cap_AMD_Software_had()
    {
        var engine = NewEngine();

        engine.Choose(AmdDriverTweaks.MaxFrameRateChoice.Id, AmdDriverTweaks.MaxFrameRate141.Id);
        var other = engine.Choose(AmdDriverTweaks.MaxFrameRateChoice.Id, AmdDriverTweaks.MaxFrameRate162.Id);

        Assert.True(other.Succeeded, other.Message);
        Assert.Equal(new Adlx3dFeature(true, 162), _amd.Get(AmdAdlxSettings.FrameRateTargetControl));

        var none = engine.Choose(AmdDriverTweaks.MaxFrameRateChoice.Id, null);

        Assert.True(none.Succeeded, none.Message);
        Assert.Equal(new Adlx3dFeature(false, 150), _amd.Get(AmdAdlxSettings.FrameRateTargetControl));
    }

    [Fact]
    public void VSync_on_switches_Enhanced_Sync_off_and_the_default_puts_it_back()
    {
        _amd.SetInAmdSoftware(AmdAdlxSettings.EnhancedSync, enabled: true);
        var before = _amd.Describe();
        var engine = NewEngine();

        var on = engine.Choose(AmdDriverTweaks.VerticalSyncChoice.Id, AmdDriverTweaks.VerticalSyncOn.Id);

        Assert.True(on.Succeeded, on.Message);
        Assert.Equal(new Adlx3dFeature(true, AmdAdlxSettings.VsyncAlwaysOn), _amd.Get(AmdAdlxSettings.WaitForVerticalRefresh));
        Assert.False(_amd.Get(AmdAdlxSettings.EnhancedSync)!.Enabled);

        var back = engine.Choose(AmdDriverTweaks.VerticalSyncChoice.Id, null);

        Assert.True(back.Succeeded, back.Message);
        Assert.Equal(before, _amd.Describe());
    }

    [Fact]
    public void Chill_switches_Anti_Lag_and_Boost_off_and_undo_puts_both_back()
    {
        _amd.SetInAmdSoftware(AmdAdlxSettings.AntiLag, enabled: true, AmdAdlxSettings.AntiLagNextLevel);
        _amd.SetInAmdSoftware(AmdAdlxSettings.Boost, enabled: true);
        var before = _amd.Describe();
        var engine = NewEngine();

        var on = engine.Apply(AmdDriverTweaks.ChillOn.Id);

        Assert.True(on.Succeeded, on.Message);
        Assert.Equal((true, false, false),
            (_amd.Get(AmdAdlxSettings.Chill)!.Enabled, _amd.Get(AmdAdlxSettings.AntiLag)!.Enabled, _amd.Get(AmdAdlxSettings.Boost)!.Enabled));

        var off = engine.UndoTweak(AmdDriverTweaks.ChillOn.Id);

        Assert.True(off.Succeeded, off.Message);
        Assert.Equal(before, _amd.Describe());
    }

    [Fact]
    public void On_a_GPU_without_Radeon_Boost_Chill_saves_and_puts_back_the_rest_of_its_clash_group()
    {
        _amd.Unsupported(AmdAdlxSettings.Boost);
        _amd.SetInAmdSoftware(AmdAdlxSettings.AntiLag, enabled: true);
        var before = _amd.Describe();
        var engine = NewEngine();

        var on = engine.Apply(AmdDriverTweaks.ChillOn.Id);
        var off = engine.UndoTweak(AmdDriverTweaks.ChillOn.Id);

        Assert.True(on.Succeeded, on.Message);
        Assert.True(off.Succeeded, off.Message);
        Assert.Equal(before, _amd.Describe());
    }

    [Fact]
    public void Turning_Chill_on_undoes_the_apps_own_Anti_Lag_first_so_neither_shows_as_changed_outside_the_app()
    {
        var before = _amd.Describe();
        var engine = NewEngine();
        engine.Apply(AntiLag);

        var chill = engine.Apply(AmdDriverTweaks.ChillOn.Id);

        Assert.True(chill.Succeeded, chill.Message);
        Assert.Contains("Anti-Lag: On", chill.Message);
        Assert.Empty(engine.CheckDrift().Drifted);
        var states = engine.ListTweaks().Where(t => t.Id == AntiLag || t.Id == AmdDriverTweaks.ChillOn.Id).ToDictionary(t => t.Id, t => (t.State, t.CanUndo));
        Assert.Equal((TweakState.Off, false), states[AntiLag]);
        Assert.Equal((TweakState.On, true), states[AmdDriverTweaks.ChillOn.Id]);

        Assert.True(engine.UndoTweak(AmdDriverTweaks.ChillOn.Id).Succeeded);
        Assert.Equal(before, _amd.Describe());
    }

    [Fact]
    public void VSync_off_doesnt_switch_Enhanced_Sync_off_so_the_apps_Enhanced_Sync_stays()
    {
        var engine = NewEngine();
        engine.Apply(AmdDriverTweaks.EnhancedSyncOn.Id);

        var off = engine.Choose(AmdDriverTweaks.VerticalSyncChoice.Id, AmdDriverTweaks.VerticalSyncOff.Id);

        Assert.True(off.Succeeded, off.Message);
        Assert.True(_amd.Get(AmdAdlxSettings.EnhancedSync)!.Enabled);
        Assert.Equal(TweakState.On, engine.ListTweaks().Single(t => t.Id == AmdDriverTweaks.EnhancedSyncOn.Id).State);
    }

    [Fact]
    public void A_setting_this_GPU_doesnt_support_is_hidden()
    {
        _amd.Unsupported(AmdAdlxSettings.Chill);

        var tweaks = NewEngine().ListTweaks();

        Assert.DoesNotContain(tweaks, t => t.Id == AmdDriverTweaks.ChillOn.Id);
        Assert.Contains(tweaks, t => t.Id == AntiLag);
    }

    [Fact]
    public void Nothing_from_AMDs_driver_shows_on_a_PC_without_AMD_graphics()
    {
        _system.Hardware = HardwareTraits.NvidiaGpu | HardwareTraits.AmdCpu;

        Assert.Empty(AmdTweaks(NewEngine()));
    }

    [Fact]
    public void Nothing_from_AMDs_driver_shows_when_its_settings_cant_be_read()
    {
        _amd.UnavailableReason = "AMD's driver settings can't be changed: the app's bridge to AMD's driver is too old.";
        var engine = NewEngine();

        var tweaks = AmdTweaks(engine);
        var on = engine.Apply(AntiLag);

        Assert.Empty(tweaks);
        Assert.False(on.Succeeded);
        Assert.Contains("bridge to AMD's driver is too old", on.Message);
    }

    // ---- helpers ----

    private static List<TweakView> AmdTweaks(Engine engine) =>
        [.. engine.ListTweaks().Where(t => t.Id.StartsWith("gaming.amd-", StringComparison.Ordinal))];

    private Engine NewEngine() => new(Catalogue.Default, Adapters(), _journal, "S-1-5-21-test");

    private SystemAdapters Adapters() => new(_registry, _system)
    {
        DriverSettings = [new AmdDriverSettings(_amd)],
    };
}
