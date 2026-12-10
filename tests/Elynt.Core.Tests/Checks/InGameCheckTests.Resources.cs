using Elynt.Core.Checks;
using Elynt.Core.Power;
using Elynt.Core.Tweaks;

namespace Elynt.Core.Tests.Checks;

/// <summary>
/// The checks of what a game had to work with: which graphics chip it ran on, the card's PCIe link under load, power
/// from the battery or a power-saving mode, other programs' steady processor use, and memory running out.
/// </summary>
public sealed partial class InGameCheckTests
{
    private readonly FakeGameGpuUse _gpuUse = new();
    private readonly FakePowerState _power = new();
    private readonly FakeMemoryUse _memory = new();
    private readonly FakeProgramCpu _programs = new();

    /// <summary>Every row a check lists on PC checks now.</summary>
    private List<CheckView> Rows(CheckDefinition check) =>
        [.. Engine.ListChecks(new DesktopReadings(null)).Checks.Where(row => row.CheckId == check.Id)];

    private const string Uhd = "Intel(R) UHD Graphics 770";

    /// <summary>A desktop with the processor's integrated graphics beside the RTX 3080, as Windows lists them.</summary>
    private void TwoGpus()
    {
        _windows.Hardware |= HardwareTraits.MultipleGpus;
        _gpuUse.Chip(Uhd, integrated: true).Chip(Rtx, integrated: false);
    }

    /// <summary>From now on the game keeps each graphics chip this busy.</summary>
    private void GameOn(double integrated, double card)
    {
        _gpuUse.Use(Game, Uhd, integrated);
        _gpuUse.Use(Game, Rtx, card);
    }

    [Fact]
    public void A_game_drawing_on_the_integrated_graphics_beside_a_card_is_found_with_the_per_game_GPU_choice()
    {
        TwoGpus();
        Start(Minutes(10));
        Playing(Minutes(10), () => GameOn(integrated: 98, card: 0));
        Close();

        var row = Assert.Single(Rows(PlayChecks.IntegratedGpu));

        Assert.Equal((CheckState.Found, $"{Name} ran on the integrated graphics"), (row.State, row.Title));
        Assert.Equal(
            $"It drew its frames on {Uhd} for 100% of the game, not on {Rtx}. Integrated graphics are many times slower than a " +
            "graphics card.", row.Line);
        Assert.Equal((CheckFixKind.Tweak, GamingTweaks.GpuPreferenceHighPerformance.Id), (row.Fix.Kind, row.Fix.TweakId));
    }

    [Fact]
    public void A_game_on_the_card_after_a_moment_on_the_integrated_graphics_ran_on_the_card()
    {
        TwoGpus();
        Start(Minutes(10));
        // Its launcher's splash screen, then loading with next to no drawing, then play.
        Playing(Minutes(0.5), () => GameOn(integrated: 40, card: 0));
        Playing(Minutes(1), () => GameOn(integrated: 1, card: 2));
        Playing(Minutes(8.5), () => GameOn(integrated: 3, card: 92));
        Close();

        var row = Assert.Single(Rows(PlayChecks.IntegratedGpu));

        Assert.Equal((CheckState.Ok, $"{Name} ran on the graphics card"), (row.State, row.Title));
    }

    [Fact]
    public void A_game_on_the_integrated_graphics_with_no_working_card_listed_cant_tell()
    {
        _windows.Hardware |= HardwareTraits.MultipleGpus;
        _gpuUse.Chip(Uhd, integrated: true);
        Start(Minutes(10));
        Playing(Minutes(10), () => _gpuUse.Use(Game, Uhd, 95));
        Close();

        var row = Assert.Single(Rows(PlayChecks.IntegratedGpu));

        Assert.Equal(CheckState.CantTell, row.State);
        Assert.StartsWith("Windows listed no working graphics card while it ran", row.Line);
    }

    [Fact]
    public void A_PC_with_one_graphics_chip_skips_the_integrated_graphics_check()
    {
        _windows.Hardware &= ~HardwareTraits.MultipleGpus;
        _gpuUse.Chip(Rtx, integrated: false);
        Start(Minutes(10));
        Playing(Minutes(10), () => _gpuUse.Use(Game, Rtx, 95));
        Close();

        Assert.Empty(Rows(PlayChecks.IntegratedGpu));
    }

