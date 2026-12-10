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

    [Fact]
    public void Memory_that_couldnt_be_read_cant_tell()
    {
        Start(Minutes(10));
        Playing(Minutes(10));
        Close();

        Assert.Equal(CheckState.CantTell, Assert.Single(Rows(PlayChecks.RunningOutOfMemory)).State);
    }
}
