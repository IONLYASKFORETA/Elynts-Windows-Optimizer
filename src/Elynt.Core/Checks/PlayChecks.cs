using System.Globalization;
using Elynt.Core.Connection;
using Elynt.Core.Games;
using Elynt.Core.Sensors;
using Elynt.Core.Tweaks;

namespace Elynt.Core.Checks;

/// <summary>
/// The checks that run during a game. The service samples while the game runs, beside its play session, and judges
/// after it closes; nothing shows mid-game. Each is an entry in <see cref="CheckCatalogue.Default"/>, built with
/// <see cref="DuringPlay"/>: its <see cref="CheckDefinition.JudgePlay"/> judges one game's readings, and the page
/// shows what the last game found. A finding marks the game's play session, which before-and-after then leaves out.
/// </summary>
public static partial class PlayChecks
{
    /// <summary>A finding needs its cause in at least this share of the samples that count.</summary>
    public const double MeaningfulShare = 0.10;

    /// <summary>And for at least this long in all: a short blip isn't a finding.</summary>
    public static readonly TimeSpan MeaningfulTime = TimeSpan.FromMinutes(1);

    /// <summary>Heat throttling for at least this share of the busy samples is heavy, and gets a tray note after the game.</summary>
    public const double HeavyShare = 0.25;

    /// <summary>On AMD, a card within this many degrees of the top of its range counts as near it.</summary>
    private const int NearTopC = 5;

    /// <summary>On AMD, a clock this far under the card's usual busy clock counts as falling.</summary>
    private const double FallenClock = 0.90;

    /// <summary>A processor at or above this load counts as busy.</summary>
    private const double CpuBusyPercent = 20;

    /// <summary>A busy processor below this share of its usual clock has dropped a lot.</summary>
    private const double DroppedClock = 0.75;

    /// <summary>
    /// A check that runs during a game: <paramref name="judge"/> judges one game's readings once it closes, and the
    /// page lists what the last game found, or that it is checked during the next game before any was played.
    /// </summary>
    public static CheckDefinition DuringPlay(CheckDefinition check, Func<PlayReadings, IEnumerable<CheckOutcome>> judge) =>
        check with
        {
            RunsIn = CheckRunsIn.DuringAGame,
            Judge = reading => reading.LastGame is { } last
                ? last.Of(check.Id)
                : [new("", CheckState.CantTell, $"{check.Name}: checked during your next game",
                    "The app watches for this while a game runs, and says what it found once the game closes.",
                    "No game has been played since the app started checking this.", "")],
            JudgePlay = judge,
        };

    public static CheckDefinition GpuThrottling { get; } = DuringPlay(new(
        Id: "gpu.throttling",
        Name: "Graphics card throttling",
        Area: CheckCatalogue.Areas.GraphicsCard,
        Reads: "Every 5 seconds while a game runs: why the graphics card's driver slowed it down (heat, the power supply, " +
               "a missing power cable), and its temperature, clock and load.",
        RunsIn: CheckRunsIn.DuringAGame,
        Cost: new(
            "A card that throttles lowers its clocks to cool down or to live on the power it gets, so it draws fewer frames. " +
            "NVIDIA says its hardware slowdown cuts the clocks by half or more. A missing power cable can hold a card at its " +
            "slowest."),
        Evidence:
            "The driver's own reasons: NVML and NVAPI on NVIDIA, Intel's control library on Intel Arc. AMD's driver gives no " +
            "reason, so on AMD a card near the top of its temperature range while its clock falls counts as slowing for heat. " +
            "The power limit every card boosts up to is normal at full load and doesn't count, nor do moments the card was " +
            "idle. Only throttling for at least a tenth of the time the card was busy, and a minute in all, is a finding.",
        Sources:
        [
            new("NVIDIA: NVML clocks event reasons", "https://docs.nvidia.com/deploy/nvml-api/group__nvmlClocksEventReasons.html"),
            new("NVIDIA: NVAPI (NvAPI_GPU_GetPerfDecreaseInfo)", "https://github.com/NVIDIA/nvapi/blob/main/nvapi.h"),
            new("Intel: Graphics Control Library (ctlFrequencyGetState)",
                "https://github.com/intel/drivers.gpu.control-library/blob/master/include/igcl_api.h"),
            new("AMD: ADLX performance monitoring", "https://github.com/GPUOpen-LibrariesAndSDKs/ADLX/blob/main/SDK/Include/IPerformanceMonitoring.h"),
        ],
        Fix: new(CheckFixKind.Advice,
            "For heat: clean the dust out of the card and the case, make sure the case fans pull cool air past the card, and " +
            "check the card's fan curve in its own app. For a power cable: shut the PC down, switch the power supply off, and " +
            "plug in every power connector the card has, each on its own cable from the power supply where you can. For the " +
            "power supply: check its cables, and whether it is big enough for the card."),
        Judge: _ => []), JudgeGpuThrottling);