    /// <summary>The RTX 3080 and its slot reach PCIe 4.0 x16 together, as NVML reports it.</summary>
    private void Gen4x16() => _card.PcieLinks = new(GpuMaxGeneration: 4, MaxGeneration: 4, MaxWidth: 16);

    [Fact]
    public void A_link_that_stays_below_its_best_while_the_card_works_is_found()
    {
        Gen4x16();
        Start(Minutes(10));
        Playing(Minutes(10), () => _card.CurrentPcieLink = (4, 8));
        Close();

        var row = Assert.Single(Rows(PlayChecks.PcieUnderLoad));

        Assert.Equal((CheckState.Found, $"{Rtx} ran on a slower PCIe link"), (row.State, row.Title));
        Assert.Equal("While it worked it ran at PCIe 4.0 x8 for 100% of the time, below the PCIe 4.0 x16 it and its slot reach.", row.Line);
        Assert.Equal(CheckFixKind.BiosGuide, row.Fix.Kind);
    }

    [Fact]
    public void A_link_that_slows_down_only_while_the_card_idles_is_normal()
    {
        Gen4x16();
        Start(Minutes(10));
        Playing(Minutes(3), () =>
        {
            // In a menu: barely working, its link slowed down to save power.
            _card.Readings = new(TemperatureC: 45, GraphicsClockMHz: 600, UtilizationPercent: 8);
            _card.CurrentPcieLink = (1, 16);
        });
        Playing(Minutes(7), () =>
        {
            Busy(70, 1900);
            _card.CurrentPcieLink = (4, 16);
        });
        Close();

        var row = Assert.Single(Rows(PlayChecks.PcieUnderLoad));

        Assert.Equal((CheckState.Ok, $"{Rtx} kept its full PCIe link while it worked"), (row.State, row.Title));
    }

    [Fact]
    public void A_card_whose_driver_doesnt_report_its_live_link_cant_tell()
    {
        Gen4x16();
        Start(Minutes(10));
        Playing(Minutes(10));
        Close();

        Assert.Equal(CheckState.CantTell, Assert.Single(Rows(PlayChecks.PcieUnderLoad)).State);
    }

    private void OnBattery(bool batterySaver = false, Guid? mode = null) =>
        _power.Now = new PowerReading(OnBattery: true, batterySaver, mode ?? PowerModes.Balanced);

    [Fact]
    public void Playing_on_battery_for_a_good_part_of_the_game_is_said_once_after_it_closes()
    {
        Start(Minutes(10));
        Playing(Minutes(4));
        Playing(Minutes(6), () => OnBattery());
        var midGame = Rows(PlayChecks.PowerSaving);
        Close();

        var row = Assert.Single(Rows(PlayChecks.PowerSaving));

        Assert.Equal(CheckState.CantTell, Assert.Single(midGame).State);
        Assert.Equal((CheckState.Found, $"You played {Name} on battery"), (row.State, row.Title));
        Assert.Equal("The PC ran on battery for 60% of the game. Windows and the graphics card hold back to save power on battery.", row.Line);
    }

    [Fact]
    public void A_moment_unplugged_is_not_a_finding()
    {
        Start(Minutes(10));
        Playing(Minutes(9.5));
        Playing(Minutes(0.5), () => OnBattery());
        Close();

        var row = Assert.Single(Rows(PlayChecks.PowerSaving));

        Assert.Equal((CheckState.Ok, "Full power in your last game"), (row.State, row.Title));
    }

