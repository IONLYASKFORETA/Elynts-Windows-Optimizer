using System.Globalization;
using Elynt.Core.Bios;
using Elynt.Core.Connection;
using Elynt.Core.Games;
using Elynt.Core.Tweaks;

namespace Elynt.Core.Checks;

/// <summary>
/// The checks of what a game had to work with while it ran: which graphics chip it ran on, the graphics card's PCIe
/// link under load, power from the battery or a power-saving mode, other programs' steady processor use, and memory
/// running out. Each judges the samples the service took beside the game's play session, once the game has closed.
/// </summary>
public static partial class PlayChecks
{
    // Declared first: static members start in the order they are written, and the checks below cite it.
    private static readonly Source NvmlDeviceQueries =
        new("NVIDIA: NVML device queries (PCIe link)", "https://docs.nvidia.com/deploy/nvml-api/group__nvmlDeviceQueries.html");

    /// <summary>A sample counts toward which chip the game ran on once it kept some chip at least this busy: not loading.</summary>
    private const double DrawingPercent = 5;

    /// <summary>The game ran on the integrated graphics when that was its busiest chip in more than half of those samples.</summary>
    private const double MostOfTheGame = 0.5;

    public static CheckDefinition IntegratedGpu { get; } = DuringPlay(new(
        Id: "gpu.integrated",
        Name: "Game on the integrated graphics",
        Area: CheckCatalogue.Areas.GraphicsCard,
        Reads: "Every 5 seconds while a game runs: how busy the game keeps each graphics chip, from Windows' GPU counters, the " +
               "ones Task Manager's GPU column shows.",
        RunsIn: CheckRunsIn.DuringAGame,
        Cost: new(
            "Most of the frames: the processor's integrated graphics are many times slower than a graphics card, so a game " +
            "left on them runs far slower than it could."),
        Evidence:
            "Windows counts how busy each program keeps each graphics chip, by chip, and DirectX says which chip is the " +
            "processor's integrated graphics. The chip the game kept busiest is the one it ran on; moments it barely drew, " +
            "such as loading, don't count. Running on the integrated graphics for more than half the game, and a minute in " +
            "all, while Windows lists a working graphics card, is a finding. A laptop's built-in screen shows the card's " +
            "frames through the integrated graphics by design, which doesn't count, because the game still draws on the card.",
        Sources:
        [
            new("Microsoft DirectX blog: GPUs in the Task Manager", "https://devblogs.microsoft.com/directx/gpus-in-the-task-manager/"),
            new("Microsoft: DXCoreAdapterProperty (IsIntegrated)",
                "https://learn.microsoft.com/en-us/windows/win32/api/dxcore_interface/ne-dxcore_interface-dxcoreadapterproperty"),
            new("Microsoft: DXGI_GPU_PREFERENCE", "https://learn.microsoft.com/en-us/windows/win32/api/dxgi1_6/ne-dxgi1_6-dxgi_gpu_preference"),
        ],
        Fix: new(CheckFixKind.Tweak,
            "Set the game to run on the graphics card: \"Run a game on the graphics card\" on Gaming sets it for the game's " +
            ".exe, as Windows' graphics settings do. The game picks it up the next time it starts.",
            TweakId: GamingTweaks.GpuPreferenceHighPerformance.Id),
        Judge: _ => [])
    {
        // With one graphics chip there is nothing else to run on.
        Fits = new(RequiresAll: HardwareTraits.MultipleGpus),
    }, JudgeIntegratedGpu);

