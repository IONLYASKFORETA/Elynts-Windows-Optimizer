namespace Elynt.Core.Tweaks;

/// <summary>What undo can and cannot do for a tweak.</summary>
public enum Reversibility
{
    /// <summary>Undo puts back the exact prior state from the journal.</summary>
    Reversible,
    /// <summary>Undo works, but has to download something again (e.g. reinstalling a removed app).</summary>
    NeedsDownload,
    /// <summary>Undo cannot put it back. Applying needs an explicit confirmation.</summary>
    Destructive,
}

/// <summary>
/// What a tweak is for, when it isn't speed. It shows as a label, so nobody takes a picture setting or a fix for a
/// speed tweak.
/// </summary>
public enum TweakPurpose
{
    /// <summary>Speed, smoothness or input: the usual case, shown with no label.</summary>
    Speed,
    /// <summary>Changes how games look, not how fast they run (Auto HDR).</summary>
    Picture,
    /// <summary>A fix for a problem some PCs have (flicker, black screens), not a speed tweak to try on every PC.</summary>
    Fix,
    /// <summary>Makes a laptop's battery last longer while games run, rather than making them faster (Endurance Gaming).</summary>
    Battery,
    /// <summary>Saves power and keeps the graphics card cooler and quieter, at some frame rate (Radeon Chill).</summary>
    PowerAndHeat,
}

/// <summary>
/// When a change reaches what it changes, where that isn't straight away (or after a restart, which
/// <see cref="RiskFlags.NeedsReboot"/> says). It shows as a label.
/// </summary>
public enum TakesEffect
{
    /// <summary>Straight away, or after a restart for a tweak that needs one: the usual case, shown with no label.</summary>
    Usual,
    /// <summary>A game picks it up the next time it starts, as the graphics driver reads its settings then.</summary>
    NextGameStart,
    /// <summary>OneDrive picks it up the next time it starts, as it reads its policies then (its bandwidth caps).</summary>
    OneDriveRestart,
}

/// <summary>Risks shown on every tweak they apply to. Anti-cheat conflicts are listed separately, by anti-cheat.</summary>
[Flags]
public enum RiskFlags
{
    None = 0,
    /// <summary>Lowers the PC's protection.</summary>
    SecurityRisk = 1,
    /// <summary>Only takes effect after a restart; shows "pending reboot" until then.</summary>
    NeedsReboot = 2,
    /// <summary>Can leave the PC unable to boot.</summary>
    CanStopBoot = 4,
}

/// <summary>Anti-cheats named in research/anti-cheat-requirements.md.</summary>
public enum AntiCheat
{
    Vanguard,
    FaceIt,
    EasyAntiCheat,
    BattlEye,
    Ricochet,
    Javelin,
}

/// <summary>How badly an anti-cheat objects, on the research matrix's scale. Warns, never blocks.</summary>
public enum AntiCheatSeverity
{
    /// <summary>The anti-cheat stops the other program or driver from loading; the game still runs.</summary>
    ToolBlocked,
    /// <summary>Removed from a session, no account penalty.</summary>
    Kick,
    /// <summary>The game runs with limited modes or matchmaking.</summary>
    Restricted,
    /// <summary>The anti-cheat refuses to start the game.</summary>
    WontLaunch,
}

/// <summary>One anti-cheat that objects to a tweak. Installed-game naming builds on this.</summary>
/// <param name="Detail">The error or rule the anti-cheat shows, e.g. "VAN: RESTRICTION: 5".</param>
public sealed record AntiCheatConflict(AntiCheat AntiCheat, AntiCheatSeverity Severity, string Detail);

/// <summary>Hardware facts a tweak can require. Detected by <see cref="ISystemInfo"/>.</summary>
[Flags]
public enum HardwareTraits
{
    None = 0,
    Laptop = 1 << 0,
    NvidiaGpu = 1 << 1,
    AmdGpu = 1 << 2,
    IntelGpu = 1 << 3,
    AmdCpu = 1 << 4,
    IntelCpu = 1 << 5,
    /// <summary>An AMD Ryzen X3D with two CCDs (7900X3D, 7950X3D, 9900X3D, 9950X3D): games rely on core parking.</summary>
    DualCcdX3dCpu = 1 << 6,
    /// <summary>A GPU that can run DLSS Frame Generation (NVIDIA RTX 40 or 50 series), which needs HAGS.</summary>
    FrameGenerationGpu = 1 << 7,
    /// <summary>A connected display that can do variable refresh rate (FreeSync, G-SYNC Compatible, HDMI VRR).</summary>
    VrrDisplay = 1 << 8,
    /// <summary>A connected display that can show HDR.</summary>
    HdrDisplay = 1 << 9,
    /// <summary>
    /// Two GPUs or more (a laptop's integrated and dedicated graphics, or two cards), so Windows chooses which one
    /// each game runs on.
    /// </summary>
    MultipleGpus = 1 << 10,
    /// <summary>A handheld gaming PC (ROG Ally, Legion Go, Steam Deck and the like). It has a battery, so it is a laptop too.</summary>
    Handheld = 1 << 11,
    /// <summary>16 GB of memory or less, where what runs beside a game matters most.</summary>
    LowMemory = 1 << 12,
    /// <summary>An Intel Core Ultra processor, whose built-in Arc graphics Intel Graphics Software can give more shared memory.</summary>
    CoreUltraCpu = 1 << 13,
    /// <summary>A Wi-Fi adapter, so the power plan's Wi-Fi power saving matters.</summary>
    WifiAdapter = 1 << 14,
}