    private static IEnumerable<CheckOutcome> JudgeGpuThrottling(PlayReadings play)
    {
        var cards = play.Samples.SelectMany(sample => sample.Gpus).GroupBy(card => card.Id).ToList();
        if (cards.Count == 0)
        {
            yield return new("", CheckState.CantTell, "Can't tell whether the graphics card throttled",
                $"Its driver reported nothing while {play.Game} ran.",
                $"No graphics card driver answered while {play.Game} ran, so there was nothing to read.", "");
            yield break;
        }

        foreach (var card in cards)
        {
            var name = card.First().Name;
            var busy = card.Where(reading => reading.Busy).ToList();
            if (busy.Count == 0)
            {
                yield return new(card.Key, CheckState.CantTell, $"Can't tell whether {name} throttled",
                    $"It was idle all the time {play.Game} ran.", $"{name} was never busy in the samples taken while {play.Game} ran.", "idle");
                continue;
            }

            var slowed = busy.Select(reading => SlowdownsOf(reading, busy)).ToList();
            var hottest = busy.Max(reading => reading.TemperatureC);
            var hot = hottest is { } c ? $", at up to {c} °C" : "";
            var read = $"Read every {Seconds(play.Every)} seconds while {play.Game} ran for {Length(play.EndedAt - play.StartedAt)}: " +
                       $"{name} was busy in {busy.Count} samples{hot}. " +
                       string.Join(" ", Causes.Select(cause => (cause, count: slowed.Count(s => s.HasFlag(cause.Flag))))
                           .Where(c => c.count > 0)
                           .Select(c => $"{Capitalised(c.cause.Words)} in {c.count} of them ({Percent(c.count, busy.Count)}).")) +
                       (busy.Count(r => r.Slowdowns.HasFlag(GpuSlowdowns.PowerCap)) is > 0 and var capped
                           ? $" Held at its power limit in {capped} of them, which is normal at full load."
                           : "");

            var found = Causes
                .Select(cause => (cause, count: slowed.Count(s => s.HasFlag(cause.Flag))))
                .FirstOrDefault(c => Meaningful(c.count, busy.Count, play.Every));
            if (found.cause is not { } cause)
            {
                yield return new(card.Key, CheckState.Ok, "No throttling in your last game",
                    $"{name} kept its speed in {play.Game}.", read, "ok");
                continue;
            }

            var share = (double)found.count / busy.Count;
            yield return new(card.Key, CheckState.Found, cause.Title(name, play.Game),
                $"{cause.Line} for {Percent(found.count, busy.Count)} of the time it was busy{hot}.", read, cause.Fingerprint)
            {
                Urgent = cause.Flag == GpuSlowdowns.PowerCable || (cause.Flag == GpuSlowdowns.Heat && share >= HeavyShare),
            };
        }
    }

