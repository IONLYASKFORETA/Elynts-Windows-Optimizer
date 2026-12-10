using Elynt.Core.Tweaks;

namespace Elynt.Core.Checks;

/// <summary>
/// The checks of what a game had to work with while it ran: which graphics chip it ran on, the graphics card's PCIe
/// link under load, power from the battery or a power-saving mode, other programs' steady processor use, and memory
/// running out. Each judges the samples the service took beside the game's play session, once the game has closed.
/// </summary>
public static partial class PlayChecks
{
    public static CheckDefinition PowerSaving { get; } = DuringPlay(new(
        Id: "power.battery-or-saving",
        Name: "Battery or power saving",
        Area: CheckCatalogue.Areas.Power,
        Reads: "Every 5 seconds while a game runs: whether the PC runs on battery, whether battery saver is on, and Windows' " +
               "power mode and power plan.",
        RunsIn: CheckRunsIn.DuringAGame,
        Cost: new(
            "On battery, and in a power-saving mode, Windows and the graphics card keep the processor and the card below " +
            "their full speed to make the battery last, which costs frames. NVIDIA's driver lists a switch to battery as one " +
            "of its reasons to slow a card down."),
        Evidence:
            "Windows' own values: the power source and battery saver as Windows reports them to every program, and the power " +
            "mode and plan it runs. Only power saving for at least a tenth of the game, and a minute in all, counts: a moment " +
            "unplugged doesn't. It is said once for the game, however often it changed.",
        Sources:
        [
            new("Microsoft: SYSTEM_POWER_STATUS", "https://learn.microsoft.com/en-us/windows/win32/api/winbase/ns-winbase-system_power_status"),
            new("Microsoft: Customize the Windows performance power slider",
                "https://learn.microsoft.com/en-us/windows-hardware/customize/desktop/customize-power-slider"),
            new("NVIDIA: NVAPI (NvAPI_GPU_GetPerfDecreaseInfo)", "https://github.com/NVIDIA/nvapi/blob/main/nvapi.h"),
        ],
        Fix: new(CheckFixKind.Tweak,
            "Set Windows' power mode to Best performance, which Gaming offers, so Windows favours speed over saving power.",
            "Open Power mode", GamingTweaks.BestPerformancePowerMode.Id),
        Judge: _ => []), JudgePowerSaving);

    private static IEnumerable<CheckOutcome> JudgePowerSaving(PlayReadings play)
    {
        var power = play.Samples.Select(sample => sample.Power).OfType<PowerReading>().ToList();
        if (power.Count == 0)
        {
            yield return new("", CheckState.CantTell, "Can't tell whether your last game ran on battery",
                $"Windows didn't say where the power came from while {play.Game} ran.",
                $"Windows' power status couldn't be read while {play.Game} ran.", "");
            yield break;
        }

        var battery = power.Count(p => p.OnBattery);
        var saver = power.Count(p => p.BatterySaver);
        var mode = power.Count(p => p.SavingMode);
        var read = $"Read every {Seconds(play.Every)} seconds while {play.Game} ran for {Length(play.EndedAt - play.StartedAt)}: " +
                   $"on battery in {battery} of {power.Count} samples, battery saver on in {saver}, and a power-saving mode or " +
                   $"plan in {mode}.";
        var onBattery = Meaningful(battery, power.Count, play.Every);
        var withSaver = Meaningful(saver, power.Count, play.Every);
        var inMode = Meaningful(mode, power.Count, play.Every);
        if (!onBattery && !withSaver && !inMode)
        {
            yield return new("", CheckState.Ok, "Full power in your last game",
                $"{play.Game} ran plugged in, with no power-saving mode on.", read, "ok");
            yield break;
        }

        var also = string.Concat(
            onBattery && withSaver ? ", with battery saver on" : "",
            (onBattery || withSaver) && inMode ? ", in a power-saving mode" : "");
        var (title, line) = onBattery
            ? ($"You played {play.Game} on battery",
               $"The PC ran on battery for {Percent(battery, power.Count)} of the game{also}. Windows and the graphics card hold " +
               "back to save power on battery.")
            : withSaver
                ? ($"Battery saver was on while you played {play.Game}",
                   $"Battery saver was on for {Percent(saver, power.Count)} of the game{also}. It holds the processor back to make " +
                   "the battery last.")
                : ($"{play.Game} ran in a power-saving mode",
                   $"Windows' power mode or plan saved power for {Percent(mode, power.Count)} of the game, which holds the " +
                   "processor back.");
        yield return new("", CheckState.Found, title, line, read,
            string.Join("+", new[] { (onBattery, "battery"), (withSaver, "saver"), (inMode, "mode") }.Where(c => c.Item1).Select(c => c.Item2)))
        {
            Fixes = [.. PowerFixes(onBattery, withSaver)],
        };
    }

    /// <summary>Plugging in and turning battery saver off come first where they apply; Best performance always fits.</summary>
    private static IEnumerable<CheckFix> PowerFixes(bool onBattery, bool withSaver)
    {
        if (onBattery || withSaver)
            yield return new(CheckFixKind.Advice,
                (onBattery ? "Plug the PC in before you play. " : "") +
                (withSaver ? "Turn battery saver off in Settings > System > Power & battery, or in the quick settings. " : "") +
                "Windows then lets the processor and graphics card run at full speed.");
        yield return PowerSaving.Fix;
    }
}
