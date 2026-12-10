using Elynt.Core.Bios;
using Elynt.Core.Checks;
using Elynt.Core.Drivers;
using Elynt.Core.Journal;
using Elynt.Core.Power;
using Elynt.Core.Tuning;
using Elynt.Core.Tweaks;

namespace Elynt.Core.Tests.Checks;

/// <summary>
/// The PC checks of the PC as it is, through the Engine's commands: each gives found, OK or can't tell from scripted
/// readings, laptops skip what doesn't fit them, and "This is on purpose" holds until the reading changes.
/// </summary>
public class PcCheckTests
{
    private readonly FakeSystemInfo _system = new() { Hardware = HardwareTraits.NvidiaGpu | HardwareTraits.AmdCpu };
    private readonly FakeDisplays _displays = new();
    private readonly FakeDisks _disks = new();
    private readonly FakeGameSources _games = new();
    private readonly FakePowerPlans _power = new();
    private readonly FakeHardwareInfo _hardware = new();
    private readonly FakeGpuLinks _cards = new();
    private readonly FakeNvml _nvml = new();
    // The PC's dismissals, shared by every account's Engine as the service shares its file.
    private readonly InMemoryDismissalStore _dismissals = new();
    private int _gogGames;
    // NVIDIA's BAR1 rule stays off, as in the service, until a test turns it on to check the rule itself.
    private bool _judgeBar1;

    // Set, since the fake reads a value never set as 0, which would be a cap of 0%.
    public PcCheckTests() => MaxProcessorState(100);

    private Engine NewEngine(string user = "S-1-5-21-test") => new(
        Catalogue.Default,
        new SystemAdapters(new FakeRegistry(), _system, _hardware, Games: _games)
        {
            Disks = _disks,
            Power = _power,
            GpuLinks = [_cards, new NvidiaGpuLinks(_nvml, judgeBar1: _judgeBar1)],
        },
        new ChangeJournal(new InMemoryJournalStore()),
        user,
        checkDismissals: _dismissals);

    /// <summary>A game GOG Galaxy installed in <paramref name="folder"/>.</summary>
    private void Game(string name, string folder) => _games
        .Key($@"SOFTWARE\WOW6432Node\GOG.com\Games\{++_gogGames}", ("gameName", name), ("path", folder))
        .Directory(folder);

    private IReadOnlyList<CheckView> Checks(Engine? engine = null) => (engine ?? NewEngine()).ListChecks(_displays.Readings()).Checks;

    private IReadOnlyList<CheckView> Rows(CheckDefinition check) => [.. Checks().Where(c => c.CheckId == check.Id)];

    // ---- Refresh rate ----

    [Fact]
    public void A_monitor_below_its_top_refresh_rate_is_found_with_a_button_for_Windows_display_settings()
    {
        _displays.Monitor("LG 27GL850", 60, offers: [60, 120, 144, 165]);

        var row = Assert.Single(Rows(CheckCatalogue.RefreshRate));

        Assert.Equal(CheckState.Found, row.State);
        Assert.Equal("LG 27GL850 runs at 60 Hz", row.Title);
        Assert.Equal("It can do 165 Hz at 2560 × 1440. Frames above 60 a second never reach the screen.", row.Line);
        Assert.Equal("Display", row.Area);
        Assert.Equal((CheckFixKind.DisplaySettings, "Display settings"), (row.Fix.Kind, row.Fix.Button));
    }

    [Fact]
    public void A_monitor_at_59_94_Hz_counts_as_at_its_top_60_Hz()
    {
        _displays.Monitor("Dell P2419H", 59.94, offers: [59, 60], width: 1920, height: 1080);

        var row = Assert.Single(Rows(CheckCatalogue.RefreshRate));

        Assert.Equal((CheckState.Ok, "Dell P2419H at its top 60 Hz"), (row.State, row.Title));
    }

    [Fact]
    public void An_interlaced_mode_with_a_higher_rate_is_ignored()
    {
        _displays.Monitor("Samsung TV", 60, offers: [50, 60], width: 1920, height: 1080,
            moreModes: [new DisplayMode(1920, 1080, 120, Interlaced: true)]);

        Assert.Equal(CheckState.Ok, Assert.Single(Rows(CheckCatalogue.RefreshRate)).State);
    }

