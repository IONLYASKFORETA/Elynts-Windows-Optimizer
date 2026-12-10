using Elynt.Core.Tweaks;

namespace Elynt.Core.Checks;

/// <summary>Where one thing a check judged stands.</summary>
public enum CheckState
{
    /// <summary>A finding: a hidden performance loss on this PC.</summary>
    Found,
    /// <summary>The check couldn't read enough to say.</summary>
    CantTell,
    Ok,
    /// <summary>A finding the user said is on purpose, hidden until the reading changes.</summary>
    Dismissed,
}

/// <summary>
/// Where a check's read runs. Reads that need the user's desktop (displays, Raw Input, the user's registry) run in the
/// window or the service's user-session helper; everything else runs in the service. Fixes always go through the Engine.
/// </summary>
public enum CheckRunsIn
{
    /// <summary>The window, or the service's user-session helper: the reading comes with the request.</summary>
    Window,
    Service,
    /// <summary>
    /// The service, while a game runs: it samples beside the game's play session and judges after the game closes, so
    /// nothing shows mid-game. The page shows what the last game found.
    /// </summary>
    DuringAGame,
}

/// <summary>What a finding's fix is.</summary>
public enum CheckFixKind
{
    /// <summary>Plain advice, with nothing for the app to open.</summary>
    Advice,
    /// <summary>A tweak (or a pick-one option), opened on its page so the user turns it on there.</summary>
    Tweak,
    /// <summary>The Cleanup page, with a scan started.</summary>
    Cleanup,
    /// <summary>Windows' advanced display settings.</summary>
    DisplaySettings,
    /// <summary>A BIOS guide, opened on the Overclocking page.</summary>
    BiosGuide,
    /// <summary>
    /// A program added to a game's profile, to close while the game runs: the game's profile opens in the editor with
    /// it on the list, for the user to save.
    /// </summary>
    CloseInProfile,
    /// <summary>
    /// A program's uploads capped in a game's profile while the game runs: the game's profile opens in the editor with
    /// the cap on it, for the user to save.
    /// </summary>
    CapUploadsInProfile,
}

/// <summary>
/// What a finding can cost: what it affects, in words, and a number only where a measured test exists, as a range
/// with its source.
/// </summary>
/// <param name="MeasuredRange">e.g. "2–4%", only with <paramref name="Source"/>.</param>
public sealed record CheckCost(string Affects, string? MeasuredRange = null, Source? Source = null);

/// <summary>The fix a check offers for its finding.</summary>
/// <param name="HowTo">How to fix it, in words.</param>
/// <param name="Button">The fix button's words (on the row and in the detail pane), or null for advice alone.</param>
/// <param name="TweakId">For a tweak fix: the tweak, or the pick-one option, the button opens.</param>
/// <param name="GuideId">For a BIOS guide fix: the guide the button opens.</param>
public sealed record CheckFix(CheckFixKind Kind, string HowTo, string? Button = null, string? TweakId = null, string? GuideId = null)
{
    /// <summary>For a fix in a game's profile: the program to close or cap, by its .exe.</summary>
    public string? App { get; init; }

    /// <summary>For a fix in a game's profile: the game's .exe, whose profile it goes in.</summary>
    public string? Game { get; init; }
}

/// <summary>Which PCs a check fits. A check that doesn't fit is skipped, so it lists nothing.</summary>
/// <param name="DesktopsOnly">Laptops skip it (a laptop's built-in screen is meant to be on its integrated graphics).</param>
/// <param name="RequiresAll">Hardware the PC must have, e.g. a monitor that can do variable refresh rate.</param>
public sealed record CheckFits(bool DesktopsOnly = false, HardwareTraits RequiresAll = HardwareTraits.None)
{
    public bool Fits(ISystemInfo system) =>
        !(DesktopsOnly && system.Hardware.HasFlag(HardwareTraits.Laptop)) && (system.Hardware & RequiresAll) == RequiresAll;
}

