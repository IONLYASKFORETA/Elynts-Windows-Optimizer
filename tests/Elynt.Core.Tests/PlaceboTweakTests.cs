using Elynt.Core.Journal;
using Elynt.Core.Power;
using Elynt.Core.Registry;
using Elynt.Core.Tweaks;

namespace Elynt.Core.Tests;

/// <summary>The Gaming section's possible-placebo group, driven through the Engine.</summary>
public class PlaceboTweakTests
{
    private readonly FakeRegistry _registry = new();
    private readonly FakeSystemInfo _system = new();
    private readonly FakeBootConfig _boot = new();
    private readonly FakePowerPlans _power = new();
    private readonly FakeDevices _devices = new();
    private readonly FakeMemoryCompression _memory = new();
    private readonly ChangeJournal _journal = new(new InMemoryJournalStore());

    private SystemAdapters Adapters() =>
        new(_registry, _system) { Boot = _boot, Power = _power, PnpDevices = _devices, MemoryCompression = _memory };

    private Engine NewEngine() => new(Catalogue.Default, Adapters(), _journal, "S-1-5-21-test");

    private TweakView View(string id) => NewEngine().ListTweaks().Single(t => t.Id == id);

    private const string SystemProfile = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile";

    public static TheoryData<string> PlaceboIds() =>
        new(PlaceboTweaks.All.Select(t => t.Id).Concat(PlaceboTweaks.PerGame.Select(t => t.Id)));

    [Fact]
    public void The_group_holds_every_researched_possible_placebo_tweak()
    {
        Assert.Equal(
            [
                "gaming.placebo.core-parking-off", "gaming.placebo.msi-mode-gpu", "gaming.placebo.gpu-interrupt-affinity",
                "gaming.placebo.nagle-off", "gaming.placebo.network-throttling-off",
                "gaming.placebo.nic-interrupt-moderation-off", "gaming.placebo.mmcss-games",
                "gaming.placebo.win32-priority-separation", "gaming.placebo.dynamic-tick-off", "gaming.placebo.hpet-off",
                "gaming.placebo.usb-selective-suspend-off", "gaming.placebo.pcie-link-power-off",
                "gaming.placebo.power-throttling-off", "gaming.placebo.memory-compression-off",
                "gaming.placebo.audio-enhancements-off",
                "gaming.placebo.standby-list-cleaner", "gaming.placebo.visual-effects-performance",
            ],
            PlaceboTweaks.All.Select(t => t.Id));
        Assert.Equal(["gaming.placebo.io-priority-at-launch"], PlaceboTweaks.PerGame.Select(t => t.Id));
    }

    [Theory]
    [InlineData("gaming.placebo.usb-selective-suspend-off", "2a737441-1930-4402-8d77-b2bebba308a3", "48e6b7a6-50f5-4782-a5d4-53bb8f07e226")]
    [InlineData("gaming.placebo.pcie-link-power-off", "501a4d13-42af-4429-9fd1-a8218c268e20", "ee12f906-d277-404b-b6da-e5fa1a576df5")]
    public void A_power_saving_setting_is_turned_off_on_the_active_plan_and_undo_puts_back_both(string id, string subgroup, string setting)
    {
        var (sub, set) = (Guid.Parse(subgroup), Guid.Parse(setting));
        _power.SetSetting(PowerPlans.Balanced, sub, set, PowerSource.Ac, 1);
        _power.SetSetting(PowerPlans.Balanced, sub, set, PowerSource.Dc, 2);
        var engine = NewEngine();

        var result = engine.Apply(id);

        Assert.True(result.Succeeded, result.Message);
        Assert.Equal(TweakState.On, result.Tweak!.State);
        Assert.Equal(0u, _power.GetSetting(PowerPlans.Balanced, sub, set, PowerSource.Ac));
        Assert.Equal(0u, _power.GetSetting(PowerPlans.Balanced, sub, set, PowerSource.Dc));
        Assert.False(result.Tweak.PendingReboot);

        Assert.True(engine.UndoTweak(id).Succeeded);
        Assert.Equal(1u, _power.GetSetting(PowerPlans.Balanced, sub, set, PowerSource.Ac));
        Assert.Equal(2u, _power.GetSetting(PowerPlans.Balanced, sub, set, PowerSource.Dc));
    }