    [Fact]
    public void A_higher_rate_at_another_resolution_is_not_counted()
    {
        _displays.Monitor("LG 27GL850", 60, offers: [60], moreModes: [new DisplayMode(1920, 1080, 144)]);

        Assert.Equal(CheckState.Ok, Assert.Single(Rows(CheckCatalogue.RefreshRate)).State);
    }

    [Fact]
    public void A_monitor_with_no_modes_listed_at_its_resolution_is_cant_tell()
    {
        _displays.Monitor("USB display", 60, offers: [], width: 1366, height: 768);

        var row = Assert.Single(Rows(CheckCatalogue.RefreshRate));

        Assert.Equal((CheckState.CantTell, "Can't tell USB display's top refresh rate"), (row.State, row.Title));
    }

    [Fact]
    public void Monitors_the_window_could_not_read_are_cant_tell_with_the_reason()
    {
        var row = Assert.Single(NewEngine().ListChecks(new DesktopReadings(null, "Windows didn't list the monitors.")).Checks,
            c => c.CheckId == CheckCatalogue.RefreshRate.Id);

        Assert.Equal(CheckState.CantTell, row.State);
        Assert.Contains("Windows didn't list the monitors.", row.Line);
    }

    // ---- Monitor cable ----

    [Fact]
    public void A_main_monitor_on_the_motherboard_while_a_graphics_card_is_fitted_is_found_with_advice()
    {
        _displays.Chips.Add(FakeDisplays.GraphicsCard);
        _displays.Monitor("LG 27GL850", 165, offers: [165], chip: FakeDisplays.ProcessorGraphics);

        var row = Assert.Single(Rows(CheckCatalogue.MonitorCable));

        Assert.Equal((CheckState.Found, "Your main monitor is plugged into the motherboard", false), (row.State, row.Title, row.Note));
        Assert.Equal(CheckFixKind.Advice, row.Fix.Kind);
        Assert.Null(row.Fix.Button);
    }

    [Fact]
    public void A_main_monitor_on_the_graphics_card_is_OK()
    {
        _displays.Monitor("LG 27GL850", 165, offers: [165]);

        var row = Assert.Single(Rows(CheckCatalogue.MonitorCable));

        Assert.Equal((CheckState.Ok, "LG 27GL850 is on the graphics card"), (row.State, row.Title));
    }

    [Fact]
    public void A_second_monitor_on_the_motherboard_gets_only_a_soft_note()
    {
        _displays.Monitor("LG 27GL850", 165, offers: [165])
            .Monitor("Dell P2419H", 60, offers: [60], chip: FakeDisplays.ProcessorGraphics);

        var second = Assert.Single(Rows(CheckCatalogue.MonitorCable), c => c.State == CheckState.Found);

        Assert.True(second.Note);
        Assert.Equal("A second monitor is on the motherboard", second.Title);
    }

    [Fact]
    public void Without_a_graphics_card_the_motherboard_is_where_monitors_belong_so_nothing_is_listed()
    {
        _displays.Monitor("LG 27GL850", 60, offers: [60], chip: FakeDisplays.ProcessorGraphics);

        Assert.Empty(Rows(CheckCatalogue.MonitorCable));
    }

    [Fact]
    public void Laptops_skip_the_monitor_cable_check()
    {
        _system.Hardware |= HardwareTraits.Laptop;
        _displays.Chips.Add(FakeDisplays.GraphicsCard);
        _displays.Monitor("Built-in screen", 60, offers: [60, 165], chip: FakeDisplays.ProcessorGraphics, @internal: true)
            .Monitor("LG 27GL850", 165, offers: [165], chip: FakeDisplays.ProcessorGraphics, main: true);

        Assert.Empty(Rows(CheckCatalogue.MonitorCable));
        // The checks that fit laptops still run.
        Assert.Equal(2, Rows(CheckCatalogue.RefreshRate).Count);
    }

    [Fact]
    public void A_monitor_whose_graphics_chip_Windows_did_not_name_is_cant_tell()
    {
        _displays.Monitor("LG 27GL850", 165, offers: [165])
            .Monitor("USB display", 60, offers: [60], onUnknownChip: true);

        var row = Assert.Single(Rows(CheckCatalogue.MonitorCable), c => c.State == CheckState.CantTell);

        Assert.Equal("Can't tell which graphics chip drives USB display", row.Title);
    }