    [Fact]
    public void Battery_saver_and_a_power_saving_mode_on_battery_are_said_in_one_finding_with_plugging_in_first()
    {
        Start(Minutes(10));
        Playing(Minutes(10), () => OnBattery(batterySaver: true, mode: PowerModes.BestPowerEfficiency));
        Close();

        var row = Assert.Single(Rows(PlayChecks.PowerSaving));

        Assert.Equal($"You played {Name} on battery", row.Title);
        Assert.StartsWith("The PC ran on battery for 100% of the game, with battery saver on, in a power-saving mode.", row.Line);
        Assert.Equal((CheckFixKind.Advice, true), (row.Fix.Kind, row.Fix.HowTo.StartsWith("Plug the PC in before you play. Turn battery saver off")));
        Assert.Equal(GamingTweaks.BestPerformancePowerMode.Id, Assert.Single(row.MoreFixes).TweakId);
    }

    [Fact]
    public void A_power_saving_mode_while_plugged_in_offers_Best_performance()
    {
        Start(Minutes(10));
        Playing(Minutes(10), () => _power.Now = new PowerReading(OnBattery: false, BatterySaver: false, Plan: PowerPlans.PowerSaver));
        Close();

        var row = Assert.Single(Rows(PlayChecks.PowerSaving));

        Assert.Equal((CheckState.Found, $"{Name} ran in a power-saving mode"), (row.State, row.Title));
        Assert.Equal((CheckFixKind.Tweak, GamingTweaks.BestPerformancePowerMode.Id), (row.Fix.Kind, row.Fix.TweakId));
    }

    private const long Gb = 1L << 30;

    /// <summary>Memory as Windows' counters give it: in use, promised to programs of the most it can promise, and page reads.</summary>
    private void Memory(int load, double committedGb, double pageReads = 2) =>
        _memory.Now = new MemoryReading(load, (long)(committedGb * Gb), 40 * Gb, pageReads);

    [Fact]
    public void Memory_nearly_full_for_a_good_part_of_the_game_is_running_out_of_memory()
    {
        Start(Minutes(10));
        Playing(Minutes(6), () => Memory(load: 62, committedGb: 20));
        Playing(Minutes(4), () => Memory(load: 94, committedGb: 30, pageReads: 180));
        Close();

        var row = Assert.Single(Rows(PlayChecks.RunningOutOfMemory));

        Assert.Equal((CheckState.Found, $"Memory ran short in {Name}"), (row.State, row.Title));
        Assert.Equal(
            "For 40% of the game over 90% of the memory was in use, so Windows moved parts of programs to the disk and read " +
            "them back when they were needed, which shows as stutter.", row.Line);
        Assert.Contains("Windows read memory back from the disk about 180 times a second while it was short, 2 otherwise.", row.WhatItRead);
    }

    [Fact]
    public void Programs_promised_nearly_all_the_memory_Windows_can_give_is_running_out_of_memory()
    {
        Start(Minutes(10));
        Playing(Minutes(10), () => Memory(load: 80, committedGb: 37));
        Close();

        var row = Assert.Single(Rows(PlayChecks.RunningOutOfMemory));

        Assert.Equal(CheckState.Found, row.State);
        Assert.StartsWith("For 100% of the game programs had been promised over 90% of the memory Windows can give", row.Line);
    }

    [Fact]
    public void Memory_full_for_a_moment_is_not_running_out()
    {
        Start(Minutes(10));
        Playing(Minutes(9.5), () => Memory(load: 70, committedGb: 22));
        Playing(Minutes(0.5), () => Memory(load: 96, committedGb: 30));
        Close();

        var row = Assert.Single(Rows(PlayChecks.RunningOutOfMemory));

        Assert.Equal((CheckState.Ok, "Memory to spare in your last game"), (row.State, row.Title));
    }

    private const string Chrome = @"C:\Program Files\Google\Chrome\Application\chrome.exe";
    private const string Indexer = @"C:\Windows\System32\SearchIndexer.exe";

    /// <summary>From now on these programs use these shares of the processor, beside the game itself at 35%.</summary>
    private void Programs(params ProgramCpu[] programs)
    {
        _programs.Programs.Clear();
        _programs.Programs.Add(new ProgramCpu(Game, 1, "cs2.exe", Cs2, 35));
        _programs.Programs.AddRange(programs);
    }

    private static ProgramCpu Program(string exe, double percent, int pid = 500, int parent = 1) =>
        new(pid, parent, exe[(exe.LastIndexOf('\\') + 1)..], exe, percent);