    /// <summary>The causes worth a finding, most urgent first: the first that lasted is the one named.</summary>
    private static readonly GpuCause[] Causes =
    [
        new(GpuSlowdowns.PowerCable, "power cable", "a power cable is missing",
            (name, game) => $"{name} is missing a power cable", "Its driver said a power connector isn't plugged in, which holds it back"),
        new(GpuSlowdowns.Heat, "heat", "slowed down from heat",
            (name, game) => $"{name} throttled from heat in {game}", "It slowed down to cool"),
        new(GpuSlowdowns.PowerSupply, "power supply", "braked by the power supply",
            (name, game) => $"The power supply slowed {name} in {game}", "The power supply braked it"),
        new(GpuSlowdowns.Hardware, "hardware slowdown", "slowed by its own hardware",
            (name, game) => $"{name} slowed itself down in {game}", "Its hardware slowed it, from heat or a power spike"),
    ];

    private sealed record GpuCause(GpuSlowdowns Flag, string Fingerprint, string Words, Func<string, string, string> Title, string Line);

    /// <summary>
    /// A busy moment's slowdowns. AMD's driver gives no reasons, so a card near the top of its temperature range while
    /// its clock has fallen below its usual busy clock counts as slowing for heat.
    /// </summary>
    private static GpuSlowdowns SlowdownsOf(GpuSpeedReading reading, IReadOnlyList<GpuSpeedReading> busy)
    {
        if (reading is not { HottestC: { } top, TemperatureC: { } temperature, ClockMHz: { } clock } || temperature < top - NearTopC)
            return reading.Slowdowns;
        var usual = Percentile(busy.Select(r => r.ClockMHz).OfType<int>().Select(v => (double)v), 0.9);
        return clock < usual * FallenClock ? reading.Slowdowns | GpuSlowdowns.Heat : reading.Slowdowns;
    }

    public static CheckDefinition CpuThrottling { get; } = DuringPlay(new(
        Id: "cpu.throttling",
        Name: "Processor throttling",
        Area: CheckCatalogue.Areas.Processor,
        Reads: "Windows' System log for firmware limiting the processor's speed (Kernel-Processor-Power event 37) while a game " +
               "runs, and the processor's clock and load every 5 seconds.",
        RunsIn: CheckRunsIn.DuringAGame,
        Cost: new(
            "A held-back processor runs below its normal clocks, which costs frames in games that lean on the processor."),
        Evidence:
            "Event 37 is Windows' own note that the PC's firmware limited the processor's speed. Without it, a clock well " +
            "below the processor's usual clock while it is busy is a sign: laptops run near their heat limit by design, so " +
            "only a drop of a quarter or more, for at least a tenth of the busy time and a minute in all, counts. The " +
            "processor's own heat and power limits need the optional PawnIO driver to read, which this check doesn't use.",
        Sources:
        [
            new("Microsoft: processor power management", "https://learn.microsoft.com/en-us/windows-server/administration/performance-tuning/hardware/power/power-performance-tuning"),
            new("Microsoft support: Kernel-Processor-Power event 37", "https://support.microsoft.com/en-us/help/4043839"),
        ],
        Fix: new(CheckFixKind.Advice,
            "Check the processor's cooling: clean the dust out of its cooler, and check that the cooler sits firmly and its fan " +
            "spins. Plug a laptop in, and pick Best performance in Windows' power mode. A power plan that caps the processor " +
            "shows as its own check."),
        Judge: _ => []), JudgeCpuThrottling);

