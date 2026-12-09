using System.Globalization;
using Elynt.Core.Tweaks;

namespace Elynt.Core.Checks;

/// <summary>
/// Every PC check, in the order the PC checks page lists them, kept apart from the tweak catalogue. A new check is one
/// more <see cref="CheckDefinition"/> here: its read, where it runs, its cost, its evidence, its fix, which PCs it fits
/// and how it judges what it read.
/// </summary>
public sealed class CheckCatalogue(IReadOnlyList<CheckDefinition> checks)
{
    public IReadOnlyList<CheckDefinition> Checks => checks;

    /// <summary>The words areas are named by on the page.</summary>
    public static class Areas
    {
        public const string Display = "Display";
        public const string Storage = "Storage";
        public const string Power = "Power";
    }

    private static readonly Source QueryDisplayConfig = new(
        "Microsoft: QueryDisplayConfig", "https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-querydisplayconfig");

    public static CheckDefinition RefreshRate { get; } = new(
        Id: "display.refresh-rate",
        Name: "Refresh rate",
        Area: Areas.Display,
        Reads: "Each monitor's current mode, and the modes Windows offers it at the same resolution.",
        RunsIn: CheckRunsIn.Window,
        Cost: new(
            "A monitor shows at most as many frames a second as its refresh rate. A 144 Hz monitor left at 60 Hz shows 60 " +
            "frames a second, 16.7 ms apart instead of 6.9 ms, however fast the graphics card is."),
        Evidence:
            "Read from Windows' own display settings, the values Windows itself uses: the mode each monitor runs now, and " +
            "the highest rate Windows offers it at that resolution. 59.94 Hz counts as 60, and interlaced modes are left " +
            "out. A cable or port that holds a monitor back hides its higher rates from Windows too, so this can't see that.",
        Sources:
        [
            QueryDisplayConfig,
            new("Microsoft: EnumDisplaySettingsExW",
                "https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-enumdisplaysettingsexw"),
        ],
        Fix: new(CheckFixKind.DisplaySettings,
            "Open Windows' advanced display settings, choose this monitor, and pick its highest refresh rate. If you keep " +
            "it lower on purpose, such as for a game locked to 60, press This is on purpose.",
            Button: "Display settings"),
        Judge: JudgeRefreshRates);

    private static IEnumerable<CheckOutcome> JudgeRefreshRates(CheckReading reading)
    {
        foreach (var display in reading.Displays.Displays)
        {
            var current = display.Current;
            var size = $"{current.Width} × {current.Height}";
            if (current.Interlaced)
            {
                yield return new(display.Id, CheckState.CantTell, $"Can't tell {display.Name}'s top refresh rate",
                    "It runs an interlaced mode, which this check leaves out.",
                    $"{display.Name} runs an interlaced mode at {size}.", "interlaced");
                continue;
            }

            var top = display.Modes
                .Where(mode => !mode.Interlaced && mode.Width == current.Width && mode.Height == current.Height)
                .Select(mode => mode.RefreshHz)
                .DefaultIfEmpty(0)
                .Max();
            if (top <= 0)
            {
                yield return new(display.Id, CheckState.CantTell, $"Can't tell {display.Name}'s top refresh rate",
                    $"Windows listed no modes for it at {size}.",
                    $"{display.Name} runs at {Hz(current.RefreshHz)} Hz at {size}, and Windows listed no modes for it at that resolution.",
                    "no modes");
                continue;
            }

            // Rounded, so 59.94 Hz and 60 Hz count as the same rate.
            var now = (int)Math.Round(current.RefreshHz);
            var best = Math.Max(now, (int)Math.Round(top));
            var read = $"{display.Name} runs at {Hz(current.RefreshHz)} Hz at {size}. Windows offers it up to {Hz(top)} Hz at that resolution.";
            var fingerprint = $"{now}/{best} Hz at {current.Width}x{current.Height}";
            yield return now < best
                ? new(display.Id, CheckState.Found, $"{display.Name} runs at {now} Hz",
                    $"It can do {best} Hz at {size}. Frames above {now} a second never reach the screen.", read, fingerprint)
                : new(display.Id, CheckState.Ok, $"{display.Name} at its top {best} Hz",
                    $"The highest rate Windows offers it at {size}.", read, fingerprint);
        }
    }

