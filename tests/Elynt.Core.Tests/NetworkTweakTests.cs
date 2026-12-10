using Elynt.Core.Journal;
using Elynt.Core.Power;
using Elynt.Core.Profiles;
using Elynt.Core.Qos;
using Elynt.Core.Registry;
using Elynt.Core.Tweaks;

namespace Elynt.Core.Tests;

/// <summary>
/// Gaming's Network group (spec #103 user stories 101, 105–108): caps for background transfers, Wi-Fi power saving, the
/// possible-placebo adapter and priority tweaks, and its notes, driven through the Engine.
/// </summary>
public class NetworkTweakTests
{
    private readonly FakeRegistry _registry = new();
    private readonly FakeSystemInfo _system = new();
    private readonly FakeRemovableApps _apps = new();
    private readonly FakePowerPlans _power = new();
    private readonly FakeQosPolicies _qos = new();
    private readonly ChangeJournal _journal = new(new InMemoryJournalStore());

    private Engine NewEngine() =>
        new(Catalogue.Default, new SystemAdapters(_registry, _system) { Apps = _apps, Power = _power, Qos = _qos }, _journal, "S-1-5-21-test");

    private const string DeliveryOptimizationPolicy = @"SOFTWARE\Policies\Microsoft\Windows\DeliveryOptimization";
    private const string OneDrivePolicy = @"SOFTWARE\Policies\Microsoft\OneDrive";
    private const string Game = @"C:\Games\Shooter\shooter.exe";

    // Power plan > Wireless Adapter Settings > Power Saving Mode, from powercfg /query.
    private static readonly Guid WirelessAdapterSettings = new("19cbb8fa-5279-450e-9fac-8a3d5fedd0c1");
    private static readonly Guid PowerSavingMode = new("12bbebe6-58d6-4636-95bb-3217ef867c1a");
    private const uint MaximumPerformance = 0, MediumPowerSaving = 2;

    [Fact]
    public void Wi_Fi_power_saving_goes_to_Maximum_Performance_on_battery_too_and_can_go_in_a_games_profile()
    {
        _system.Hardware |= HardwareTraits.WifiAdapter;
        // Balanced's own values: Maximum Performance plugged in, Medium Power Saving on battery.
        _power.SetSetting(PowerPlans.Balanced, WirelessAdapterSettings, PowerSavingMode, PowerSource.Dc, MediumPowerSaving);
        var engine = NewEngine();

        var result = engine.Apply(NetworkTweaks.WifiMaximumPerformance.Id);

        Assert.True(result.Succeeded, result.Message);
        Assert.Equal((MaximumPerformance, MaximumPerformance),
            (_power.GetSetting(PowerPlans.Balanced, WirelessAdapterSettings, PowerSavingMode, PowerSource.Ac),
             _power.GetSetting(PowerPlans.Balanced, WirelessAdapterSettings, PowerSavingMode, PowerSource.Dc)));
        Assert.Equal((NetworkTweaks.NetworkGroup, EvidenceTier.Situational, true), (result.Tweak!.Group, result.Tweak.Tier, result.Tweak.ProfileEligible));
        var saved = engine.SaveProfile(new GameProfile(Game) { TweakIds = [NetworkTweaks.WifiMaximumPerformance.Id] });
        Assert.True(saved.Succeeded, saved.Message);
    }

    // Their ids stay, because the Undo history and the journal point at them.
    [Theory]
    [InlineData("gaming.placebo.nagle-off")]
    [InlineData("gaming.placebo.network-throttling-off")]
    [InlineData("gaming.placebo.nic-interrupt-moderation-off")]
    public void V1s_TCP_throttling_index_and_interrupt_moderation_tweaks_move_into_the_Network_group_as_possible_placebo(string id)
    {
        var view = NewEngine().ListTweaks().Single(t => t.Id == id);

        Assert.Equal((Sections.Gaming, NetworkTweaks.NetworkGroup, EvidenceTier.PossiblePlacebo), (view.Section, view.Group, view.Tier));
    }