    [Fact]
    public void A_program_holding_a_steady_share_of_the_processor_is_found_with_closing_it_in_the_games_profile()
    {
        Start(Minutes(10));
        Playing(Minutes(10), () => Programs(Program(Chrome, 4, pid: 501), Program(Chrome, 3, pid: 502), Program(Chrome, 1, pid: 503)));
        Close();

        var row = Assert.Single(Rows(PlayChecks.BackgroundCpu));

        Assert.Equal((CheckState.Found, $"chrome.exe kept the processor busy in {Name}"), (row.State, row.Title));
        Assert.Equal("It used about 8% of the processor for 100% of the game, which a game that leans on the processor loses.", row.Line);
        Assert.Equal((CheckFixKind.CloseInProfile, Chrome, Cs2), (row.Fix.Kind, row.Fix.App, row.Fix.Game));
    }

    [Fact]
    public void A_part_of_Windows_holding_a_steady_share_is_found_with_advice_rather_than_closing_it()
    {
        Start(Minutes(10));
        Playing(Minutes(10), () => Programs(Program(Indexer, 12)));
        Close();

        var row = Assert.Single(Rows(PlayChecks.BackgroundCpu));

        Assert.Equal((CheckState.Found, CheckFixKind.Advice), (row.State, row.Fix.Kind));
        Assert.StartsWith("SearchIndexer.exe is part of Windows, so the app never closes it.", row.Fix.HowTo);
    }

    [Fact]
    public void The_game_and_what_it_started_shader_compiling_anti_cheat_and_launchers_dont_count()
    {
        Start(Minutes(10));
        Playing(Minutes(10), () => Programs(
            Program(@"C:\Games\Engine\Binaries\Win64\ShaderCompileWorker.exe", 30, pid: 601, parent: Game),
            Program(@"C:\Program Files (x86)\Steam\steamapps\common\Steamworks Shared\fossilize_replay.exe", 20, pid: 602),
            Program(@"C:\Program Files (x86)\EasyAntiCheat\EasyAntiCheat.exe", 9, pid: 603),
            Program(@"C:\Program Files (x86)\Steam\steam.exe", 7, pid: 604),
            Program(@"C:\Program Files (x86)\Steam\bin\cef\cef.win7x64\steamwebhelper.exe", 6, pid: 605),
            Program(@"C:\Windows\System32\dwm.exe", 8, pid: 606)));
        Close();

        var row = Assert.Single(Rows(PlayChecks.BackgroundCpu));

        Assert.Equal((CheckState.Ok, "No steady background use in your last game"), (row.State, row.Title));
    }

    [Fact]
    public void A_session_with_steady_background_use_or_power_saving_is_marked()
    {
        Start(Minutes(5));
        Playing(Minutes(5), () => Programs(Program(Chrome, 9)));
        Close();
        Start(Minutes(5));
        Playing(Minutes(5), () =>
        {
            Programs();
            OnBattery();
        });
        Close();
        Start(Minutes(5));
        Playing(Minutes(5), () => _power.Now = new PowerReading(OnBattery: false, BatterySaver: false));
        Close();

        var sessions = Engine.GetGameReport(Cs2).Sessions;

        Assert.Equal([[], [$"You played {Name} on battery"], [$"chrome.exe kept the processor busy in {Name}"]], sessions.Select(s => s.Marks));
    }

    [Fact]
    public void A_burst_of_background_work_is_not_steady_use()
    {
        Start(Minutes(10));
        Playing(Minutes(7), () => Programs());
        Playing(Minutes(3), () => Programs(Program(Indexer, 40)));
        Close();

        Assert.Equal(CheckState.Ok, Assert.Single(Rows(PlayChecks.BackgroundCpu)).State);
    }

    [Fact]
    public void Memory_that_couldnt_be_read_cant_tell()
    {
        Start(Minutes(10));
        Playing(Minutes(10));
        Close();

        Assert.Equal(CheckState.CantTell, Assert.Single(Rows(PlayChecks.RunningOutOfMemory)).State);
    }
}