    public static CheckDefinition MonitorCable { get; } = new(
        Id: "display.monitor-cable",
        Name: "Monitor cable",
        Area: Areas.Display,
        Reads: "Which graphics chip drives each monitor, and whether a graphics card is fitted.",
        RunsIn: CheckRunsIn.Window,
        Cost: new(
            "Games may run on the processor's built-in graphics instead of the graphics card. Or Windows draws each frame " +
            "on the card and copies it to the motherboard's port, which adds delay and usually loses G-SYNC or FreeSync."),
        Evidence:
            "Windows names the graphics chip that drives each monitor, and DirectX says whether that chip is built into the " +
            "processor. Microsoft documents copying frames between chips as how laptops with two graphics chips work. No " +
            "measured cost on a desktop was found, so no number is shown.",
        Sources:
        [
            QueryDisplayConfig,
            new("Microsoft: DXCoreAdapterProperty (IsIntegrated)",
                "https://learn.microsoft.com/en-us/windows/win32/api/dxcore_interface/ne-dxcore_interface-dxcoreadapterproperty"),
            new("Microsoft: Hybrid system DDI", "https://learn.microsoft.com/en-us/windows-hardware/drivers/display/hybrid-system-ddi"),
        ],
        Fix: new(CheckFixKind.Advice,
            "Plug the monitor's cable into a port on the graphics card: the ports in a row of their own lower down at the " +
            "back of the PC, not the ones beside the USB ports. If a second monitor stays on the motherboard on purpose, for " +
            "chat or video, press This is on purpose."),
        Judge: JudgeMonitorCables)
    {
        // A laptop's built-in screen is meant to be on its integrated graphics, and many laptops wire their ports there too.
        Fits = new(DesktopsOnly: true),
    };

    private static IEnumerable<CheckOutcome> JudgeMonitorCables(CheckReading reading)
    {
        var setup = reading.Displays;
        // Without a working graphics card, the motherboard's ports are the right ones.
        if (setup.Chips.FirstOrDefault(chip => !chip.Integrated) is not { } card)
            yield break;
        foreach (var display in setup.Displays.Where(display => !display.Internal))
        {
            if (display.Chip is not { } chip)
            {
                yield return new(display.Id, CheckState.CantTell, $"Can't tell which graphics chip drives {display.Name}",
                    "Windows didn't say. A USB display adapter is one cause.",
                    $"Windows didn't name the graphics chip that drives {display.Name}.", "unknown");
                continue;
            }

            var read = chip.Integrated
                ? $"{display.Name} is driven by {chip.Name}, which is built into the processor. This PC also has {card.Name}."
                : $"{display.Name} is driven by {chip.Name}.";
            var fingerprint = $"{chip.Name}|{(display.Main ? "main" : "second")}";
            if (!chip.Integrated)
                yield return new(display.Id, CheckState.Ok, $"{display.Name} is on the graphics card", $"It runs from the {chip.Name}.", read, fingerprint);
            else if (display.Main)
                yield return new(display.Id, CheckState.Found, "Your main monitor is plugged into the motherboard",
                    $"A graphics card is fitted, but {display.Name} runs from the processor's graphics.", read, fingerprint);
            else
                yield return new(display.Id, CheckState.Found, "A second monitor is on the motherboard",
                    $"Fine for chat or video. A game shown on {display.Name} may run on the processor's graphics.", read, fingerprint)
                {
                    Note = true,
                };
        }
    }

    public static CheckDefinition VariableRefreshRate { get; } = new(
        Id: "display.variable-refresh-rate",
        Name: "Variable refresh rate",
        Area: Areas.Display,
        Reads: "Whether a monitor says it can do variable refresh rate, and Windows' variable refresh rate switch for games.",
        // The monitor's own description is read by the service, and the switch is in the user's registry, which the
        // service reads for the account that asked, as it does for every tweak.
        RunsIn: CheckRunsIn.Service,
        Cost: new(
            "Not frames: without it, older DirectX 11 games played full screen either tear, or wait for the screen with " +
            "V-Sync, which adds delay and stutter whenever the frame rate dips."),
        Evidence:
            "The monitor's own description (its EDID) says it can do FreeSync, G-SYNC Compatible or HDMI VRR. The switch is " +
            "Windows' own, for DirectX 11 games without variable refresh rate of their own. Games that have it use the " +
            "graphics driver's G-SYNC or FreeSync setting, which this check doesn't read yet. A monitor that can't do it " +
            "is not a finding.",
        Sources:
        [
            new("Microsoft DirectX blog: Navigating the redesigned Graphics settings page",
                "https://devblogs.microsoft.com/directx/navigating-the-redesigned-graphics-settings-page"),
        ],
        Fix: new(CheckFixKind.Tweak,
            "Turn on Windows' variable refresh rate on the Gaming page. G-SYNC or FreeSync also has to be on in the " +
            "graphics driver's own app and in the monitor's menu.",
            TweakId: GamingTweaks.VariableRefreshRateOn.Id),
        Judge: JudgeVariableRefreshRate)
    {
        Fits = new(RequiresAll: HardwareTraits.VrrDisplay),
    };