    [Theory]
    [InlineData("gaming.placebo.usb-selective-suspend-off")]
    [InlineData("gaming.placebo.pcie-link-power-off")]
    [InlineData("gaming.placebo.power-throttling-off")]
    public void A_laptop_is_warned_that_turning_power_saving_off_drains_the_battery(string id)
    {
        _system.Hardware |= HardwareTraits.Laptop;

        Assert.Contains(GamingTweaks.LaptopPower.Text, View(id).Warnings);
    }

    [Fact]
    public void The_PCIe_tweak_says_the_High_performance_plan_already_does_it()
    {
        Assert.Contains("High performance", View(PlaceboTweaks.PcieLinkPowerOff.Id).Evidence);
    }

    private const string PowerThrottling = @"SYSTEM\CurrentControlSet\Control\Power\PowerThrottling";

    [Fact]
    public void Power_throttling_is_turned_off_for_the_whole_PC_from_the_next_restart()
    {
        var engine = NewEngine();

        var result = engine.Apply(PlaceboTweaks.PowerThrottlingOff.Id);

        Assert.True(result.Succeeded, result.Message);
        Assert.Equal(RegistryValue.DWord(1), _registry.GetValue(new(RegistryRoot.LocalMachine, PowerThrottling, "PowerThrottlingOff")));
        Assert.True(result.Tweak!.PendingReboot);

        Assert.True(engine.UndoTweak(PlaceboTweaks.PowerThrottlingOff.Id).Succeeded);
        Assert.Null(_registry.GetValue(new(RegistryRoot.LocalMachine, PowerThrottling, "PowerThrottlingOff")));
    }

    [Fact]
    public void Memory_compression_is_turned_off_from_the_next_restart_and_undo_turns_it_back_on()
    {
        var engine = NewEngine();
        Assert.Equal(TweakState.Off, View(PlaceboTweaks.MemoryCompressionOff.Id).State);

        var result = engine.Apply(PlaceboTweaks.MemoryCompressionOff.Id);

        Assert.True(result.Succeeded, result.Message);
        Assert.False(_memory.Enabled);
        Assert.Equal(TweakState.On, result.Tweak!.State);
        Assert.True(result.Tweak.PendingReboot);
        Assert.Contains(result.Tweak.ExactChange, c => c.Contains("Disable-MMAgent -MemoryCompression"));

        Assert.True(engine.UndoTweak(PlaceboTweaks.MemoryCompressionOff.Id).Succeeded);
        Assert.True(_memory.Enabled);
    }

    [Fact]
    public void Undo_has_nothing_to_do_when_something_else_turned_memory_compression_back_on()
    {
        var engine = NewEngine();
        Assert.True(engine.Apply(PlaceboTweaks.MemoryCompressionOff.Id).Succeeded);
        _memory.Enabled = true;

        var result = engine.UndoTweak(PlaceboTweaks.MemoryCompressionOff.Id);

        // It was on before the app turned it off, and it is on again: undo has nothing left to put back.
        Assert.True(result.Succeeded, result.Message);
        Assert.True(_memory.Enabled);
    }

    [Fact]
    public void Memory_compression_doesnt_apply_where_Windows_memory_manager_doesnt_answer()
    {
        _memory.Enabled = null;
        var engine = NewEngine();

        var view = View(PlaceboTweaks.MemoryCompressionOff.Id);
        var result = engine.Apply(PlaceboTweaks.MemoryCompressionOff.Id);

        Assert.False(view.Applicable);
        Assert.False(result.Succeeded);
        Assert.Null(_memory.Enabled);
    }