    private static IEnumerable<CheckOutcome> JudgeIntegratedGpu(PlayReadings play)
    {
        var read = play.Samples.Select(sample => sample.GameGpus).OfType<IReadOnlyList<GpuChipUse>>().Where(chips => chips.Count > 0).ToList();
        // The chip the game kept busiest in each sample it drew in.
        var drawn = read.Select(chips => chips.MaxBy(chip => chip.Percent)!).Where(chip => chip.Percent >= DrawingPercent).ToList();
        if (drawn.Count == 0)
        {
            yield return new("", CheckState.CantTell, "Can't tell which graphics chip your last game ran on",
                read.Count == 0
                    ? $"Windows' GPU counters couldn't be read while {play.Game} ran."
                    : $"{play.Game} barely drew on any graphics chip while it ran.",
                read.Count == 0
                    ? $"Windows' GPU counters couldn't be read while {play.Game} ran."
                    : $"In every sample while {play.Game} ran it kept each graphics chip under {Whole(DrawingPercent)}% busy.", "");
            yield break;
        }

        var integrated = drawn.Where(chip => chip.Integrated).ToList();
        var card = read.SelectMany(chips => chips).Where(chip => !chip.Integrated)
            .GroupBy(chip => chip.Chip).MaxBy(chips => chips.Sum(chip => chip.Percent))?.Key;
        var onIntegrated = integrated.Count > MostOfTheGame * drawn.Count && play.Every * integrated.Count >= MeaningfulTime;
        var mainChip = onIntegrated
            ? integrated.GroupBy(chip => chip.Chip).MaxBy(chips => chips.Count())!.Key
            : drawn.Where(chip => !chip.Integrated).GroupBy(chip => chip.Chip).MaxBy(chips => chips.Count())?.Key ?? drawn[0].Chip;
        var listed = read.SelectMany(c => c).Select(c => c.Integrated ? $"{c.Chip} (integrated)" : c.Chip).Distinct().ToList();
        var reading = $"Read every {Seconds(play.Every)} seconds while {play.Game} ran for {Length(play.EndedAt - play.StartedAt)}. " +
                      $"Windows listed {string.Join(" and ", listed)}. {play.Game} drew in {drawn.Count} samples: on the integrated " +
                      $"graphics in {integrated.Count} of them, on a graphics card in {drawn.Count - integrated.Count}.";

        if (!onIntegrated)
        {
            yield return new("", CheckState.Ok, $"{play.Game} ran on the graphics card", $"It drew its frames on {mainChip}.", reading, "ok");
            yield break;
        }
        if (card is null)
        {
            yield return new("", CheckState.CantTell, $"{play.Game} ran on the integrated graphics",
                "Windows listed no working graphics card while it ran, so it had nothing faster to run on. A card switched off " +
                "in Device Manager, or by a laptop's own power-saving mode, isn't listed.", reading, mainChip);
            yield break;
        }
        yield return new("", CheckState.Found, $"{play.Game} ran on the integrated graphics",
            $"It drew its frames on {mainChip} for {Percent(integrated.Count, drawn.Count)} of the game, not on {card}. Integrated " +
            "graphics are many times slower than a graphics card.", reading, mainChip);
    }

    /// <summary>
    /// A card at or above this load counts as working hard enough for its full link: cards slow their link down in their
    /// lower power states, which they use at lighter loads.
    /// </summary>
    private const int LinkLoadPercent = 50;

    public static CheckDefinition PcieUnderLoad { get; } = DuringPlay(new(
        Id: "gpu.pcie-under-load",
        Name: "PCIe link under load",
        Area: CheckCatalogue.Areas.GraphicsCard,
        Reads: "Every 5 seconds while a game runs: the graphics card's live PCIe link and its load, beside the best link the " +
               "card and its slot reach together.",
        RunsIn: CheckRunsIn.DuringAGame,
        Cost: new(
            "Frames in games that send a lot to the graphics card: a link running at an older generation or with fewer lanes " +
            "than the card and slot can do gives the card less bandwidth. How much depends on the card, so no number is shown."),
        Evidence:
            "The card's driver reports its live link (NVML on NVIDIA). Cards slow their link down while idle to save power, " +
            "so only moments the card was at least half busy count. A link below the best the card and its slot reach, for " +
            "at least a tenth of that time and a minute in all, is a finding: something between the card and the slot, such " +
            "as a riser cable, dust in the slot or the slot's BIOS setting, keeps it from training to full speed.",
        Sources:
        [
            NvmlDeviceQueries,
            new("Dell: nvidia-smi output (a lower link speed at idle is by design)",
                "https://www.dell.com/support/kbdoc/en-uk/000235789/nvidia-smi-output"),
        ],
        Fix: new(CheckFixKind.BiosGuide,
            "Shut the PC down, switch the power supply off, and reseat the card firmly in its slot. If a riser cable connects " +
            "it, check the riser, or try the card in the slot without it. If it still runs slow, the guide shows how to set " +
            "the slot's PCIe speed back to Auto in the BIOS.",
            Button: "Open the BIOS guide",
            GuideId: BiosGuideIds.PcieSlot),
        Judge: _ => [])
    {
        // A laptop's graphics are soldered to the board, with no slot to reseat.
        Fits = new(DesktopsOnly: true),
    }, JudgePcieUnderLoad);