    // ---- Variable refresh rate ----

    [Fact]
    public void A_monitor_that_can_do_variable_refresh_rate_with_Windows_switch_off_is_found_and_offers_the_tweak()
    {
        _system.Hardware |= HardwareTraits.VrrDisplay;

        var row = Assert.Single(Rows(CheckCatalogue.VariableRefreshRate));

        Assert.Equal((CheckState.Found, "Variable refresh rate is off"), (row.State, row.Title));
        Assert.Equal(
            new FixView(CheckFixKind.Tweak, row.Fix.HowTo, "Open in Gaming", GamingTweaks.VariableRefreshRateOn.Id, Sections.Gaming),
            row.Fix);
    }

    [Fact]
    public void Variable_refresh_rate_switched_on_is_OK()
    {
        _system.Hardware |= HardwareTraits.VrrDisplay;
        var engine = NewEngine();
        Assert.True(engine.Apply(GamingTweaks.VariableRefreshRateOn.Id).Succeeded);

        var row = Assert.Single(Checks(engine), c => c.CheckId == CheckCatalogue.VariableRefreshRate.Id);

        Assert.Equal((CheckState.Ok, "Variable refresh rate on"), (row.State, row.Title));
    }

    [Fact]
    public void A_monitor_that_cannot_do_variable_refresh_rate_is_not_a_finding() =>
        Assert.Empty(Rows(CheckCatalogue.VariableRefreshRate));

    // ---- A game on a hard drive ----