    [Fact]
    public void A_PC_with_16_GB_or_less_is_warned_that_it_pages_to_disk_sooner_without_compression()
    {
        _system.Hardware |= HardwareTraits.LowMemory;

        Assert.Contains(View(PlaceboTweaks.MemoryCompressionOff.Id).Warnings, w => w.Contains("16 GB"));
    }

    private const string RenderEndpoints = @"SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\Render";

    /// <summary>PKEY_AudioEndpoint_Disable_SysFx, as Windows keeps it with each output's effects.</summary>
    private const string DisableSysFx = "{1da5d803-d492-4edd-8c23-e0c0ffee7f0e},5";

    [Fact]
    public void Audio_enhancements_are_turned_off_on_every_output_with_effects_and_undo_puts_each_back()
    {
        var headset = new RegistryLocation(RegistryRoot.LocalMachine, RenderEndpoints + @"\{aaaaaaaa-0000-0000-0000-000000000001}\FxProperties", DisableSysFx);
        var speakers = new RegistryLocation(RegistryRoot.LocalMachine, RenderEndpoints + @"\{aaaaaaaa-0000-0000-0000-000000000002}\FxProperties", DisableSysFx);
        const string monitor = RenderEndpoints + @"\{aaaaaaaa-0000-0000-0000-000000000003}";
        _registry.SetValue(headset, RegistryValue.DWord(0));
        _registry.CreateKey(RegistryRoot.LocalMachine, speakers.KeyPath);
        _registry.CreateKey(RegistryRoot.LocalMachine, monitor + @"\Properties");
        var engine = NewEngine();

        var result = engine.Apply(PlaceboTweaks.AudioEnhancementsOff.Id);

        Assert.True(result.Succeeded, result.Message);
        Assert.Equal(RegistryValue.DWord(1), _registry.GetValue(headset));
        Assert.Equal(RegistryValue.DWord(1), _registry.GetValue(speakers));
        // An output with no effects has nothing to turn off.
        Assert.False(_registry.KeyExists(RegistryRoot.LocalMachine, monitor + @"\FxProperties"));
        Assert.Equal(TakesEffect.Usual, result.Tweak!.TakesEffect);
        Assert.True(result.Tweak.PendingReboot);

        Assert.True(engine.UndoTweak(PlaceboTweaks.AudioEnhancementsOff.Id).Succeeded);
        Assert.Equal(RegistryValue.DWord(0), _registry.GetValue(headset));
        Assert.Null(_registry.GetValue(speakers));
        Assert.True(_registry.KeyExists(RegistryRoot.LocalMachine, speakers.KeyPath));
    }

    [Fact]
    public void The_audio_tweak_says_it_fixes_broken_sound_rather_than_speed()
    {
        Assert.Equal(TweakPurpose.Fix, View(PlaceboTweaks.AudioEnhancementsOff.Id).Purpose);
    }

    private const string AffinityPolicy = @"Device Parameters\Interrupt Management\Affinity Policy";

    [Fact]
    public void The_graphics_cards_interrupts_move_off_CPU_0_and_only_the_graphics_card_changes()
    {
        _registry.SetValue(new(RegistryRoot.LocalMachine, GpuKey, "ClassGUID"), RegistryValue.String(DisplayClass));
        _registry.SetValue(new(RegistryRoot.LocalMachine, SoundKey, "ClassGUID"), RegistryValue.String("{4d36e96c-e325-11ce-bfc1-08002be10318}"));
        var engine = NewEngine();

        var result = engine.Apply(PlaceboTweaks.GpuInterruptAffinity.Id);

        Assert.True(result.Succeeded, result.Message);
        var policy = $@"{GpuKey}\{AffinityPolicy}";
        // IrqPolicySpecifiedProcessors, with only logical processor 2 in the mask.
        Assert.Equal(RegistryValue.DWord(4), _registry.GetValue(new(RegistryRoot.LocalMachine, policy, "DevicePolicy")));
        Assert.Equal(new RegistryValue(RegistryValueKind.Binary, [0x04, 0, 0, 0, 0, 0, 0, 0]),
            _registry.GetValue(new(RegistryRoot.LocalMachine, policy, "AssignmentSetOverride")));
        Assert.False(_registry.KeyExists(RegistryRoot.LocalMachine, SoundKey + @"\Device Parameters"));
        Assert.True(result.Tweak!.PendingReboot);

        Assert.True(engine.UndoTweak(PlaceboTweaks.GpuInterruptAffinity.Id).Succeeded);
        Assert.False(_registry.KeyExists(RegistryRoot.LocalMachine, GpuKey + @"\Device Parameters"));
    }