    private static IEnumerable<CheckOutcome> JudgeCpuThrottling(PlayReadings play)
    {
        var busy = play.Samples
            .Select(sample => (Clock: Value(sample, SensorIds.CpuClock), Load: Value(sample, SensorIds.CpuLoad)))
            .Where(s => s is { Clock: > 0, Load: >= CpuBusyPercent })
            .Select(s => s.Clock!.Value)
            .ToList();
        var usual = busy.Count == 0 ? 0 : Percentile(busy, 0.9);
        var dropped = busy.Where(clock => clock < usual * DroppedClock).ToList();
        var events = play.FirmwareLimits is { } count
            ? count switch
            {
                0 => "Windows logged no firmware limit on the processor while it ran.",
                1 => "Windows logged once that firmware limited the processor's speed while it ran.",
                _ => $"Windows logged {count} times that firmware limited the processor's speed while it ran.",
            }
            : play.FirmwareLimitsUnread is { } why ? $"Windows' log couldn't be read: {why}" : "";
        var clocks = busy.Count == 0
            ? "The processor's clock and load weren't read."
            : $"Busy in {busy.Count} samples, usually at {Mhz(usual)}; {dropped.Count} of them a quarter or more below that.";
        var read = $"Read while {play.Game} ran for {Length(play.EndedAt - play.StartedAt)}. {events} {clocks}".Replace("  ", " ").Trim();

        if (play.FirmwareLimits > 0)
        {
            yield return new("", CheckState.Found, $"Firmware held the processor back in {play.Game}",
                "Windows logged that the PC's firmware limited the processor's speed while you played.", read, "firmware");
            yield break;
        }
        if (Meaningful(dropped.Count, busy.Count, play.Every))
        {
            yield return new("", CheckState.Found, $"The processor slowed down in {play.Game}",
                $"While busy it ran at about {Mhz(Percentile(dropped, 0.5))} instead of its usual {Mhz(usual)} for " +
                $"{Percent(dropped.Count, busy.Count)} of the time.", read, "clock");
            yield break;
        }
        if (play.FirmwareLimits is null && busy.Count == 0)
        {
            yield return new("", CheckState.CantTell, "Can't tell whether the processor throttled",
                $"Neither Windows' log nor the processor's clock could be read while {play.Game} ran.", read, "");
            yield break;
        }
        yield return new("", CheckState.Ok, "No processor throttling in your last game",
            $"The processor kept its speed in {play.Game}.", read, "ok");
    }

    /// <summary>
    /// A program that moved at least this much one way during a match is a big transfer, and a finding: 100 MB, far more
    /// than the few megabytes of web pages, chat and telemetry a match sees, and enough to fill a home line's upload for
    /// a while.
    /// </summary>
    public const long BigTransfer = 100L << 20;

    public static CheckDefinition BigTransfers { get; } = DuringPlay(new(
        Id: "network.big-transfers",
        Name: "Big transfers during play",
        Area: CheckCatalogue.Areas.Network,
        Reads: "Windows' kernel network events while a game runs: how much every other program sends and receives over the " +
               "internet, by program.",
        RunsIn: CheckRunsIn.DuringAGame,
        Cost: new(
            "Online games: a big upload or download fills the line, and the game's packets wait behind it at the router, " +
            "which shows as lag and ping spikes. A download can also take processor and disk time from the game while it " +
            "unpacks. No measured range fits every line, so no number is shown."),
        Evidence:
            "Counted from Windows' own kernel network events, the feed Resource Monitor's network view reads, while the game " +
            "runs. The game's own traffic and traffic on the home network don't count. A program that moved 100 MB or more " +
            "one way during the match is a finding: far more than the few megabytes of web pages, chat and telemetry a match " +
            "sees. Home lines upload far slower than they download, so a big upload can fill the line on its own. Whether it " +
            "caused lag in that match depends on the line: the connection check shows whether the line past the router was " +
            "busy.",
        Sources:
        [
            new("Microsoft: Delivery Optimization reference", "https://learn.microsoft.com/en-us/windows/deployment/do/waas-delivery-optimization-reference"),
            new("Microsoft: Use OneDrive policies to control sync settings", "https://learn.microsoft.com/en-us/sharepoint/use-group-policy"),
            new("Steam Support: Downloads settings", "https://help.steampowered.com/en/faqs/view/71AB-698D-57EB-178C"),
            new("Epic Games: How to throttle downloads in the Epic Games Launcher", "https://www.epicgames.com/help/epic-games-store-c-202300000001639/a202300000015320"),
            new("Blizzard: Battle.net download settings", "https://support.blizzard.com/en/article/43662"),
        ],
        Fix: new(CheckFixKind.Advice,
            "Close the program while you play in the game's profile, or cap its uploads there; cap Windows Update or " +
            "OneDrive on Gaming's Network group; or set your launcher to pause its downloads during games."),
        Judge: _ => []), JudgeBigTransfers) with { LeavesSessionOut = false };