    [Fact]
    public void Game_traffic_priority_marks_one_games_traffic_DSCP_46_in_a_QoS_policy_that_lasts_and_undo_removes_it()
    {
        var engine = NewEngine();
        var forGame = NetworkTweaks.GameTrafficPriority.IdFor(Game);

        var result = engine.Apply(forGame);

        Assert.True(result.Succeeded, result.Message);
        var policy = Assert.Single(_qos.Policies(QosStore.Persistent));
        // 46 is Expedited Forwarding, the class meant for traffic that can't wait.
        Assert.Equal((Game, (int?)46, (ulong?)null), (policy.App, policy.Dscp, policy.ThrottleBitsPerSecond));
        Assert.Empty(_qos.Policies(QosStore.Active));
        Assert.Equal((EvidenceTier.PossiblePlacebo, NetworkTweaks.NetworkGroup), (result.Tweak!.Tier, result.Tweak.Group));

        var undone = engine.UndoTweak(forGame);

        Assert.True(undone.Succeeded, undone.Message);
        Assert.Empty(_qos.Policies(QosStore.Persistent));
    }

    [Fact]
    public void Undo_refuses_game_traffic_priority_that_something_else_changed_and_says_so_in_plain_words()
    {
        var engine = NewEngine();
        var forGame = NetworkTweaks.GameTrafficPriority.IdFor(Game);
        Assert.True(engine.Apply(forGame).Succeeded);
        var policy = Assert.Single(_qos.Policies(QosStore.Persistent));
        _qos.Set(policy with { Dscp = 8 }, QosStore.Persistent);

        var undone = engine.UndoTweak(forGame);

        Assert.False(undone.Succeeded);
        Assert.StartsWith("Didn't undo this. Something else changed the network priority the app set for shooter.exe. Undoing " +
                          "now would overwrite that, so nothing was changed.", undone.Message);
    }

    [Fact]
    public void The_Network_groups_notes_say_what_to_set_by_hand_for_downloads_and_where_each_game_shows_its_network_stats()
    {
        var notes = NewEngine().ListAdvice().Where(a => a.Group == NetworkTweaks.NetworkGroup).ToList();

        Assert.Equal(2, notes.Count);
        Assert.All(notes, note => Assert.Equal(Sections.Gaming, note.Section));
        Assert.All(notes, note => Assert.NotEmpty(note.Sources));
        var downloads = Assert.Single(notes, n => n.Text.Contains("Allow downloads during gameplay", StringComparison.Ordinal));
        Assert.All(["Steam", "Epic Games Launcher", "Battle.net", "metered"], name => Assert.Contains(name, downloads.Text));
        var stats = Assert.Single(notes, n => n != downloads);
        Assert.All(["Counter-Strike 2", "Valorant", "Overwatch 2", "Fortnite"], game => Assert.Contains(game, stats.Text));
    }

    [Fact]
    public void A_wired_only_PC_isnt_offered_Wi_Fi_power_saving() =>
        Assert.DoesNotContain(NewEngine().ListTweaks(), t => t.Id == NetworkTweaks.WifiMaximumPerformance.Id);