/// <summary>A warning shown on a tweak only when this PC has all of <paramref name="When"/>.</summary>
public sealed record HardwareNote(HardwareTraits When, string Text);

/// <summary>Windows 11 editions, from the EditionID registry value.</summary>
public enum WindowsEdition
{
    Unknown,
    Home,
    Pro,
    Education,
    Enterprise,
}

/// <summary>When a tweak fits this PC. Everything left unset means "any".</summary>
/// <param name="MinBuild">Lowest Windows build (e.g. 26100) the tweak works on.</param>
/// <param name="MaxBuild">Highest Windows build the tweak works on.</param>
/// <param name="Editions">Editions the tweak works on; empty means all.</param>
/// <param name="RequiresAll">Hardware the PC must have, all of it.</param>
/// <param name="RequiresAny">Hardware the PC must have at least one of (e.g. any GPU vendor); None means no requirement.</param>
/// <param name="Hide">Hide the tweak instead of showing it as not applicable.</param>
public sealed record Applicability(
    int? MinBuild = null,
    int? MaxBuild = null,
    IReadOnlyList<WindowsEdition>? Editions = null,
    HardwareTraits RequiresAll = HardwareTraits.None,
    HardwareTraits RequiresAny = HardwareTraits.None,
    bool Hide = false)
{
    public static Applicability Always { get; } = new();

    /// <summary>Why the tweak does not fit this PC, or null when it does.</summary>
    public string? WhyNot(ISystemInfo system)
    {
        var build = system.BuildNumber;
        if (MinBuild is { } min && build < min)
            return $"Needs Windows build {min} or newer; this PC has {build}.";
        if (MaxBuild is { } max && build > max)
            return $"Not supported after Windows build {max}; this PC has {build}.";
        if (Editions is { Count: > 0 } editions && !editions.Contains(system.Edition))
            return $"Needs Windows 11 {string.Join(" or ", editions)}; this PC has {system.Edition}.";
        var missing = RequiresAll & ~system.Hardware;
        if (missing != HardwareTraits.None)
            return $"Needs hardware this PC doesn't have: {Describe(missing)}.";
        if (RequiresAny != HardwareTraits.None && (RequiresAny & system.Hardware) == HardwareTraits.None)
            return $"Needs one of: {Describe(RequiresAny)}.";
        return null;
    }

    private static string Describe(HardwareTraits traits) => string.Join(", ",
        Enum.GetValues<HardwareTraits>().Where(t => t != HardwareTraits.None && traits.HasFlag(t)).Select(t => t switch
        {
            HardwareTraits.Laptop => "a laptop",
            HardwareTraits.NvidiaGpu => "an NVIDIA GPU",
            HardwareTraits.AmdGpu => "an AMD GPU",
            HardwareTraits.IntelGpu => "an Intel GPU",
            HardwareTraits.AmdCpu => "an AMD CPU",
            HardwareTraits.IntelCpu => "an Intel CPU",
            HardwareTraits.DualCcdX3dCpu => "a dual-CCD Ryzen X3D CPU",
            HardwareTraits.FrameGenerationGpu => "an NVIDIA RTX 40 or 50 series GPU",
            HardwareTraits.VrrDisplay => "a display with variable refresh rate (FreeSync or G-SYNC)",
            HardwareTraits.HdrDisplay => "an HDR display",
            HardwareTraits.MultipleGpus => "two graphics chips or cards",
            HardwareTraits.Handheld => "a handheld gaming PC",
            HardwareTraits.LowMemory => "16 GB of memory or less",
            HardwareTraits.CoreUltraCpu => "an Intel Core Ultra CPU",
            HardwareTraits.WifiAdapter => "a Wi-Fi adapter",
            _ => t.ToString(),
        }));
}