    private static IEnumerable<CheckOutcome> JudgePcieUnderLoad(PlayReadings play)
    {
        var cards = play.Samples.SelectMany(sample => sample.Gpus).GroupBy(card => card.Id).ToList();
        if (cards.Count == 0)
        {
            yield return new("", CheckState.CantTell, "Can't tell the graphics card's PCIe link in your last game",
                $"Its driver reported nothing while {play.Game} ran.",
                $"No graphics card driver answered while {play.Game} ran, so there was nothing to read.", "");
            yield break;
        }

        foreach (var card in cards)
        {
            var name = card.First().Name;
            var working = card
                .Where(reading => reading.Busy && (reading.LoadPercent is not { } load || load >= LinkLoadPercent))
                .Where(reading => reading is { Link: not null, BestLink: not null })
                .ToList();
            if (working.Count == 0)
            {
                var why = card.All(reading => reading.Link is null || reading.BestLink is null)
                    ? $"{name}'s driver didn't report its live PCIe link while {play.Game} ran."
                    : $"{name} was never at least half busy while {play.Game} ran, and its link slows down below that.";
                yield return new(card.Key, CheckState.CantTell, $"Can't tell {name}'s PCIe link under load", why, why, "");
                continue;
            }

            var best = working.Select(reading => reading.BestLink!).MaxBy(link => (link.Generation, link.Lanes ?? 0))!;
            var slow = working.Where(reading => Below(reading.Link!, reading.BestLink!)).ToList();
            var read = $"Read every {Seconds(play.Every)} seconds while {play.Game} ran for {Length(play.EndedAt - play.StartedAt)}: " +
                       $"{name} was at least half busy in {working.Count} samples. It and its slot reach {best.Label}; " +
                       (slow.Count == 0
                           ? "it ran at that in all of them."
                           : $"it ran below that in {slow.Count} of them, at {string.Join(" or ", slow.Select(r => r.Link!.Label).Distinct())}.");
            if (!Meaningful(slow.Count, working.Count, play.Every))
            {
                yield return new(card.Key, CheckState.Ok, $"{name} kept its full PCIe link while it worked",
                    $"It ran at {best.Label} while {play.Game} kept it busy.", read, "ok");
                continue;
            }

            var usual = slow.GroupBy(r => r.Link!.Label).MaxBy(links => links.Count())!.Key;
            yield return new(card.Key, CheckState.Found, $"{name} ran on a slower PCIe link",
                $"While it worked it ran at {usual} for {Percent(slow.Count, working.Count)} of the time, below the {best.Label} it " +
                "and its slot reach.", read, usual);
        }
    }