    private const string Game = @"C:\Riot Games\VALORANT\live\VALORANT.exe";

    [Fact]
    public void A_games_disk_priority_is_raised_from_its_next_start_and_undo_puts_it_back()
    {
        var io = new RegistryLocation(RegistryRoot.LocalMachine,
            @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options\VALORANT.exe\PerfOptions", "IoPriority");
        var cpu = io with { ValueName = "CpuPriorityClass" };
        _registry.SetValue(cpu, RegistryValue.DWord(3));
        var engine = NewEngine();
        var id = PlaceboTweaks.IoPriorityAtLaunch.IdFor(Game);

        var result = engine.Apply(id);

        Assert.True(result.Succeeded, result.Message);
        Assert.Equal(RegistryValue.DWord(3), _registry.GetValue(io));
        Assert.Equal(TakesEffect.NextGameStart, result.Tweak!.TakesEffect);
        Assert.Equal(EvidenceTier.PossiblePlacebo, result.Tweak.Tier);

        Assert.True(engine.UndoTweak(id).Succeeded);
        Assert.Null(_registry.GetValue(io));
        // The game's CPU priority at launch, another tweak's, stays.
        Assert.Equal(RegistryValue.DWord(3), _registry.GetValue(cpu));
    }

    [Theory]
    [MemberData(nameof(PlaceboIds))]
    public void Each_placebo_tweak_is_listed_in_Gaming_with_why_it_is_likely_placebo_and_sources(string id)
    {
        var view = View(id);

        Assert.Equal(Sections.Gaming, view.Section);
        Assert.Equal(EvidenceTier.PossiblePlacebo, view.Tier);
        Assert.False(string.IsNullOrWhiteSpace(view.Evidence));
        Assert.NotEmpty(view.Sources);
        Assert.All(view.Sources, s => Assert.StartsWith("https://", s.Url));
    }

    [Fact]
    public void Network_throttling_is_turned_off_with_the_all_ones_index()
    {
        var result = NewEngine().Apply(PlaceboTweaks.NetworkThrottlingOff.Id);

        Assert.True(result.Succeeded, result.Message);
        Assert.Equal(RegistryValue.DWord(0xFFFFFFFF),
            _registry.GetValue(new(RegistryRoot.LocalMachine, SystemProfile, "NetworkThrottlingIndex")));
    }

    [Fact]
    public void MMCSS_reserves_10_percent_not_the_popular_0_which_Windows_clamps_to_20()
    {
        var result = NewEngine().Apply(PlaceboTweaks.MmcssGames.Id);

        Assert.True(result.Succeeded, result.Message);
        Assert.Equal(RegistryValue.DWord(10), _registry.GetValue(new(RegistryRoot.LocalMachine, SystemProfile, "SystemResponsiveness")));
        Assert.Equal(RegistryValue.String("High"),
            _registry.GetValue(new(RegistryRoot.LocalMachine, SystemProfile + @"\Tasks\Games", "Scheduling Category")));
        Assert.Contains("clamped to 20", result.Tweak!.Evidence);
    }

    [Fact]
    public void Dynamic_tick_is_turned_off_in_the_boot_settings_and_needs_a_reboot()
    {
        var result = NewEngine().Apply(PlaceboTweaks.DynamicTickOff.Id);

        Assert.True(result.Succeeded, result.Message);
        Assert.Equal("Yes", _boot.Get("disabledynamictick"));
        Assert.True(result.Tweak!.PendingReboot);

        Assert.True(NewEngine().UndoTweak(PlaceboTweaks.DynamicTickOff.Id).Succeeded);
        Assert.Null(_boot.Get("disabledynamictick"));
    }

    private const string Interfaces = @"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces";

    [Fact]
    public void Nagle_is_turned_off_on_every_network_interface_and_undo_puts_each_back()
    {
        var wifi = new RegistryLocation(RegistryRoot.LocalMachine, Interfaces + @"\{11111111-1111-1111-1111-111111111111}", "TcpAckFrequency");
        var ethernet = new RegistryLocation(RegistryRoot.LocalMachine, Interfaces + @"\{22222222-2222-2222-2222-222222222222}", "TcpAckFrequency");
        _registry.SetValue(wifi, RegistryValue.DWord(2));
        _registry.CreateKey(RegistryRoot.LocalMachine, ethernet.KeyPath);
        var engine = NewEngine();

        var result = engine.Apply(PlaceboTweaks.NagleOff.Id);

        Assert.True(result.Succeeded, result.Message);
        Assert.Equal(TweakState.On, result.Tweak!.State);
        Assert.Equal(RegistryValue.DWord(1), _registry.GetValue(wifi));
        Assert.Equal(RegistryValue.DWord(1), _registry.GetValue(ethernet));
        Assert.Equal(RegistryValue.DWord(1), _registry.GetValue(ethernet with { ValueName = "TCPNoDelay" }));

        Assert.True(engine.UndoTweak(PlaceboTweaks.NagleOff.Id).Succeeded);
        Assert.Equal(RegistryValue.DWord(2), _registry.GetValue(wifi));
        Assert.Null(_registry.GetValue(ethernet));
        Assert.True(_registry.KeyExists(RegistryRoot.LocalMachine, ethernet.KeyPath));
    }

    [Fact]
    public void The_Nagle_tweak_says_whether_Windows_still_reads_TCPNoDelay()
    {
        Assert.Contains("TCPNoDelay", View(PlaceboTweaks.NagleOff.Id).Evidence);
        Assert.Contains("not documented", View(PlaceboTweaks.NagleOff.Id).Evidence);
    }

    private const string DisplayClass = "{4d36e968-e325-11ce-bfc1-08002be10318}";
    private const string GpuKey = @"SYSTEM\CurrentControlSet\Enum\PCI\VEN_10DE&DEV_2684&SUBSYS_00000000&REV_A1\4&1a2b3c4d&0&0008";
    private const string SoundKey = @"SYSTEM\CurrentControlSet\Enum\PCI\VEN_8086&DEV_7AD0&SUBSYS_00000000&REV_11\3&11583659&0&FB";
    private const string MsiProperties = @"Device Parameters\Interrupt Management\MessageSignaledInterruptProperties";

    [Fact]
    public void MSI_mode_is_forced_only_on_the_graphics_card_and_is_flagged_as_able_to_stop_boot()
    {
        _registry.SetValue(new(RegistryRoot.LocalMachine, GpuKey, "ClassGUID"), RegistryValue.String(DisplayClass));
        _registry.SetValue(new(RegistryRoot.LocalMachine, SoundKey, "ClassGUID"), RegistryValue.String("{4d36e96c-e325-11ce-bfc1-08002be10318}"));
        var engine = NewEngine();

        var result = engine.Apply(PlaceboTweaks.MsiModeGpu.Id, new ApplyOptions(ConfirmDestructive: true));

        Assert.True(result.Succeeded, result.Message);
        Assert.Equal(RegistryValue.DWord(1), _registry.GetValue(new(RegistryRoot.LocalMachine, GpuKey + "\\" + MsiProperties, "MSISupported")));
        Assert.False(_registry.KeyExists(RegistryRoot.LocalMachine, SoundKey + @"\Device Parameters"));
        Assert.True(result.Tweak!.Risks.HasFlag(RiskFlags.CanStopBoot));
        Assert.Contains(result.Tweak.ExactChange, c => c.Contains("MSISupported"));

        Assert.True(engine.UndoTweak(PlaceboTweaks.MsiModeGpu.Id).Succeeded);
        Assert.False(_registry.KeyExists(RegistryRoot.LocalMachine, GpuKey + @"\Device Parameters"));
    }

    private const string NetClass = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e972-e325-11ce-bfc1-08002be10318}";

