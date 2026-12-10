using System.Globalization;
using Elynt.Core.Connection;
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

    /// <summary>
    /// Memory this full counts as short: over 90% of the memory fitted in use, or of what Windows can promise programs
    /// (the commit limit) promised. Past it Windows starts moving parts of programs to the disk.
    /// </summary>
    private const double ShortOfMemoryPercent = 90;

    public static CheckDefinition RunningOutOfMemory { get; } = DuringPlay(new(
        Id: "memory.running-out",
        Name: "Running out of memory",
        Area: CheckCatalogue.Areas.Memory,
        Reads: "Every 5 seconds while a game runs: how much memory is in use, how much programs have been promised against " +
               "the most Windows can promise, and how often Windows reads memory back from the disk.",
        RunsIn: CheckRunsIn.DuringAGame,
        Cost: new(
            "Stutter: when memory runs out, Windows moves parts of programs to the disk and reads them back when they're " +
            "needed, and a game waiting on the disk misses frames."),
        Evidence:
            "Windows' own memory counters: the memory load, the commit charge against the commit limit, and page reads, the " +
            "times Windows read memory back from the disk. Memory over 90% in use, or programs promised over 90% of what " +
            "Windows can give, for at least a tenth of the game and a minute in all, is a finding. Page reads alone aren't: " +
            "games also read their own files that way.",
        Sources:
        [
            new("Microsoft: MEMORYSTATUSEX", "https://learn.microsoft.com/en-us/windows/win32/api/sysinfoapi/ns-sysinfoapi-memorystatusex"),
            new("Microsoft: Memory performance counters (Page Reads/sec)",
                "https://learn.microsoft.com/en-us/troubleshoot/windows-server/performance/troubleshoot-page-file-and-memory-issues"),
        ],
        Fix: new(CheckFixKind.Advice,
            "Close the programs you don't need while you play: a game's profile can close them for you each time it starts. " +
            "Browsers with many tabs take a lot. If it keeps happening, the PC needs more memory."),
        Judge: _ => []), JudgeRunningOutOfMemory);

    private static IEnumerable<CheckOutcome> JudgeRunningOutOfMemory(PlayReadings play)
    {
        var memory = play.Samples.Select(sample => sample.Memory).OfType<MemoryReading>().ToList();
        if (memory.Count == 0)
        {
            yield return new("", CheckState.CantTell, "Can't tell whether memory ran short in your last game",
                $"Windows' memory counters couldn't be read while {play.Game} ran.",
                $"Windows' memory counters couldn't be read while {play.Game} ran.", "");
            yield break;
        }

        var full = memory.Count(Full);
        var promised = memory.Count(Promised);
        var shortOf = memory.Where(Short).ToList();
        var ranShort = Meaningful(shortOf.Count, memory.Count, play.Every);
        var fullest = memory.MaxBy(m => m.CommittedBytes)!;
        var reads = ranShort ? PageReads(shortOf, [.. memory.Where(m => !Short(m))]) : "";
        var read = $"Read every {Seconds(play.Every)} seconds while {play.Game} ran for {Length(play.EndedAt - play.StartedAt)}: " +
                   $"memory in use peaked at {memory.Max(m => m.LoadPercent)}% (usually {(int)Percentile(memory.Select(m => (double)m.LoadPercent), 0.5)}%), " +
                   $"and programs were promised up to {ConnectionUse.Size(fullest.CommittedBytes)} of the {ConnectionUse.Size(fullest.CommitLimitBytes)} " +
                   $"Windows can give.{reads}";
        if (!ranShort)
        {
            yield return new("", CheckState.Ok, "Memory to spare in your last game",
                $"{play.Game} never ran short of memory for long.", read, "ok");
            yield break;
        }

        var meaningfulFull = Meaningful(full, memory.Count, play.Every);
        var meaningfulPromised = Meaningful(promised, memory.Count, play.Every);
        var what = (meaningfulFull, meaningfulPromised) switch
        {
            (true, true) => "over 90% of the memory was in use and programs had been promised over 90% of what Windows can give",
            (false, true) => "programs had been promised over 90% of the memory Windows can give",
            _ => "over 90% of the memory was in use",
        };
        yield return new("", CheckState.Found, $"Memory ran short in {play.Game}",
            $"For {Percent(shortOf.Count, memory.Count)} of the game {what}, so Windows moved parts of programs to the disk and read " +
            "them back when they were needed, which shows as stutter.", read,
            (meaningfulFull, meaningfulPromised) switch { (true, true) => "full+promised", (false, true) => "promised", _ => "full" });

        static bool Short(MemoryReading m) => Full(m) || Promised(m);
        static bool Full(MemoryReading m) => m.LoadPercent >= ShortOfMemoryPercent;
        static bool Promised(MemoryReading m) => m.CommitLimitBytes > 0 && 100.0 * m.CommittedBytes / m.CommitLimitBytes >= ShortOfMemoryPercent;
    }

    /// <summary>" Windows read memory back from the disk about 180 times a second while it was short, 2 otherwise."</summary>
    private static string PageReads(IReadOnlyList<MemoryReading> whileShort, IReadOnlyList<MemoryReading> otherwise)
    {
        var during = whileShort.Select(m => m.PageReadsPerSecond).OfType<double>().ToList();
        if (during.Count == 0)
            return "";
        var others = otherwise.Select(m => m.PageReadsPerSecond).OfType<double>().ToList();
        return $" Windows read memory back from the disk about {Whole(Percentile(during, 0.5))} times a second while it was short" +
               (others.Count == 0 ? "." : $", {Whole(Percentile(others, 0.5))} otherwise.");
    }

    private static string Whole(double value) => Math.Round(value).ToString(CultureInfo.InvariantCulture);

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