    /// <summary>The Network adapters device class, where each adapter keeps its Advanced and power settings.</summary>
    private const string NetworkAdapters = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e972-e325-11ce-bfc1-08002be10318}";

    [Fact]
    public void Energy_Efficient_Ethernet_goes_off_on_each_adapter_that_has_it_after_a_restart_and_stays_out_of_profiles()
    {
        _registry.SetValue(new(RegistryRoot.LocalMachine, $@"{NetworkAdapters}\0001", "*EEE"), RegistryValue.String("1"));
        _registry.SetValue(new(RegistryRoot.LocalMachine, $@"{NetworkAdapters}\0002", "DriverDesc"), RegistryValue.String("Wi-Fi 6E AX211"));
        var engine = NewEngine();

        var result = engine.Apply(NetworkTweaks.EnergyEfficientEthernetOff.Id);

        Assert.True(result.Succeeded, result.Message);
        Assert.Equal(RegistryValue.String("0"), _registry.GetValue(new(RegistryRoot.LocalMachine, $@"{NetworkAdapters}\0001", "*EEE")));
        Assert.Null(_registry.GetValue(new(RegistryRoot.LocalMachine, $@"{NetworkAdapters}\0002", "*EEE")));
        Assert.Equal((EvidenceTier.PossiblePlacebo, NetworkTweaks.NetworkGroup, true, false),
            (result.Tweak!.Tier, result.Tweak.Group, result.Tweak.PendingReboot, result.Tweak.ProfileEligible));
        Assert.False(engine.SaveProfile(new GameProfile(Game) { TweakIds = [NetworkTweaks.EnergyEfficientEthernetOff.Id] }).Succeeded);
    }

    [Fact]
    public void Windows_is_stopped_turning_off_each_network_adapter_to_save_power_after_a_restart()
    {
        _registry.SetValue(new(RegistryRoot.LocalMachine, $@"{NetworkAdapters}\0001", "NetCfgInstanceId"), RegistryValue.String("{6b0f8a3e-0001}"));
        _registry.SetValue(new(RegistryRoot.LocalMachine, $@"{NetworkAdapters}\0002", "NetCfgInstanceId"), RegistryValue.String("{6b0f8a3e-0002}"));
        // The class's own settings key, which isn't an adapter.
        _registry.CreateKey(RegistryRoot.LocalMachine, $@"{NetworkAdapters}\Configuration");

        var result = NewEngine().Apply(NetworkTweaks.AdapterPowerOffAllowedOff.Id);

        Assert.True(result.Succeeded, result.Message);
        // 0x18: Windows may not turn the device off, and doesn't arm it to wake the PC (Microsoft's documented value).
        Assert.Equal(RegistryValue.DWord(24), _registry.GetValue(new(RegistryRoot.LocalMachine, $@"{NetworkAdapters}\0001", "PnPCapabilities")));
        Assert.Equal(RegistryValue.DWord(24), _registry.GetValue(new(RegistryRoot.LocalMachine, $@"{NetworkAdapters}\0002", "PnPCapabilities")));
        Assert.Null(_registry.GetValue(new(RegistryRoot.LocalMachine, $@"{NetworkAdapters}\Configuration", "PnPCapabilities")));
        Assert.Equal((EvidenceTier.PossiblePlacebo, NetworkTweaks.NetworkGroup, true, false),
            (result.Tweak!.Tier, result.Tweak.Group, result.Tweak.PendingReboot, result.Tweak.ProfileEligible));
    }

    [Fact]
    public void Capping_OneDrive_limits_its_uploads_and_downloads_once_OneDrive_restarts()
    {
        _apps.Install(AppRemovalTweaks.OneDrive.PackageName);

        var result = NewEngine().Apply(NetworkTweaks.OneDriveBandwidthCap.Id);

        Assert.True(result.Succeeded, result.Message);
        // 2 Mbit/s up and 20 Mbit/s down, in OneDrive's KB/s.
        Assert.Equal(RegistryValue.DWord(250), _registry.GetValue(new(RegistryRoot.CurrentUser, OneDrivePolicy, "UploadBandwidthLimit")));
        Assert.Equal(RegistryValue.DWord(2500), _registry.GetValue(new(RegistryRoot.CurrentUser, OneDrivePolicy, "DownloadBandwidthLimit")));
        Assert.Equal((TakesEffect.OneDriveRestart, NetworkTweaks.NetworkGroup, EvidenceTier.Situational),
            (result.Tweak!.TakesEffect, result.Tweak.Group, result.Tweak.Tier));
    }

    [Fact]
    public void A_PC_without_OneDrive_isnt_offered_its_cap_and_applying_it_changes_nothing()
    {
        var engine = NewEngine();

        Assert.DoesNotContain(engine.ListTweaks(), t => t.Id == NetworkTweaks.OneDriveBandwidthCap.Id);
        var result = engine.Apply(NetworkTweaks.OneDriveBandwidthCap.Id);
        Assert.False(result.Succeeded);
        Assert.Contains("OneDrive isn't installed", result.Message);
        Assert.Null(_registry.GetValue(new(RegistryRoot.CurrentUser, OneDrivePolicy, "UploadBandwidthLimit")));
    }

    [Fact]
    public void Capping_Windows_Update_downloads_holds_its_background_downloads_to_a_fifth_of_the_line()
    {
        var result = NewEngine().Apply(NetworkTweaks.WindowsUpdateDownloadCap.Id);

        Assert.True(result.Succeeded, result.Message);
        Assert.Equal(RegistryValue.DWord(20),
            _registry.GetValue(new(RegistryRoot.LocalMachine, DeliveryOptimizationPolicy, "DOPercentageMaxBackgroundBandwidth")));
        Assert.Equal((Sections.Gaming, NetworkTweaks.NetworkGroup, EvidenceTier.Situational), (result.Tweak!.Section, result.Tweak.Group, result.Tweak.Tier));
    }
}