    [Fact]
    public void Interrupt_moderation_is_turned_off_only_on_adapters_that_offer_it()
    {
        var nic = new RegistryLocation(RegistryRoot.LocalMachine, NetClass + @"\0001", "*InterruptModeration");
        var virtualAdapter = new RegistryLocation(RegistryRoot.LocalMachine, NetClass + @"\0002", "DriverDesc");
        _registry.SetValue(nic, RegistryValue.String("1"));
        _registry.SetValue(virtualAdapter, RegistryValue.String("WAN Miniport"));
        var engine = NewEngine();

        var result = engine.Apply(PlaceboTweaks.NicInterruptModerationOff.Id);

        Assert.True(result.Succeeded, result.Message);
        Assert.Equal(RegistryValue.String("0"), _registry.GetValue(nic));
        Assert.Null(_registry.GetValue(virtualAdapter with { ValueName = "*InterruptModeration" }));

        Assert.True(engine.UndoTweak(PlaceboTweaks.NicInterruptModerationOff.Id).Succeeded);
        Assert.Equal(RegistryValue.String("1"), _registry.GetValue(nic));
    }

    [Fact]
    public void Undo_refuses_when_something_else_changed_one_interface_since()
    {
        var wifi = new RegistryLocation(RegistryRoot.LocalMachine, Interfaces + @"\{11111111-1111-1111-1111-111111111111}", "TcpAckFrequency");
        _registry.CreateKey(RegistryRoot.LocalMachine, wifi.KeyPath);
        var engine = NewEngine();
        engine.Apply(PlaceboTweaks.NagleOff.Id);
        _registry.SetValue(wifi, RegistryValue.DWord(5));

        var result = engine.UndoTweak(PlaceboTweaks.NagleOff.Id);

        Assert.False(result.Succeeded);
        Assert.Equal(RegistryValue.DWord(5), _registry.GetValue(wifi));
    }