    private static IEnumerable<CheckOutcome> JudgeVariableRefreshRate(CheckReading reading)
    {
        if (reading.StateOf(GamingTweaks.VariableRefreshRateOn.Id) is not { } state)
            yield break;
        yield return state == TweakState.On
            ? new("", CheckState.Ok, "Variable refresh rate on", "Your monitor can do it, and Windows' switch for games is on.",
                "A monitor can do variable refresh rate, and Windows' variable refresh rate switch for games is on.", "on")
            : new("", CheckState.Found, "Variable refresh rate is off", "Your monitor can do it, but Windows' switch for games is off.",
                "A monitor can do variable refresh rate, but Windows' variable refresh rate switch for games is off.", "off");
    }

    public static CheckDefinition GameOnHardDrive { get; } = new(
        Id: "storage.game-on-hard-drive",
        Name: "Games on a hard drive",
        Area: Areas.Storage,
        Reads: "The drive each game the app found is installed on, and whether that drive is a hard drive or an SSD.",
        RunsIn: CheckRunsIn.Service,
        Cost: new(
            "Longer loading, and stutter in games that load the world while you play. A hard drive reads small files many " +
            "times slower than an SSD, and newer games are made for SSD speeds."),
        Evidence:
            "The drive type is what Windows' storage service reports for the disk. A drive it can't name, such as some USB " +
            "boxes and RAID, is left out rather than guessed. No measured frame-rate numbers were found, so no number is shown.",
        Sources:
        [
            new("Microsoft: MSFT_PhysicalDisk class (MediaType)",
                "https://learn.microsoft.com/en-us/windows-hardware/drivers/storage/msft-physicaldisk"),
            new("Microsoft DirectX blog: DirectStorage is coming to PC", "https://devblogs.microsoft.com/directx/directstorage-is-coming-to-pc/"),
        ],
        Fix: new(CheckFixKind.Advice,
            "Move the game to an SSD with its launcher's own move feature: in Steam, the game's Properties > Installed Files " +
            "> Move install folder; in other launchers, the game's settings. The app doesn't move games."),
        Judge: JudgeGamesOnHardDrives);

    private static IEnumerable<CheckOutcome> JudgeGamesOnHardDrives(CheckReading reading)
    {
        if (reading.Volumes is not { } volumes)
            yield break;
        var games = reading.Games.Select(game => (Game: game, Volume: VolumeOf(volumes, game.InstallPath))).ToList();
        // A drive of unknown type shows nothing, rather than a guess.
        var placed = games.Where(g => g.Volume is { Media: not DriveMedia.Unknown }).ToList();
        if (placed.Count == 0)
            yield break;

        var slow = placed.Where(g => g.Volume!.Media == DriveMedia.HardDrive).OrderBy(g => g.Game.Name).ToList();
        if (slow.Count == 0)
        {
            yield return new("", CheckState.Ok, placed.Count == games.Count ? "Every game is on an SSD" : "Games on an SSD",
                placed.Count == 1 ? "The game the app found is on an SSD." : $"The {placed.Count} games the app found are on SSDs.",
                $"Every game the app could place is on an SSD: {string.Join(", ", placed.Select(g => g.Game.Name).Order())}.", "ssd");
            yield break;
        }

        var drives = slow.Select(g => g.Volume!.Root).Distinct().ToList();
        yield return new("", CheckState.Found,
            slow.Count == 1 ? $"{slow[0].Game.Name} is on a hard drive" : $"{slow.Count} games are on a hard drive",
            $"{string.Join(" and ", drives)} {(drives.Count == 1 ? "is a hard drive" : "are hard drives")}. Games on it load slower and can stutter while they load.",
            string.Join(" ", slow.Select(g => $"{g.Game.Name} is in {g.Game.InstallPath}, on a hard drive.")),
            string.Join("|", slow.Select(g => g.Game.InstallPath.ToUpperInvariant()).Order()));
    }

    public static CheckDefinition FreeSpace { get; } = new(
        Id: "storage.free-space",
        Name: "Free space",
        Area: Areas.Storage,
        Reads: "The free space on the Windows drive and on each drive that holds a game.",
        RunsIn: CheckRunsIn.Service,
        Cost: new(
            "Not frames: Windows updates and game patches need room to install, and a nearly full SSD writes slower, so " +
            "installs, patches and shader caches take longer."),
        Evidence:
            "Free and total space as Windows reports them. Under 10% free is a rule of thumb, not a measured limit, and a " +
            "drive kept full of files on purpose is fine. Drives with neither Windows nor a game on them aren't checked.",
        Sources:
        [
            new("Microsoft: GetDiskFreeSpaceExW", "https://learn.microsoft.com/en-us/windows/win32/api/fileapi/nf-fileapi-getdiskfreespaceexw"),
        ],
        Fix: new(CheckFixKind.Cleanup,
            "Scan with Clean up to clear caches and leftovers, and move or uninstall games you no longer play.",
            Button: "Clean up"),
        Judge: JudgeFreeSpace);