    [Fact]
    public void A_game_on_a_hard_drive_is_found_with_advice_to_move_it()
    {
        _disks.Drive(@"C:\", DriveMedia.Ssd, 40, windows: true).Drive(@"D:\", DriveMedia.HardDrive, 50);
        Game("The Witcher 3: Wild Hunt", @"D:\GOG Games\The Witcher 3 Wild Hunt");
        Game("Cyberpunk 2077", @"C:\GOG Games\Cyberpunk 2077");

        var row = Assert.Single(Rows(CheckCatalogue.GameOnHardDrive));

        Assert.Equal((CheckState.Found, "The Witcher 3: Wild Hunt is on a hard drive"), (row.State, row.Title));
        Assert.Equal("Storage", row.Area);
        Assert.Contains(@"D:\", row.Line);
        Assert.Equal(CheckFixKind.Advice, row.Fix.Kind);
    }

    [Fact]
    public void Several_games_on_hard_drives_are_one_finding_that_counts_them()
    {
        _disks.Drive(@"C:\", DriveMedia.Ssd, 40, windows: true).Drive(@"D:\", DriveMedia.HardDrive, 50);
        Game("The Witcher 3: Wild Hunt", @"D:\GOG Games\The Witcher 3 Wild Hunt");
        Game("Cyberpunk 2077", @"D:\GOG Games\Cyberpunk 2077");

        var row = Assert.Single(Rows(CheckCatalogue.GameOnHardDrive));

        Assert.Equal((CheckState.Found, "2 games are on a hard drive"), (row.State, row.Title));
        Assert.Contains("The Witcher 3: Wild Hunt", row.WhatItRead);
        Assert.Contains("Cyberpunk 2077", row.WhatItRead);
    }

    [Fact]
    public void Games_on_SSDs_are_OK()
    {
        _disks.Drive(@"C:\", DriveMedia.Ssd, 40, windows: true);
        Game("Cyberpunk 2077", @"C:\GOG Games\Cyberpunk 2077");

        var row = Assert.Single(Rows(CheckCatalogue.GameOnHardDrive));

        Assert.Equal((CheckState.Ok, "Every game is on an SSD"), (row.State, row.Title));
    }

    [Fact]
    public void A_game_on_a_drive_of_unknown_type_shows_nothing()
    {
        _disks.Drive(@"C:\", DriveMedia.Ssd, 40, windows: true).Drive(@"E:\", DriveMedia.Unknown, 50);
        Game("The Witcher 3: Wild Hunt", @"E:\GOG Games\The Witcher 3 Wild Hunt");

        Assert.Empty(Rows(CheckCatalogue.GameOnHardDrive));
    }

    // ---- Free space ----

    [Fact]
    public void The_Windows_drive_under_10_percent_free_is_found_and_offers_Clean_up()
    {
        _disks.Drive(@"C:\", DriveMedia.Ssd, 7.5, windows: true);

        var row = Assert.Single(Rows(CheckCatalogue.FreeSpace));

        Assert.Equal((CheckState.Found, "The Windows drive is 7% free"), (row.State, row.Title));
        Assert.Equal((CheckFixKind.Cleanup, "Clean up", Sections.Cleanup), (row.Fix.Kind, row.Fix.Button, row.Fix.Page));
    }

    [Fact]
    public void The_Windows_drive_with_room_to_spare_is_OK()
    {
        _disks.Drive(@"C:\", DriveMedia.Ssd, 18, windows: true);

        var row = Assert.Single(Rows(CheckCatalogue.FreeSpace));

        Assert.Equal((CheckState.Ok, "Windows drive 18% free"), (row.State, row.Title));
    }

    [Fact]
    public void A_drive_holding_games_is_checked_and_a_drive_of_other_files_is_left_alone()
    {
        _disks.Drive(@"C:\", DriveMedia.Ssd, 40, windows: true)
            .Drive(@"D:\", DriveMedia.HardDrive, 6)
            .Drive(@"E:\", DriveMedia.HardDrive, 2);
        Game("The Witcher 3: Wild Hunt", @"D:\GOG Games\The Witcher 3 Wild Hunt");

        var rows = Rows(CheckCatalogue.FreeSpace);

        Assert.Equal([("Windows drive 40% free", CheckState.Ok), (@"D:\ is 6% free", CheckState.Found)],
            rows.Select(r => (r.Title, r.State)));
    }

    // ---- Power plan cap ----

    /// <summary>Sets the active plan's maximum processor state, plugged in.</summary>
    private void MaxProcessorState(uint percent) =>
        _power.SetSetting(_power.Active, PowerSettings.ProcessorSubgroup, PowerSettings.MaxProcessorState, PowerSource.Ac, percent);

    [Fact]
    public void A_power_plan_capping_the_processor_below_100_percent_is_found_and_offers_the_power_plan_choice()
    {
        MaxProcessorState(80);

        var row = Assert.Single(Rows(CheckCatalogue.PowerPlanCap));

        Assert.Equal((CheckState.Found, "Your power plan caps the processor at 80%"), (row.State, row.Title));
        Assert.Equal("Power", row.Area);
        Assert.Equal((CheckFixKind.Tweak, GamingTweaks.HighPerformancePlan.Id, Sections.Gaming), (row.Fix.Kind, row.Fix.TweakId, row.Fix.Page));
    }

    [Fact]
    public void A_power_plan_letting_the_processor_reach_100_percent_is_OK()
    {
        MaxProcessorState(100);

        var row = Assert.Single(Rows(CheckCatalogue.PowerPlanCap));

        Assert.Equal((CheckState.Ok, "Power plan not capped"), (row.State, row.Title));
    }

    [Fact]
    public void A_power_plan_that_cannot_be_read_is_cant_tell()
    {
        _power.Active = Guid.NewGuid();

        var row = Assert.Single(Rows(CheckCatalogue.PowerPlanCap));

        Assert.Equal((CheckState.CantTell, "Power plan cap"), (row.State, row.Title));
    }

    // ---- Memory ----

    /// <summary>The memory sticks firmware lists, each with its size in GB and its slot's names.</summary>
    private void Sticks(params (int Gb, string Slot, string Bank)[] sticks) =>
        _hardware.Snapshot = _hardware.Snapshot with
        {
            Memory = [.. sticks.Select(s => new MemoryModule(MemoryType.Ddr5, 4800, 6000) { SizeMb = s.Gb * 1024, DeviceLocator = s.Slot, BankLocator = s.Bank })],
        };

    [Fact]
    public void One_memory_stick_on_a_desktop_is_found_with_advice_and_no_cost_number()
    {
        Sticks((16, "DIMM_A2", "BANK 0"));

        var row = Assert.Single(Rows(CheckCatalogue.Memory));

        Assert.Equal((CheckState.Found, "One memory stick", "Memory"), (row.State, row.Title, row.Area));
        Assert.Contains("single channel", row.Line);
        Assert.Contains("DIMM_A2", row.WhatItRead);
        Assert.Equal(CheckFixKind.Advice, row.Fix.Kind);
        Assert.Null(row.Cost.MeasuredRange);
    }

    [Fact]
    public void Memory_sticks_of_different_sizes_are_found()
    {
        Sticks((16, "DIMM_A2", "BANK 0"), (8, "DIMM_B2", "BANK 1"));

        var row = Assert.Single(Rows(CheckCatalogue.Memory), r => r.Key == "memory.sticks:sticks");

        Assert.Equal((CheckState.Found, "Memory sticks of different sizes"), (row.State, row.Title));
        Assert.Contains("16 GB and 8 GB", row.Line);
    }

    [Theory]
    [InlineData("DIMM_A2", "BANK 0", "DIMM_B2", "BANK 1")]
    [InlineData("DIMM 0", "P0 CHANNEL A", "DIMM 0", "P0 CHANNEL B")]
    [InlineData("ChannelA-DIMM1", "BANK 0", "ChannelB-DIMM1", "BANK 2")]
    // DDR5 on Intel: each stick on its own memory controller, both named channel A.
    [InlineData("Controller0-ChannelA-DIMM0", "BANK 0", "Controller1-ChannelA-DIMM0", "BANK 0")]
    public void Two_matching_sticks_whose_slot_names_show_two_channels_are_OK(string slot1, string bank1, string slot2, string bank2)
    {
        Sticks((16, slot1, bank1), (16, slot2, bank2));

        var rows = Rows(CheckCatalogue.Memory);

        Assert.Equal(
            [("Two sticks, same size", CheckState.Ok), ("Memory in two channels", CheckState.Ok)],
            rows.Select(r => (r.Title, r.State)));
    }

    [Theory]
    [InlineData("DIMM_A1", "BANK 0", "DIMM_A2", "BANK 1")]
    [InlineData("DIMM 0", "P0 CHANNEL A", "DIMM 1", "P0 CHANNEL A")]
    [InlineData("ChannelA-DIMM0", "BANK 0", "ChannelA-DIMM1", "BANK 1")]
    public void Two_sticks_whose_slot_names_show_the_same_channel_are_found(string slot1, string bank1, string slot2, string bank2)
    {
        Sticks((16, slot1, bank1), (16, slot2, bank2));

        var row = Assert.Single(Rows(CheckCatalogue.Memory), r => r.Key == "memory.sticks:channels");

        Assert.Equal((CheckState.Found, "Both memory sticks share one channel"), (row.State, row.Title));
        Assert.Contains("channel A", row.Line);
    }

    [Fact]
    public void Slot_names_without_a_channel_are_cant_tell()
    {
        Sticks((16, "DIMM 1", "BANK 0"), (16, "DIMM 2", "BANK 1"));

        var row = Assert.Single(Rows(CheckCatalogue.Memory), r => r.Key == "memory.sticks:channels");

        Assert.Equal((CheckState.CantTell, "Memory channels"), (row.State, row.Title));
        Assert.Contains("DIMM 1 (BANK 0)", row.WhatItRead);
    }

    [Fact]
    public void Sticks_whose_size_the_firmware_does_not_give_are_cant_tell_rather_than_mismatched()
    {
        Sticks((16, "DIMM_A2", "BANK 0"), (0, "DIMM_B2", "BANK 1"));

        var row = Assert.Single(Rows(CheckCatalogue.Memory), r => r.Key == "memory.sticks:sticks");

        Assert.Equal(CheckState.CantTell, row.State);
    }

    [Fact]
    public void Firmware_that_lists_no_memory_sticks_is_cant_tell()
    {
        Sticks();

        Assert.Equal(CheckState.CantTell, Assert.Single(Rows(CheckCatalogue.Memory)).State);
    }

    [Fact]
    public void Laptops_skip_the_memory_check()
    {
        _system.Hardware |= HardwareTraits.Laptop;
        Sticks((16, "ChannelA-DIMM0", "BANK 0"));

        Assert.Empty(Rows(CheckCatalogue.Memory));
    }

    [Fact]
    public void Memory_the_firmware_wont_give_is_cant_tell_with_the_reason()
    {
        _hardware.Fail = new InvalidOperationException("Windows didn't return the SMBIOS table.");

        var row = Assert.Single(Rows(CheckCatalogue.Memory));

        Assert.Equal(CheckState.CantTell, row.State);
        Assert.Contains("SMBIOS", row.Line);
    }

    // ---- Resizable BAR ----

    [Theory]
    [InlineData(GpuVendor.Amd, "AMD Radeon RX 7800 XT")]
    [InlineData(GpuVendor.Intel, "Intel(R) Arc(TM) B580 Graphics")]
    public void Resizable_BAR_off_is_found_and_opens_its_BIOS_guide_with_no_number_for_AMD_and_Intel(GpuVendor vendor, string name)
    {
        _cards.Card(name, vendor, ResizableBarState.Off);

        var row = Assert.Single(Rows(CheckCatalogue.ResizableBar));

        Assert.Equal((CheckState.Found, "Resizable BAR is off", "Graphics card"), (row.State, row.Title, row.Area));
        Assert.Contains(name, row.Line);
        Assert.Equal(
            (CheckFixKind.BiosGuide, "Open the BIOS guide", BiosGuideIds.ResizableBar, Sections.Overclocking),
            (row.Fix.Kind, row.Fix.Button, row.Fix.GuideId, row.Fix.Page));
        Assert.Contains("Above 4G Decoding", row.Fix.HowTo);
        Assert.Null(row.Cost.MeasuredRange);
        Assert.Contains("NVIDIA turns it on only", row.Cost.Affects);
    }

    [Fact]
    public void Resizable_BAR_on_is_OK()
    {
        _cards.Card("AMD Radeon RX 7800 XT", GpuVendor.Amd, ResizableBarState.On);

        var row = Assert.Single(Rows(CheckCatalogue.ResizableBar));

        Assert.Equal((CheckState.Ok, "Resizable BAR on"), (row.State, row.Title));
    }

    [Fact]
    public void A_card_or_PC_that_cannot_use_Resizable_BAR_is_not_a_finding()
    {
        _cards.Card("AMD Radeon RX 580", GpuVendor.Amd, ResizableBarState.NotSupported);

        Assert.Empty(Rows(CheckCatalogue.ResizableBar));
    }

    [Fact]
    public void On_NVIDIA_Resizable_BAR_is_cant_tell_with_the_window_it_read_and_the_measured_cost_for_some_games()
    {
        _nvml.Add("NVIDIA GeForce RTX 3080").Bar1 = new NvmlBar1(256L << 20, 10L << 30);

        var row = Assert.Single(Rows(CheckCatalogue.ResizableBar));

        Assert.Equal(CheckState.CantTell, row.State);
        Assert.Contains("256 MB window into its 10 GB", row.WhatItRead);
        Assert.Contains("only for games on its own list", row.Cost.Affects);
        Assert.Equal(("2–4%", "TechPowerUp: NVIDIA Resizable BAR performance test"), (row.Cost.MeasuredRange, row.Cost.Source?.Title));
    }

    [Theory]
    [InlineData(256L << 20, CheckState.Found)]
    [InlineData(16L << 30, CheckState.Ok)]
    public void NVIDIAs_BAR1_rule_once_turned_on_judges_the_window_against_the_cards_memory(long bar1, CheckState expected)
    {
        _judgeBar1 = true;
        _nvml.Add("NVIDIA GeForce RTX 3080").Bar1 = new NvmlBar1(bar1, 10L << 30);

        Assert.Equal(expected, Assert.Single(Rows(CheckCatalogue.ResizableBar)).State);
    }

    [Fact]
    public void Laptops_skip_the_graphics_card_checks()
    {
        _system.Hardware |= HardwareTraits.Laptop;
        _cards.Card("AMD Radeon RX 7800M", GpuVendor.Amd, ResizableBarState.Off, new PcieLink(4, 16), new PcieLink(4, 8));

        Assert.Empty(Rows(CheckCatalogue.ResizableBar));
        Assert.Empty(Rows(CheckCatalogue.PcieSlot));
    }

    [Fact]
    public void A_driver_that_fails_to_answer_makes_the_graphics_card_checks_cant_tell()
    {
        _cards.Fail = new InvalidOperationException("The AMD driver stopped answering.");

        var row = Assert.Single(Rows(CheckCatalogue.ResizableBar));

        Assert.Equal(CheckState.CantTell, row.State);
        Assert.Contains("stopped answering", row.Line);
    }

    // ---- PCIe slot ----

    [Fact]
    public void A_card_at_its_best_link_in_its_slot_is_OK()
    {
        _cards.Card("AMD Radeon RX 7800 XT", GpuVendor.Amd, best: new PcieLink(4, 16), withSlot: new PcieLink(4, 16));

        var row = Assert.Single(Rows(CheckCatalogue.PcieSlot));

        Assert.Equal((CheckState.Ok, "PCIe 4.0 x16, as fast as the card goes", "Graphics card"), (row.State, row.Title, row.Area));
    }

    [Theory]
    [InlineData(3, 16, "The slot holds the card back to PCIe 3.0 x16")]
    [InlineData(4, 4, "The slot holds the card back to PCIe 4.0 x4")]
    public void A_slot_with_an_older_generation_or_fewer_lanes_than_the_card_is_found_and_opens_its_BIOS_guide(
        int generation, int lanes, string title)
    {
        _cards.Card("AMD Radeon RX 7800 XT", GpuVendor.Amd, best: new PcieLink(4, 16), withSlot: new PcieLink(generation, lanes));

        var row = Assert.Single(Rows(CheckCatalogue.PcieSlot));

        Assert.Equal((CheckState.Found, title), (row.State, row.Title));
        Assert.Contains("PCIe 4.0 x16", row.Line);
        Assert.Equal((CheckFixKind.BiosGuide, BiosGuideIds.PcieSlot), (row.Fix.Kind, row.Fix.GuideId));
        // Only an RTX 5090 was measured on every link.
        Assert.Null(row.Cost.MeasuredRange);
    }

    [Theory]
    [InlineData(4, 4, "6–11%")]
    [InlineData(4, 16, "about 1%")]
    [InlineData(3, 4, "16–26%")]
    public void An_RTX_5090_held_back_shows_TechPowerUps_measured_range_for_that_link(int generation, int lanes, string range)
    {
        _cards.Card("NVIDIA GeForce RTX 5090", GpuVendor.Nvidia, best: new PcieLink(5), withSlot: new PcieLink(generation, lanes));

        var row = Assert.Single(Rows(CheckCatalogue.PcieSlot));

        Assert.Equal(CheckState.Found, row.State);
        Assert.Equal((range, "TechPowerUp: RTX 5090 PCI Express scaling"), (row.Cost.MeasuredRange, row.Cost.Source?.Title));
    }

    [Fact]
    public void On_NVIDIA_the_links_come_from_NVML_and_an_older_slot_generation_is_found()
    {
        _nvml.Add("NVIDIA GeForce RTX 3080").PcieLinks = new NvmlPcieLinks(GpuMaxGeneration: 4, MaxGeneration: 3, MaxWidth: 16);

        var row = Assert.Single(Rows(CheckCatalogue.PcieSlot));

        Assert.Equal((CheckState.Found, "The slot holds the card back to PCIe 3.0 x16"), (row.State, row.Title));
    }

    [Theory]
    [InlineData(16, CheckState.Ok)]
    // NVML doesn't say how many lanes the card itself has, and some cards have only 8.
    [InlineData(8, CheckState.CantTell)]
    public void On_NVIDIA_fewer_than_16_lanes_is_cant_tell_because_the_cards_own_lanes_are_unknown(int lanes, CheckState expected)
    {
        _nvml.Add("NVIDIA GeForce RTX 3080").PcieLinks = new NvmlPcieLinks(GpuMaxGeneration: 4, MaxGeneration: 4, MaxWidth: lanes);

        Assert.Equal(expected, Assert.Single(Rows(CheckCatalogue.PcieSlot)).State);
    }

    [Fact]
    public void A_link_the_driver_does_not_report_is_cant_tell()
    {
        _nvml.Add("NVIDIA GeForce RTX 3080");

        var row = Assert.Single(Rows(CheckCatalogue.PcieSlot));

        Assert.Equal(CheckState.CantTell, row.State);
        Assert.Contains("didn't report", row.Line);
    }

    // ---- This is on purpose ----

    private static CheckView RefreshRow(PcChecksReport report) =>
        Assert.Single(report.Checks, c => c.CheckId == CheckCatalogue.RefreshRate.Id);

    [Fact]
    public void A_dismissed_finding_stays_dismissed_on_the_next_check()
    {
        _displays.Monitor("LG 27GL850", 60, offers: [60, 165]);
        var engine = NewEngine();
        var found = RefreshRow(engine.ListChecks(_displays.Readings()));

        var dismissed = engine.DismissCheck(found.Key);

        Assert.True(dismissed.Succeeded, dismissed.Message);
        Assert.Equal(CheckState.Dismissed, RefreshRow(dismissed.Checks).State);
        Assert.Equal(CheckState.Dismissed, RefreshRow(engine.ListChecks(_displays.Readings())).State);
    }

    [Fact]
    public void A_dismissal_belongs_to_the_PC_so_another_account_sees_the_finding_dismissed()
    {
        _displays.Monitor("LG 27GL850", 60, offers: [60, 165]);
        var mine = NewEngine("S-1-5-21-first");
        mine.DismissCheck(RefreshRow(mine.ListChecks(_displays.Readings())).Key);

        var theirs = NewEngine("S-1-5-21-second").ListChecks(_displays.Readings());

        Assert.Equal(CheckState.Dismissed, RefreshRow(theirs).State);
    }

    [Fact]
    public void A_dismissed_finding_shows_again_once_its_reading_changes()
    {
        _displays.Monitor("LG 27GL850", 60, offers: [60, 120, 165]);
        var engine = NewEngine();
        engine.DismissCheck(RefreshRow(engine.ListChecks(_displays.Readings())).Key);
        _displays.Displays.Clear();
        _displays.Monitor("LG 27GL850", 120, offers: [60, 120, 165]);

        var row = RefreshRow(engine.ListChecks(_displays.Readings()));

        Assert.Equal((CheckState.Found, "LG 27GL850 runs at 120 Hz"), (row.State, row.Title));
    }

    [Fact]
    public void Show_again_brings_a_dismissed_finding_back()
    {
        _displays.Monitor("LG 27GL850", 60, offers: [60, 165]);
        var engine = NewEngine();
        var key = RefreshRow(engine.ListChecks(_displays.Readings())).Key;
        engine.DismissCheck(key);

        var shown = engine.ShowCheckAgain(key);

        Assert.True(shown.Succeeded, shown.Message);
        Assert.Equal(CheckState.Found, RefreshRow(shown.Checks).State);
        Assert.Equal(CheckState.Found, RefreshRow(NewEngine().ListChecks(_displays.Readings())).State);
    }

    [Fact]
    public void Only_a_finding_can_be_dismissed()
    {
        _displays.Monitor("LG 27GL850", 165, offers: [60, 165]);
        var engine = NewEngine();
        var ok = RefreshRow(engine.ListChecks(_displays.Readings()));

        var refused = engine.DismissCheck(ok.Key);
        var unknown = engine.DismissCheck("display.refresh-rate:nothing-like-it");

        Assert.False(refused.Succeeded);
        Assert.False(unknown.Succeeded);
        Assert.Empty(_dismissals.Load());
    }

    [Fact]
    public void A_dismissal_is_kept_on_disk_so_it_survives_the_service_restarting()
    {
        var folder = Directory.CreateTempSubdirectory("elynt-dismissals-");
        try
        {
            var file = Path.Combine(folder.FullName, "checks.json");
            _displays.Monitor("LG 27GL850", 60, offers: [60, 165]);
            Engine EngineOnDisk() => new(Catalogue.Default, new SystemAdapters(new FakeRegistry(), _system),
                new ChangeJournal(new InMemoryJournalStore()), "S-1-5-21-test", checkDismissals: new JsonFileDismissalStore(file));
            var before = EngineOnDisk();
            before.DismissCheck(RefreshRow(before.ListChecks(_displays.Readings())).Key);

            var after = EngineOnDisk().ListChecks(_displays.Readings());

            Assert.Equal(CheckState.Dismissed, RefreshRow(after).State);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }
}