    private static IEnumerable<CheckOutcome> JudgeBigTransfers(PlayReadings play)
    {
        if (play.Transfers is not { } transfers)
        {
            yield return new("", CheckState.CantTell, "Can't tell what used the connection in your last game",
                $"Windows' network events couldn't be read while {play.Game} ran.",
                $"Windows' kernel network events couldn't be read while {play.Game} ran, so nothing was counted.", "");
            yield break;
        }

        var counted = $"Counted from Windows' network events while {play.Game} ran for {Length(play.EndedAt - play.StartedAt)}";
        var big = transfers.Where(t => Math.Max(t.SentBytes, t.ReceivedBytes) >= BigTransfer).ToList();
        if (big.Count == 0)
        {
            var moved = transfers.Count == 0 ? "no other program moved 10 MB or more." : $"{string.Join("; ", transfers.Select(t => t.Moved))}.";
            yield return new("", CheckState.Ok, "No big transfers in your last game",
                $"No other program moved 100 MB or more while {play.Game} ran.", $"{counted}: {moved}", "ok");
            yield break;
        }

        foreach (var transfer in big)
        {
            var uploads = transfer.SentBytes >= BigTransfer;
            var downloads = transfer.ReceivedBytes >= BigTransfer;
            var where = transfer.ExePath is { } exe ? $" ({exe})" : "";
            yield return new(transfer.Name, CheckState.Found, $"{transfer.Moved} during your last {play.Game} match",
                uploads
                    ? "Big uploads fill a home line's upload, so the game's packets wait behind them: lag and ping spikes."
                    : "A big download fills the line, so the game's packets wait behind it: lag and ping spikes.",
                $"{counted}: {transfer.Name}{where} sent {ConnectionUse.Size(transfer.SentBytes)} and received " +
                $"{ConnectionUse.Size(transfer.ReceivedBytes)} over the internet.",
                // A dismissal holds while the same program moves a lot the same way.
                (uploads, downloads) switch { (true, true) => "uploads+downloads", (true, false) => "uploads", _ => "downloads" })
            {
                Fixes = [.. TransferFixes(transfer, uploads, play)],
            };
        }
    }

    /// <summary>
    /// What fits the program, best first: Windows Update's download cap; for any other program not part of Windows,
    /// closing it in the game's profile, capping its uploads there when it uploaded a lot, OneDrive's cap and a launcher's
    /// own download setting. The Engine offers only those that fit (never closing the launcher a game needs).
    /// </summary>
    private static IEnumerable<CheckFix> TransferFixes(ProgramTransfer transfer, bool uploads, PlayReadings play)
    {
        if (transfer.Service is { } service && ConnectionUse.WindowsUpdateServices.Contains(service))
        {
            yield return new(CheckFixKind.Tweak,
                "Cap Windows Update's background downloads on Gaming's Network group, so an update can't fill your line while you play.",
                "Open the Windows Update cap", NetworkTweaks.WindowsUpdateDownloadCap.Id);
            yield break;
        }
        if (transfer.Name == ConnectionUse.Unnamed)
        {
            yield return new(CheckFixKind.Advice,
                "Windows didn't say which program this was. Resource Monitor's Network tab lists the programs using the " +
                "connection: open it while you play to find this one, then close it or pause it before you play.");
            yield break;
        }
        // Windows' own System process has no .exe.
        if (transfer.ExePath is not { } exe || HardRules.IsInWindowsFolder(exe))
        {
            var who = transfer.ExePath is null ? "This is Windows' own traffic" : $"{transfer.Name} is part of Windows";
            yield return new(CheckFixKind.Advice,
                $"{who}, so the app never closes it or caps it. It usually finishes on its own: let it finish before you play.");
            yield break;
        }

        var name = transfer.Name;
        if (play.GameExePath is { } game)
        {
            yield return new(CheckFixKind.CloseInProfile,
                $"Close {name} while {play.Game} runs: the game's profile closes it when the game starts and opens it again once it closes.",
                $"Close it in {play.Game}'s profile") { App = exe, Game = game };
            if (uploads)
                yield return new(CheckFixKind.CapUploadsInProfile,
                    $"Keep {name} running but cap its uploads while {play.Game} runs, in the game's profile.",
                    $"Cap its uploads in {play.Game}'s profile") { App = exe, Game = game };
        }
        if (string.Equals(WinPath.FileName(exe), "OneDrive.exe", StringComparison.OrdinalIgnoreCase))
            yield return new(CheckFixKind.Tweak,
                "Cap OneDrive's uploads and downloads at all times on Gaming's Network group; the cap applies once OneDrive restarts.",
                "Open the OneDrive cap", NetworkTweaks.OneDriveBandwidthCap.Id);
        if (LauncherAdvice(exe) is { } advice)
            yield return new(CheckFixKind.Advice, advice);
    }