/// <summary>One thing a check judged: a monitor, a drive, or the whole PC.</summary>
/// <param name="Subject">What it is about (a monitor's id, a drive), or "" for the whole PC.</param>
/// <param name="Title">The row's name, worded for its state: "LG 27GL850 runs at 60 Hz", "Power plan not capped".</param>
/// <param name="Line">One line under the name: what it means.</param>
/// <param name="Reading">What the check read, for the detail pane.</param>
/// <param name="Fingerprint">The reading a dismissal holds for: when it changes, the finding shows again.</param>
public sealed record CheckOutcome(string Subject, CheckState State, string Title, string Line, string Reading, string Fingerprint)
{
    /// <summary>A soft note rather than a loss (a second monitor on the motherboard), shown with a quieter mark.</summary>
    public bool Note { get; init; }

    /// <summary>
    /// What this one thing can cost, where it differs from the check's own: a measured range that holds only for some
    /// hardware (a PCIe slot on the one card measured). Null for the check's own cost.
    /// </summary>
    public CheckCost? Cost { get; init; }

    /// <summary>
    /// A finding urgent enough for a tray note once the game closes (a missing power cable, heavy heat throttling).
    /// Only a check that runs during a game sets it.
    /// </summary>
    public bool Urgent { get; init; }

    /// <summary>
    /// This one thing's own fixes, best first, where they differ from the check's own (a big transfer's depend on the
    /// program). Only those that fit this PC are offered. Null for the check's own fix.
    /// </summary>
    public IReadOnlyList<CheckFix>? Fixes { get; init; }
}

/// <summary>A check's fix as the window shows it.</summary>
/// <param name="Button">The fix button's words, or null when there is nothing to press.</param>
/// <param name="TweakId">For a tweak fix, the tweak or pick-one option to open.</param>
/// <param name="Page">The page the button opens (the tweak's section, Cleanup, Overclocking), or null.</param>
public sealed record FixView(CheckFixKind Kind, string HowTo, string? Button, string? TweakId, string? Page)
{
    /// <summary>For a BIOS guide fix, the guide to unfold on the Overclocking page.</summary>
    public string? GuideId { get; init; }

    /// <summary>For a fix in a game's profile, the program to close or cap, by its .exe.</summary>
    public string? App { get; init; }

    /// <summary>For a fix in a game's profile, the game's .exe, whose profile opens.</summary>
    public string? Game { get; init; }
}

/// <summary>One row of the PC checks page: one thing a check judged, with what it read, its cost, evidence and fix.</summary>
/// <param name="Key">The row's id: the check's id, then the subject's when it has one.</param>
/// <param name="Name">The check's own name, e.g. "Refresh rate".</param>
/// <param name="Area">What part of the PC it is about: "Display", "Storage", "Power".</param>
/// <param name="Title">The row's name, worded for its state.</param>
/// <param name="Line">One line under the name.</param>
/// <param name="WhatItRead">What the check read on this PC.</param>
/// <param name="Evidence">Where the reading comes from and how far it can be trusted.</param>
public sealed record CheckView(
    string Key,
    string CheckId,
    string Name,
    string Area,
    CheckState State,
    string Title,
    string Line,
    string WhatItRead,
    CheckCost Cost,
    string Evidence,
    IReadOnlyList<Source> Sources,
    FixView Fix)
{
    /// <summary>A soft note rather than a loss, shown with a quieter mark.</summary>
    public bool Note { get; init; }

    /// <summary>
    /// Other fixes beside <see cref="Fix"/>, best first, each with its own button in the detail pane: a big transfer's
    /// program can be closed or capped in the game's profile, or capped on Gaming. Empty for one fix.
    /// </summary>
    public IReadOnlyList<FixView> MoreFixes { get; init; } = [];
}

/// <summary>Every check that fits this PC, each thing it judged a row, in the catalogue's order.</summary>
/// <param name="CheckedAt">When the checks last read the PC.</param>
public sealed record PcChecksReport(IReadOnlyList<CheckView> Checks, DateTimeOffset CheckedAt)
{
    public static PcChecksReport None { get; } = new([], DateTimeOffset.MinValue);

    /// <summary>The last result of each test the user starts on PC checks: null for a test not run yet.</summary>
    public TestResults Tests { get; init; } = TestResults.None;
}

/// <summary>The answer to "This is on purpose" or "Show again", with the checks as they now stand.</summary>
public sealed record CheckCommandResult(bool Succeeded, string Message, PcChecksReport Checks);
