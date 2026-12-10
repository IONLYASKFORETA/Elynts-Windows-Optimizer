using System.Globalization;
using Elynt.Core.Bios;
using Elynt.Core.Drivers;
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
        public const string GraphicsCard = "Graphics card";
        public const string Processor = "Processor";
        public const string Memory = "Memory";
        public const string Storage = "Storage";
        public const string Power = "Power";
        public const string Network = "Network";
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

    private static readonly Source NvmlDeviceQueries = new(
        "NVIDIA: NVML device queries (BAR1 memory, PCIe links)", "https://docs.nvidia.com/deploy/nvml-api/group__nvmlDeviceQueries.html");

    private static readonly Source TechPowerUpResizableBar = new(
        "TechPowerUp: NVIDIA Resizable BAR performance test",
        "https://www.techpowerup.com/review/nvidia-pci-express-resizable-bar-performance-test/27.html");

    public static CheckDefinition ResizableBar { get; } = new(
        Id: "gpu.resizable-bar",
        Name: "Resizable BAR",
        Area: Areas.GraphicsCard,
        Reads: "Whether the graphics card's driver has Resizable BAR on. AMD's and Intel's drivers say so; NVIDIA's gives the " +
               "size of the window the processor reaches the card's memory through.",
        RunsIn: CheckRunsIn.Service,
        Cost: new(
            "Frames in some games. Without it, the processor reaches the card's memory through a small window, commonly " +
            "256 MB, instead of all at once. NVIDIA turns it on only for games on its own list, and Intel says its Arc cards " +
            "need it for full performance. A measured number exists only for NVIDIA cards, so none is shown here."),
        Evidence:
            "AMD's driver (which calls it Smart Access Memory) and Intel's report whether it is on and whether this card and " +
            "PC can use it at all. NVIDIA's driver has no such switch to read: it reports the window's size, which covers all " +
            "of the card's memory when Resizable BAR is on and is about 256 MB when it is off. That rule waits for a check on " +
            "a real NVIDIA card, so until then NVIDIA cards say can't tell.",
        Sources:
        [
            new("Microsoft: Resizable BAR support", "https://learn.microsoft.com/en-us/windows-hardware/drivers/display/resizable-bar-support"),
            new("AMD: ADLX Smart Access Memory", "https://github.com/GPUOpen-LibrariesAndSDKs/ADLX/blob/main/SDK/Include/ISmartAccessMemory.h"),
            new("Intel: Graphics Control Library (PCI properties)", "https://github.com/intel/drivers.gpu.control-library/blob/master/include/igcl_api.h"),
            new("Intel: Resizable BAR on Intel Arc graphics", "https://www.intel.com/content/www/us/en/support/articles/000092416/graphics.html"),
            NvmlDeviceQueries,
        ],
        Fix: new(CheckFixKind.BiosGuide,
            "In the BIOS, turn on Above 4G Decoding and Re-Size BAR, and turn CSM off. The guide on the Overclocking page has " +
            "the steps for your board, and what to check in Windows first.",
            Button: "Open the BIOS guide",
            GuideId: BiosGuideIds.ResizableBar),
        Judge: JudgeResizableBar)
    {
        // A laptop's maker sets it in firmware its owner can't change, so the BIOS guide doesn't fit.
        Fits = new(DesktopsOnly: true),
    };

    /// <summary>What Resizable BAR can cost on an NVIDIA card: the one measured.</summary>
    private static readonly CheckCost NvidiaResizableBarCost = new(
        "NVIDIA turns it on only for games on its own list. In those, TechPowerUp measured 2–4% on average on RTX 30 " +
        "cards, about 20% in one game, and a small loss in one other. Other games don't use it.",
        "2–4%",
        TechPowerUpResizableBar);

    private static IEnumerable<CheckOutcome> JudgeResizableBar(CheckReading reading)
    {
        foreach (var card in reading.GraphicsCards)
        {
            var read = card.ResizableBarRead;
            CheckOutcome? outcome = card.ResizableBar switch
            {
                ResizableBarState.On => new(card.Id, CheckState.Ok, "Resizable BAR on",
                    $"{card.Name} reaches all of its memory at once.", read, "on"),
                ResizableBarState.Off => new(card.Id, CheckState.Found, "Resizable BAR is off",
                    $"{card.Name} can use it, but it's off. It's turned on in the BIOS.", read, "off"),
                ResizableBarState.Unknown => new(card.Id, CheckState.CantTell, "Can't tell whether Resizable BAR is on",
                    card.Vendor == GpuVendor.Nvidia
                        ? $"NVIDIA's driver has no switch for it, and judging it by {card.Name}'s memory window waits for a check on a real PC."
                        : $"{card.Name}'s driver didn't say.",
                    read, "unknown"),
                // A card or PC that can't use it is not a finding: there is nothing to turn on.
                _ => null,
            };
            if (outcome is not null)
                yield return card.Vendor == GpuVendor.Nvidia ? outcome with { Cost = NvidiaResizableBarCost } : outcome;
        }
    }

    private static readonly Source TechPowerUpPcieScaling = new(
        "TechPowerUp: RTX 5090 PCI Express scaling", "https://www.techpowerup.com/review/nvidia-geforce-rtx-5090-pci-express-scaling/33.html");

    public static CheckDefinition PcieSlot { get; } = new(
        Id: "gpu.pcie-slot",
        Name: "PCIe slot",
        Area: Areas.GraphicsCard,
        Reads: "The fastest PCIe link the graphics card supports, and the fastest the card and its slot reach together.",
        RunsIn: CheckRunsIn.Service,
        Cost: new(
            "Frames in games that send a lot to the graphics card, most at 1080p and 1440p: an older PCIe generation or fewer " +
            "lanes gives the card less bandwidth. How much depends on the card. Only an RTX 5090 was measured on every link, " +
            "so other cards show no number."),
        Evidence:
            "Both are the most the link can do, which the card's driver reports even at the desktop. The live link isn't " +
            "used: cards slow their link down while idle to save power and speed it up again in a game, so a link read at " +
            "the desktop often looks slow when nothing is wrong. NVIDIA's driver doesn't say how many lanes the card itself " +
            "has, so on NVIDIA a link narrower than 16 lanes says can't tell.",
        Sources:
        [
            TechPowerUpPcieScaling,
            NvmlDeviceQueries,
            new("Microsoft: PCI device properties (link speed and width)",
                "https://learn.microsoft.com/en-us/windows-hardware/drivers/ddi/ntddndis/ns-ntddndis-_ndis_pci_device_custom_properties"),
        ],
        Fix: new(CheckFixKind.BiosGuide,
            "Move the card to the top long slot, the one nearest the processor. If it's there already, the guide shows how to " +
            "set the slot's PCIe speed back to Auto in the BIOS. A riser cable, or an M.2 drive sharing the slot's lanes, can " +
            "hold it back too: the board's manual says which M.2 slots share them.",
            Button: "Open the BIOS guide",
            GuideId: BiosGuideIds.PcieSlot),
        Judge: JudgePcieSlots)
    {
        // A laptop's graphics are soldered to the board, with no slot to move.
        Fits = new(DesktopsOnly: true),
    };

    private static IEnumerable<CheckOutcome> JudgePcieSlots(CheckReading reading)
    {
        foreach (var card in reading.GraphicsCards)
        {
            if (card.CardBest is not { } best || card.WithSlotBest is not { } reached)
            {
                yield return new(card.Id, CheckState.CantTell, $"Can't tell {card.Name}'s PCIe link",
                    card.LinkUnknownBecause ?? "Its driver didn't report it.",
                    $"{card.Name}'s driver didn't report the fastest link it and its slot can reach.", "unknown");
                continue;
            }

            var read = $"{card.Name} supports up to {best.Label}{(best.Lanes is null ? " (its driver doesn't say how many lanes)" : "")}. " +
                       $"With this slot, the most it reaches is {reached.Label}. Both are the most the link can do, so idling doesn't change them.";
            var fingerprint = $"{best.Label}|{reached.Label}";
            var olderGeneration = reached.Generation < best.Generation;
            var fewerLanes = best.Lanes is { } cardLanes && reached.Lanes is { } slotLanes && slotLanes < cardLanes;
            // 16 lanes is the most any graphics card has, so it is enough even when the card's own count is unknown.
            var lanesKnownEnough = reached.Lanes >= 16 || (best.Lanes is { } own && reached.Lanes >= own);
            if (olderGeneration || fewerLanes)
                yield return new(card.Id, CheckState.Found, $"The slot holds the card back to {reached.Label}",
                    $"{card.Name} can do {best.Label}, but in this slot it reaches {reached.Label} at most.", read, fingerprint)
                {
                    Cost = MeasuredPcieCost(card, best, reached),
                };
            else if (!lanesKnownEnough)
                yield return new(card.Id, CheckState.CantTell, "Can't tell whether the slot holds the card back",
                    $"{card.Name} and its slot reach {reached.Label} together, and its driver doesn't say whether the card has more " +
                    "lanes. Most graphics cards have 16.", read, fingerprint);
            else
                yield return new(card.Id, CheckState.Ok, $"{reached.Label}, as fast as the card goes",
                    $"{card.Name} reaches its best link in this slot.", read, fingerprint);
        }
    }

    /// <summary>
    /// TechPowerUp's measured loss for an RTX 5090, the one card measured on every link, against its best link (PCIe
    /// 5.0 x16). Null for every other card and link, which then show no number.
    /// </summary>
    private static CheckCost? MeasuredPcieCost(GpuLinkReading card, PcieLink best, PcieLink reached)
    {
        if (!card.Name.Contains("RTX 5090", StringComparison.OrdinalIgnoreCase) || best is not { Generation: 5, Lanes: null or 16 })
            return null;
        (string Range, string Detail)? measured = (reached.Generation, reached.Lanes) switch
        {
            (4, 16) or (5, 8) => ("about 1%", "about 1% slower"),
            (3, 16) or (4, 8) => ("2–4%", "about 4% slower at 1080p and 1440p, and 2% at 4K"),
            (4, 4) => ("6–11%", "6–11% slower: this is a typical slot wired through the chipset"),
            (3, 4) => ("16–26%", "16–26% slower"),
            _ => null,
        };
        return measured is { } m
            ? new($"TechPowerUp measured an RTX 5090 on {reached.Label} against its best link, PCIe 5.0 x16: {m.Detail}.", m.Range, TechPowerUpPcieScaling)
            : null;
    }

    public static CheckDefinition Memory { get; } = new(
        Id: "memory.sticks",
        Name: "Memory",
        Area: Areas.Memory,
        Reads: "How many memory sticks are fitted, their sizes, and the board's names for the slots they're in.",
        RunsIn: CheckRunsIn.Service,
        Cost: new(
            "Frames in games that lean on memory: with one channel the processor gets half the memory bandwidth two give " +
            "it. How much that costs depends on the game. No number is shown until a full measured test has been read."),
        Evidence:
            "Read from the firmware's own list of memory sticks (SMBIOS), the list Windows shows too. One stick and the " +
            "sizes are certain. Which channel a slot is on comes only from the slot names the board maker wrote, and makers " +
            "write them differently, so two sticks sharing a channel is found only when both names say the same channel. " +
            "Otherwise the check says it can't tell.",
        Sources:
        [
            new("Microsoft: Win32_PhysicalMemory (DeviceLocator, BankLabel)",
                "https://learn.microsoft.com/en-us/windows/win32/cimwin32prov/win32-physicalmemory"),
            new("DMTF: SMBIOS reference specification (memory device, type 17)", "https://www.dmtf.org/standards/smbios"),
        ],
        Fix: new(CheckFixKind.Advice,
            "Fit a second stick that matches the first, or move the sticks to the two slots the board's manual names for two " +
            "sticks (often A2 and B2). Sticks of different sizes only run fully in two channels as a matching pair."),
        Judge: JudgeMemory)
    {
        // A laptop's memory is often soldered plus one slot, and some have one channel by design, which nobody can fix.
        Fits = new(DesktopsOnly: true),
    };

    private static IEnumerable<CheckOutcome> JudgeMemory(CheckReading reading)
    {
        if (reading.Memory is not { } sticks)
            yield break;
        if (sticks.Count == 0)
        {
            yield return new("sticks", CheckState.CantTell, "Can't tell which memory is fitted", "The firmware listed no memory sticks.",
                "The firmware's list of memory sticks (SMBIOS) was empty.", "none");
            yield break;
        }
        var read = $"The firmware lists {Sticks(sticks.Count)}: {string.Join("; ", sticks.Select(MemoryChannels.Describe))}.";
        if (sticks.Count == 1)
        {
            yield return new("sticks", CheckState.Found, "One memory stick",
                "Memory runs in single channel: the processor gets half the memory bandwidth two sticks would give it.", read, "1 stick");
            yield break;
        }

        var sizes = sticks.Select(stick => stick.SizeMb).Distinct().OrderDescending().ToList();
        var fingerprint = string.Join("+", sticks.Select(stick => stick.SizeMb).Order());
        if (sizes.Contains(0))
            yield return new("sticks", CheckState.CantTell, "Can't tell the memory sticks' sizes",
                "The firmware didn't give every stick's size, so the check can't tell whether they match.", read, fingerprint);
        else if (sizes.Count > 1)
            yield return new("sticks", CheckState.Found, "Memory sticks of different sizes",
                $"{string.Join(" and ", sizes.Select(MemoryChannels.Size))}: the part only the bigger stick covers runs in single channel.",
                read, fingerprint);
        else
            yield return new("sticks", CheckState.Ok, $"{Capitalised(Count(sticks.Count))} sticks, same size",
                $"{sticks.Count} × {MemoryChannels.Size(sizes[0])}.", read, fingerprint);

        // Only the slot names say which channel a slot is on; a stick whose names don't say leaves the channels unknown.
        var slots = $"The slot names are {string.Join(" and ", sticks.Select(MemoryChannels.SlotName).Select(name => name.Length == 0 ? "missing" : name))}.";
        var channels = sticks.Select(MemoryChannels.Of).ToList();
        var named = channels.OfType<string>().Distinct().ToList();
        var channelPrint = string.Join("|", channels.Select(channel => channel ?? "?"));
        if (channels.Contains(null))
            yield return new("channels", CheckState.CantTell, "Memory channels",
                $"{Capitalised(Count(sticks.Count))} sticks, but the board's slot names don't say which channel each is in. Your board manual names the right slots.",
                $"{read} {slots}", channelPrint);
        else if (named.Count == 1)
            yield return new("channels", CheckState.Found,
                sticks.Count == 2 ? "Both memory sticks share one channel" : $"All {sticks.Count} memory sticks share one channel",
                $"Their slot names all say {named[0]}, so memory runs in single channel.", $"{read} {slots}", channelPrint);
        else
            yield return new("channels", CheckState.Ok, $"Memory in {Count(named.Count)} channels",
                $"The slot names put the sticks in {string.Join(" and ", named)}.", $"{read} {slots}", channelPrint);
    }

    /// <summary>"two", "three", "4": small counts in words.</summary>
    private static string Count(int count) => count switch
    {
        2 => "two",
        3 => "three",
        _ => count.ToString(CultureInfo.InvariantCulture),
    };

    private static string Capitalised(string words) => words.Length == 0 ? words : char.ToUpperInvariant(words[0]) + words[1..];

    /// <summary>"one memory stick", "two memory sticks", "4 memory sticks".</summary>
    private static string Sticks(int count) => count switch
    {
        1 => "one memory stick",
        2 => "two memory sticks",
        _ => $"{count} memory sticks",
    };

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

    public static CheckDefinition WifiOrCable { get; } = new(
        Id: "network.wifi-or-cable",
        Name: "Wi-Fi or a cable",
        Area: Areas.Network,
        Reads: "Which network adapter carries internet traffic, and whether the PC has an Ethernet port, plugged in or not.",
        RunsIn: CheckRunsIn.Service,
        Cost: new(
            "Online games: Wi-Fi shares the air with every device nearby, so devices take turns and lost frames are sent again, " +
            "which adds uneven delay (lag spikes) and loss. A cable has none of this. No measured range fits every home, so no " +
            "number is shown."),
        Evidence:
            "Read from Windows' list of network adapters: the one Windows sends internet traffic through, and any physical " +
            "Ethernet port. Virtual adapters that also call themselves Ethernet (Hyper-V, VPNs, Docker, Bluetooth) don't " +
            "count, and nothing asks Windows for Wi-Fi details that need location permission. Riot's connection guide puts a " +
            "cable among the first steps, and RTINGS measured that Wi-Fi adds latency and variation a gaming router doesn't " +
            "remove (measured tests, not peer-reviewed). A good Wi-Fi 6 or 7 setup can still be fine.",
        Sources:
        [
            new("Riot Games: Troubleshoot your PC's connection", "https://support.riotgames.com/en-us/riot/performance/troubleshoot-pc-connection"),
            new("RTINGS: Wireless latency", "https://www.rtings.com/router/learn/research/wireless-latency"),
            new("Microsoft: MIB_IF_ROW2", "https://learn.microsoft.com/en-us/windows/win32/api/netioapi/ns-netioapi-mib_if_row2"),
        ],
        Fix: new(CheckFixKind.Advice,
            "If you play online, plug a network cable from this PC's Ethernet port into your router: Windows switches to " +
            "the cable by itself. If you play on Wi-Fi on purpose, press This is on purpose."),
        Judge: JudgeWifiOrCable);

    private static IEnumerable<CheckOutcome> JudgeWifiOrCable(CheckReading reading)
    {
        if (reading.NetworkAdapters is not { } adapters)
            yield break;
        var ports = adapters.Where(a => a is { Physical: true, Medium: Connection.NetworkMedium.Ethernet }).ToList();
        var route = adapters.FirstOrDefault(a => a.CarriesInternet);
        // Behind a VPN or a virtual switch, internet traffic leaves through a virtual adapter that runs over a physical
        // one: the connected one, a cable before Wi-Fi. Wi-Fi is Wi-Fi whatever its flags say.
        var link = route is { Physical: true } or { Medium: Connection.NetworkMedium.WiFi } ? route
            : route is null ? null
            : adapters.Where(a => a is { Physical: true, Connected: true }).OrderBy(a => a.Medium == Connection.NetworkMedium.Ethernet ? 0 : 1).FirstOrDefault();
        var through = route is null ? "" : link is null || link == route
            ? $"Internet traffic leaves through {route.Name}{Kind(route)}."
            : $"Internet traffic leaves through {route.Name}, which runs over {link.Name}{Kind(link)}.";
        var portWords = ports.Count == 0
            ? "This PC has no Ethernet port."
            : string.Join(" ", ports.Select(p => $"{p.Name} is an Ethernet port, {(p.Connected ? "plugged in" : "not plugged in")}."));
        var read = $"{through} {portWords}".Trim();

        if (route is null)
            yield return new("", CheckState.CantTell, "Can't tell how this PC connects",
                "No network adapter carries internet traffic now, so the PC seems to be offline.", read, "offline");
        else if (link?.Medium == Connection.NetworkMedium.Ethernet)
            yield return new("", CheckState.Ok, "Playing on Ethernet", "A cable: the steadiest way to connect for online games.", read, "ok");
        else if (link?.Medium != Connection.NetworkMedium.WiFi)
            yield return new("", CheckState.CantTell, "Can't tell whether this PC is on Wi-Fi or a cable",
                $"Internet traffic goes through {route.Name}, and Windows doesn't say what it runs over.", read, "unknown");
        else if (ports.Count == 0)
            yield return new("", CheckState.Ok, "On Wi-Fi, with no Ethernet port", "This PC has no Ethernet port, so Wi-Fi is the way it connects.", read, "ok");
        else
            // Holds while the same ports are there, plugged in or not.
            yield return new("", CheckState.Found, "This PC plays on Wi-Fi but has an Ethernet port",
                "A cable to the router gives steadier ping than Wi-Fi in online games.", read,
                $"wifi|{string.Join("|", ports.Select(p => p.Name).Order(StringComparer.Ordinal))}");
    }

    private static string Kind(Connection.NetworkAdapterReading adapter) => adapter.Medium switch
    {
        Connection.NetworkMedium.WiFi => ", a Wi-Fi adapter",
        Connection.NetworkMedium.Ethernet => ", an Ethernet port",
        _ => "",
    };

    /// <summary>The volume a folder is on: the one with the longest root the folder starts with.</summary>
    private static Volume? VolumeOf(IReadOnlyList<Volume> volumes, string folder) => volumes
        .Where(volume => folder.StartsWith(volume.Root, StringComparison.OrdinalIgnoreCase))
        .MaxBy(volume => volume.Root.Length);

    /// <summary>A refresh rate as Windows shows it: "60", "59.94".</summary>
    private static string Hz(double rate) => rate.ToString("0.##", CultureInfo.InvariantCulture);

    /// <summary>
    /// The checks, in page order. Declared last: static members start in the order they are written. The checks that
    /// run during a game live in <see cref="PlayChecks"/>.
    /// </summary>
    public static CheckCatalogue Default { get; } = new(
    [
        RefreshRate, MonitorCable, VariableRefreshRate, ResizableBar, PcieSlot, PlayChecks.GpuThrottling, PlayChecks.IntegratedGpu, PlayChecks.PcieUnderLoad, PlayChecks.CpuThrottling, PlayChecks.BackgroundCpu,
        Memory, PlayChecks.RunningOutOfMemory, GameOnHardDrive, FreeSpace, PowerPlanCap, PlayChecks.PowerSaving, WifiOrCable, PlayChecks.BigTransfers,
    ]);
}