    [Fact]
    public void Core_parking_is_turned_off_on_the_active_plan_for_mains_and_battery_and_undo_puts_back_both()
    {
        _power.SetSetting(PowerPlans.Balanced, PowerSettings.ProcessorSubgroup, PowerSettings.CoreParkingMinCores, PowerSource.Ac, 10);
        _power.SetSetting(PowerPlans.Balanced, PowerSettings.ProcessorSubgroup, PowerSettings.CoreParkingMinCores, PowerSource.Dc, 5);
        var engine = NewEngine();

        var result = engine.Apply(PlaceboTweaks.CoreParkingOff.Id);

        Assert.True(result.Succeeded, result.Message);
        Assert.Equal(TweakState.On, result.Tweak!.State);
        Assert.Equal(100u, _power.GetSetting(PowerPlans.Balanced, PowerSettings.ProcessorSubgroup, PowerSettings.CoreParkingMinCores, PowerSource.Ac));
        Assert.Equal(100u, _power.GetSetting(PowerPlans.Balanced, PowerSettings.ProcessorSubgroup, PowerSettings.CoreParkingMinCores, PowerSource.Dc));

        Assert.True(engine.UndoTweak(PlaceboTweaks.CoreParkingOff.Id).Succeeded);
        Assert.Equal(10u, _power.GetSetting(PowerPlans.Balanced, PowerSettings.ProcessorSubgroup, PowerSettings.CoreParkingMinCores, PowerSource.Ac));
        Assert.Equal(5u, _power.GetSetting(PowerPlans.Balanced, PowerSettings.ProcessorSubgroup, PowerSettings.CoreParkingMinCores, PowerSource.Dc));
    }