    /// <summary>An older generation, or fewer lanes where both are known.</summary>
    private static bool Below(PcieLink live, PcieLink best) =>
        live.Generation < best.Generation || (live.Lanes is { } lanes && best.Lanes is { } most && lanes < most);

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
            new("Microsoft: Memory performance information", "https://learn.microsoft.com/en-us/windows/win32/memory/memory-performance-information"),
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
                   $"memory in use peaked at {memory.Max(m => m.LoadPercent)}% (usually {(int)Statistics.Percentile(memory.Select(m => (double)m.LoadPercent), 0.5)}%), " +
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
        return $" Windows read memory back from the disk about {Whole(Statistics.Percentile(during, 0.5))} times a second while it was short" +
               (others.Count == 0 ? "." : $", {Whole(Statistics.Percentile(others, 0.5))} otherwise.");
    }

    /// <summary>A program at or above this share of the whole processor in a sample was using it.</summary>
    private const double BackgroundCpuPercent = 5;

    /// <summary>Steady: using it in at least this share of the samples, and a minute in all.</summary>
    private const double SteadyShare = 0.5;

    public static CheckDefinition BackgroundCpu { get; } = DuringPlay(new(
        Id: "cpu.background-programs",
        Name: "Background programs",
        Area: CheckCatalogue.Areas.Processor,
        Reads: "Every 5 seconds while a game runs: how much of the processor every other running program uses.",
        RunsIn: CheckRunsIn.DuringAGame,
        Cost: new(
            "A game that leans on the processor loses whatever another program takes from it. A game held back by the " +
            "graphics card may lose nothing."),
        Evidence:
            "Each program's processor time as Windows counts it for Task Manager, as a share of the whole processor, its " +
            "processes together. A program using 5% or more for at least half the game, and a minute in all, is a finding. " +
            "The game and the programs it started, shader compiling (Steam's shader pre-caching, Unreal's shader workers), " +
            "anti-cheat, game launchers, the parts of Windows that show the game and play its sound, and this app's own " +
            "measuring don't count.",
        Sources:
        [
            new("Microsoft: GetProcessTimes", "https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-getprocesstimes"),
        ],
        Fix: new(CheckFixKind.Advice,
            "Close the program while you play, or add it to the game's profile, which closes it when the game starts and " +
            "opens it again once the game closes."),
        Judge: _ => []), JudgeBackgroundCpu);

    private static IEnumerable<CheckOutcome> JudgeBackgroundCpu(PlayReadings play)
    {
        var samples = play.Samples.Select(sample => sample.Programs).OfType<IReadOnlyList<ProgramCpu>>().ToList();
        if (samples.Count == 0)
        {
            yield return new("", CheckState.CantTell, "Can't tell what else used the processor in your last game",
                $"Windows didn't say how much of the processor each program used while {play.Game} ran.",
                $"The programs' processor times couldn't be read while {play.Game} ran.", "");
            yield break;
        }

        // Each counted program's share in every sample it used the processor in, its processes together.
        var programs = samples
            .SelectMany(sample => sample
                .Where(program => Counts(program, play.GameExePath))
                .GroupBy(program => program.Name, StringComparer.OrdinalIgnoreCase)
                .Select(group => (Name: group.First().Name, Exe: group.Select(p => p.ExePath).FirstOrDefault(e => e is not null), Percent: group.Sum(p => p.Percent))))
            .GroupBy(use => use.Name, StringComparer.OrdinalIgnoreCase)
            .Select(group => (Name: group.First().Name, Exe: group.Select(u => u.Exe).FirstOrDefault(e => e is not null),
                Busy: group.Select(u => u.Percent).Where(p => p >= BackgroundCpuPercent).ToList(), Typical: Statistics.Percentile(group.Select(u => u.Percent), 0.5)))
            .ToList();
        var steady = programs
            .Where(p => p.Busy.Count >= SteadyShare * samples.Count && play.Every * p.Busy.Count >= MeaningfulTime)
            .OrderByDescending(p => p.Busy.Count)
            .ToList();
        var busiest = programs.OrderByDescending(p => p.Typical).Take(3).ToList();
        var read = $"Read every {Seconds(play.Every)} seconds while {play.Game} ran for {Length(play.EndedAt - play.StartedAt)}. " +
                   (busiest.Count == 0
                       ? "No other program used much of the processor."
                       : $"The busiest other programs: {string.Join(", ", busiest.Select(p => $"{p.Name} (about {Whole(p.Typical)}% when running)"))}.");

        if (steady.Count == 0)
        {
            yield return new("", CheckState.Ok, "No steady background use in your last game",
                $"No other program held 5% of the processor for long while {play.Game} ran.", read, "ok");
            yield break;
        }

        foreach (var program in steady)
            yield return new(program.Name, CheckState.Found, $"{program.Name} kept the processor busy in {play.Game}",
                $"It used about {Whole(Statistics.Percentile(program.Busy, 0.5))}% of the processor for {Percent(program.Busy.Count, samples.Count)} " +
                "of the game, which a game that leans on the processor loses.", read, "steady")
            {
                Fixes = [.. ProgramFixes(program.Name, program.Exe, play)],
            };
    }

    /// <summary>
    /// Whether a program's processor use counts against the game: not another copy of the game, shader compiling,
    /// anti-cheat, a game launcher, the parts of Windows that show the game and play its sound, or this app's measuring.
    /// </summary>
    private static bool Counts(ProgramCpu program, string? gameExe) =>
        !(gameExe is not null && program.ExePath is { } exe && WinPath.Same(exe, gameExe)) &&
        !ServesTheGame.Contains(program.Name) &&
        !ShaderCompilers.Contains(program.Name) &&
        !HardRules.IsAntiCheat(program.Name) &&
        !IsLauncher(program) &&
        !program.Name.StartsWith("PresentMon", StringComparison.OrdinalIgnoreCase);

    /// <summary>Windows' own work for the game (showing it, its sound), its kernel's bookkeeping, and this app.</summary>
    private static readonly HashSet<string> ServesTheGame = new(StringComparer.OrdinalIgnoreCase)
    {
        "System Idle Process", "Idle", "System", "Registry", "Memory Compression", "Secure System", "Interrupts",
        "dwm.exe", "audiodg.exe", "csrss.exe", "Elynt.Service.exe", "ElyntOptimizer.exe",
    };

    /// <summary>Shader compiling outside the game's own process: Steam's shader pre-caching, Unreal's shader workers.</summary>
    private static readonly HashSet<string> ShaderCompilers = new(StringComparer.OrdinalIgnoreCase)
    {
        "fossilize_replay.exe", "ShaderCompileWorker.exe",
    };

    /// <summary>The game launchers' own programs, which the games they start need.</summary>
    private static readonly HashSet<string> Launchers = new(StringComparer.OrdinalIgnoreCase)
    {
        "steam.exe", "steamwebhelper.exe", "steamservice.exe", "EpicGamesLauncher.exe", "EpicWebHelper.exe", "Battle.net.exe",
        "EADesktop.exe", "EABackgroundService.exe", "EALocalHostSvc.exe", "upc.exe", "UbisoftConnect.exe", "UplayWebCore.exe",
        "GalaxyClient.exe", "GalaxyClient Helper.exe", "GalaxyCommunication.exe", "RiotClientServices.exe", "RiotClientUx.exe",
        "RiotClientUxRender.exe", "SocialClubHelper.exe", "XboxPcApp.exe", "gamingservices.exe", "gamingservicesnet.exe",
    };

    /// <summary>A launcher's program, by name, or by its folder where the name is a common one (Battle.net's Agent.exe).</summary>
    private static bool IsLauncher(ProgramCpu program) =>
        Launchers.Contains(program.Name) ||
        program.ExePath?.Contains(@"\Battle.net\", StringComparison.OrdinalIgnoreCase) == true ||
        program.ExePath?.Contains(@"\Rockstar Games\Launcher\", StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>
    /// For a part of Windows: advice, since the app never closes it. For any other program: closing it in the game's
    /// profile, which the Engine offers only where a profile may close it.
    /// </summary>
    private static IEnumerable<CheckFix> ProgramFixes(string name, string? exe, PlayReadings play)
    {
        if (exe is null || HardRules.IsInWindowsFolder(exe))
        {
            yield return new(CheckFixKind.Advice, $"{name} is part of Windows, so the app never closes it. {WindowsWorkAdvice(name)}");
            yield break;
        }
        if (play.GameExePath is { } game)
            yield return new(CheckFixKind.CloseInProfile,
                $"Close {name} while {play.Game} runs: the game's profile closes it when the game starts and opens it again once it closes.",
                $"Close it in {play.Game}'s profile") { App = exe, Game = game };
        yield return new(CheckFixKind.Advice, $"Close {name} before you play, or check its own settings for work it does in the background.");
    }

    /// <summary>What Windows' busiest background workers were doing, and what helps.</summary>
    private static string WindowsWorkAdvice(string name) => name.ToLowerInvariant() switch
    {
        "searchindexer.exe" or "searchprotocolhost.exe" or "searchfilterhost.exe" =>
            "Windows Search was indexing files. It finishes on its own and slows down while the PC is in use; leave the PC on " +
            "for a while after adding many files.",
        "msmpeng.exe" or "mpdefendercoreservice.exe" =>
            "Microsoft Defender was scanning. A scan finishes on its own; Windows runs its scheduled scans while the PC is idle.",
        "tiworker.exe" or "trustedinstaller.exe" or "mousocoreworker.exe" or "wuauclt.exe" =>
            "Windows Update was installing updates. Let it finish, and restart when it asks, before you play.",
        _ => "It usually finishes on its own: let it finish before you play, or restart the PC if it keeps running.",
    };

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