    /// <summary>Below this share free, a drive that Windows or games need is a finding.</summary>
    private const int LowFreePercent = 10;

    private static IEnumerable<CheckOutcome> JudgeFreeSpace(CheckReading reading)
    {
        if (reading.Volumes is not { } volumes)
            yield break;
        var gameDrives = reading.Games.Select(game => VolumeOf(volumes, game.InstallPath)).OfType<Volume>().ToHashSet();
        foreach (var volume in volumes.Where(v => (v.HoldsWindows || gameDrives.Contains(v)) && v.TotalBytes > 0))
        {
            var percent = (int)Math.Floor(volume.FreeBytes * 100.0 / volume.TotalBytes);
            var holds = volume.HoldsWindows ? "Windows" : "games";
            var read = $"{volume.Root} holds {holds} and has {Cleanup.CleanupSizes.Format(volume.FreeBytes)} free of " +
                       $"{Cleanup.CleanupSizes.Format(volume.TotalBytes)} ({percent}%).";
            // Holds while the same drive stays under 10% free, however the exact free space moves.
            var fingerprint = $"under {LowFreePercent}% of {volume.TotalBytes}";
            yield return percent < LowFreePercent
                ? new(volume.Root, CheckState.Found,
                    volume.HoldsWindows ? $"The Windows drive is {percent}% free" : $"{volume.Root} is {percent}% free",
                    $"{Cleanup.CleanupSizes.Format(volume.FreeBytes)} left. Updates and game patches need room to install.", read, fingerprint)
                : new(volume.Root, CheckState.Ok,
                    volume.HoldsWindows ? $"Windows drive {percent}% free" : $"{volume.Root} {percent}% free",
                    $"{Cleanup.CleanupSizes.Format(volume.FreeBytes)} free of {Cleanup.CleanupSizes.Format(volume.TotalBytes)}.", read, "ok");
        }
    }

    public static CheckDefinition PowerPlanCap { get; } = new(
        Id: "power.processor-cap",
        Name: "Power plan cap",
        Area: Areas.Power,
        Reads: "The active power plan's maximum processor state, plugged in.",
        RunsIn: CheckRunsIn.Service,
        Cost: new(
            "The processor never runs above that share of its top speed, so games that lean on the processor lose frames."),
        Evidence:
            "Read from the active power plan, as powercfg shows it. Microsoft documents this setting as a cap on the " +
            "processor's speed, with 75% as its own example. Only the plugged-in value is read: a lower cap on battery is " +
            "normal for a laptop.",
        Sources:
        [
            new("Microsoft: Maximum processor state",
                "https://learn.microsoft.com/en-us/windows-hardware/customize/power-settings/processor-power-management-options"),
        ],
        Fix: new(CheckFixKind.Tweak,
            "Pick High performance on the Gaming page's power plan row, or set Maximum processor state back to 100% in the " +
            "plan's advanced settings (Control Panel > Power Options > Change plan settings).",
            TweakId: GamingTweaks.HighPerformancePlan.Id),
        Judge: JudgePowerPlanCap);

    private static IEnumerable<CheckOutcome> JudgePowerPlanCap(CheckReading reading)
    {
        if (reading.System.Power is not { } power)
            yield break;
        var plan = power.GetActive();
        var percent = power.GetSetting(plan, Power.PowerSettings.ProcessorSubgroup, Power.PowerSettings.MaxProcessorState, Power.PowerSource.Ac);
        var read = $"The active power plan ({plan}) lets the processor run at up to {percent}% of its top speed while plugged in.";
        yield return percent < 100
            ? new("", CheckState.Found, $"Your power plan caps the processor at {percent}%",
                $"The processor never runs above {percent}% of its top speed while plugged in.", read, $"{plan}|{percent}")
            : new("", CheckState.Ok, "Power plan not capped", "The processor may run at its full speed while plugged in.", read, "ok");
    }

    /// <summary>The volume a folder is on: the one with the longest root the folder starts with.</summary>
    private static Volume? VolumeOf(IReadOnlyList<Volume> volumes, string folder) => volumes
        .Where(volume => folder.StartsWith(volume.Root, StringComparison.OrdinalIgnoreCase))
        .MaxBy(volume => volume.Root.Length);

    /// <summary>A refresh rate as Windows shows it: "60", "59.94".</summary>
    private static string Hz(double rate) => rate.ToString("0.##", CultureInfo.InvariantCulture);

    /// <summary>The checks, in page order. Declared last: static members start in the order they are written.</summary>
    public static CheckCatalogue Default { get; } = new([RefreshRate, MonitorCable, VariableRefreshRate, GameOnHardDrive, FreeSpace, PowerPlanCap]);
}