    [Fact]
    public void Undo_puts_core_parking_back_on_the_plan_it_changed_even_after_a_plan_switch()
    {
        var engine = NewEngine();
        engine.Apply(PlaceboTweaks.CoreParkingOff.Id);
        _power.SetActive(PowerPlans.HighPerformance);

        Assert.True(engine.UndoTweak(PlaceboTweaks.CoreParkingOff.Id).Succeeded);
        Assert.NotEqual(100u, _power.GetSetting(PowerPlans.Balanced, PowerSettings.ProcessorSubgroup, PowerSettings.CoreParkingMinCores, PowerSource.Ac));
    }

    [Fact]
    public void A_dual_CCD_X3D_CPU_is_warned_that_core_parking_off_defeats_V_Cache_steering()
    {
        _system.Hardware = HardwareTraits.AmdCpu | HardwareTraits.DualCcdX3dCpu;

        Assert.Contains(GamingTweaks.X3dCoreParking.Text, View(PlaceboTweaks.CoreParkingOff.Id).Warnings);
    }

    [Theory]
    [InlineData("gaming.placebo.nagle-off")]
    [InlineData("gaming.placebo.core-parking-off")]
    [InlineData("gaming.placebo.hpet-off")]
    [InlineData("gaming.placebo.memory-compression-off")]
    public void Undo_still_works_after_the_service_restarts(string id)
    {
        _registry.CreateKey(RegistryRoot.LocalMachine, Interfaces + @"\{11111111-1111-1111-1111-111111111111}");
        _devices.Add(Hpet, @"ACPI\PNP0103", enabled: true);
        var tweak = Catalogue.Default.Get(id);
        var before = Elynt.Tests.Shared.SystemSnapshot.Take(Adapters(), tweak);
        var file = Path.Combine(Path.GetTempPath(), $"elynt-journal-{Guid.NewGuid():N}.json");
        try
        {
            var applied = new Engine(Catalogue.Default, Adapters(), new ChangeJournal(new JsonFileJournalStore(file)), "S-1-5-21-test").Apply(id);
            Assert.True(applied.Succeeded, applied.Message);

            var restarted = new Engine(Catalogue.Default, Adapters(), new ChangeJournal(new JsonFileJournalStore(file)), "S-1-5-21-test");
            var reverted = restarted.UndoTweak(id);

            Assert.True(reverted.Succeeded, reverted.Message);
            Assert.Equal(before, Elynt.Tests.Shared.SystemSnapshot.Take(Adapters(), tweak));
        }
        finally
        {
            File.Delete(file);
        }
    }

    private const string Hpet = @"ACPI\PNP0103\0";

    [Fact]
    public void HPET_is_disabled_in_Device_Manager_and_undo_enables_it_again()
    {
        _devices.Add(Hpet, @"ACPI\PNP0103", enabled: true);
        var engine = NewEngine();

        var result = engine.Apply(PlaceboTweaks.HpetOff.Id);

        Assert.True(result.Succeeded, result.Message);
        Assert.False(_devices.IsEnabled(Hpet));
        Assert.True(result.Tweak!.PendingReboot);

        Assert.True(engine.UndoTweak(PlaceboTweaks.HpetOff.Id).Succeeded);
        Assert.True(_devices.IsEnabled(Hpet));
    }

    [Fact]
    public void Undo_refuses_when_the_HPET_device_has_gone_since()
    {
        _devices.Add(Hpet, @"ACPI\PNP0103", enabled: true);
        var engine = NewEngine();
        engine.Apply(PlaceboTweaks.HpetOff.Id);
        _devices.Remove(Hpet);

        var result = engine.UndoTweak(PlaceboTweaks.HpetOff.Id);

        Assert.False(result.Succeeded);
        Assert.Contains("PNP0103", result.Message);
    }
}