    /// <summary>A launcher's own setting for its downloads during games, which the app doesn't change; null for any other program.</summary>
    private static string? LauncherAdvice(string exe) => WinPath.FileName(exe).ToLowerInvariant() switch
    {
        "steam.exe" or "steamwebhelper.exe" or "steamservice.exe" =>
            "In Steam: Settings > Downloads, untick \"Allow downloads during gameplay\", so Steam pauses its downloads while a game runs.",
        "epicgameslauncher.exe" or "epicwebhelper.exe" =>
            "In the Epic Games Launcher: Settings, tick \"Throttle downloads\" and set a speed.",
        _ when exe.Contains(@"\Battle.net\", StringComparison.OrdinalIgnoreCase) =>
            "In Battle.net: Settings > Downloads, set a download bandwidth limit, and leave Battle.net running, because its games need it.",
        _ => null,
    };

    /// <summary>A cause lasted: in at least a tenth of the samples that count, and a minute in all.</summary>
    private static bool Meaningful(int count, int of, TimeSpan every) =>
        count > 0 && (double)count / of >= MeaningfulShare && every * count >= MeaningfulTime;

    private static double? Value(PlaySample sample, string id) => sample.Sensors.FirstOrDefault(s => s.Id == id)?.Value;

    private static double Percentile(IEnumerable<double> values, double share)
    {
        var sorted = values.Order().ToArray();
        return sorted.Length == 0 ? 0 : sorted[Math.Clamp((int)Math.Ceiling(share * sorted.Length) - 1, 0, sorted.Length - 1)];
    }

    private static string Percent(int count, int of) => $"{Math.Round(100.0 * count / of).ToString(CultureInfo.InvariantCulture)}%";

    private static string Mhz(double mhz) => $"{Math.Round(mhz).ToString("#,0", CultureInfo.InvariantCulture)} MHz";

    private static string Seconds(TimeSpan every) => every.TotalSeconds.ToString("0", CultureInfo.InvariantCulture);

    private static string Capitalised(string words) => words.Length == 0 ? words : char.ToUpperInvariant(words[0]) + words[1..];

    /// <summary>"40 minutes", "1 hour 5 minutes".</summary>
    private static string Length(TimeSpan length)
    {
        var minutes = (int)Math.Round(length.TotalMinutes);
        return minutes switch
        {
            < 1 => "under a minute",
            1 => "1 minute",
            < 60 => $"{minutes} minutes",
            _ => minutes % 60 == 0 ? $"{minutes / 60} hour{(minutes >= 120 ? "s" : "")}" : $"{minutes / 60} hour{(minutes >= 120 ? "s" : "")} {minutes % 60} minutes",
        };
    }
}
