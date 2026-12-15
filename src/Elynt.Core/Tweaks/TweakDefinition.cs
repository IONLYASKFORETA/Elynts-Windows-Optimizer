using Elynt.Core.Journal;

namespace Elynt.Core.Tweaks;

public enum EvidenceTier
{
    Proven,
    Situational,
    PossiblePlacebo,
}

/// <summary>Something a signed-in session must do after the change so it takes effect without signing out.</summary>
public enum SessionRefresh
{
    None,
    /// <summary>Re-read the mouse settings (SystemParametersInfo SPI_SETMOUSE).</summary>
    MouseSettings,
    /// <summary>Re-read the Sticky Keys and Filter Keys settings (SPI_SETSTICKYKEYS, SPI_SETFILTERKEYS).</summary>
    AccessibilityShortcuts,
}

public sealed record Source(string Title, string Url);

/// <summary>One described change to Windows that the app can apply and undo.</summary>
/// <param name="WhatItDoes">Plain words for the detail pane.</param>
/// <param name="Evidence">Why the tweak is worth having, and how sure we are.</param>
/// <param name="Undo">What switching it off puts back.</param>
public sealed record TweakDefinition(
    string Id,
    string Section,
    string Name,
    string WhatItDoes,
    string Evidence,
    IReadOnlyList<Source> Sources,
    EvidenceTier Tier,
    string Undo,
    IReadOnlyList<TweakStep> Steps,
    SessionRefresh Refresh = SessionRefresh.None)
{
    /// <summary>
    /// One plain sentence shown under the name on the tweak's row, so the row says what it does without being
    /// selected. Every catalogue tweak has one (a catalogue test checks).
    /// </summary>
    public string? Summary { get; init; }

    /// <summary>
    /// The header the tweak's row sits under on its page (e.g. "Telemetry" on Debloat &amp; Privacy), or null for the
    /// page's ungrouped rows. Groups show in the order the catalogue first lists them.
    /// </summary>
    public string? Group { get; init; }

    /// <summary>What undo can and cannot do. Destructive tweaks need an explicit confirmation to apply.</summary>
    public Reversibility Reversibility { get; init; } = Reversibility.Reversible;

    /// <summary>For a destructive tweak: what cannot be undone, spelled out in the confirmation.</summary>
    public string? DestructiveWarning { get; init; }

    /// <summary>
    /// Something the user must read and confirm before this tweak is applied, even though undo can put it back
    /// (e.g. OneDrive's cloud-only files). The Engine refuses to apply without that confirmation.
    /// </summary>
    public string? ApplyWarning { get; init; }

    /// <summary>
    /// For a tweak that asks first (destructive, or with an <see cref="ApplyWarning"/>): the words on the button that
    /// goes ahead, naming what it does ("Remove apps"), as Windows asks of a dialog. Every catalogue tweak that asks first
    /// has them (a catalogue test checks).
    /// </summary>
    public string? ConfirmButton { get; init; }

    public RiskFlags Risks { get; init; } = RiskFlags.None;

    /// <summary>What the tweak is for when it isn't speed (a picture setting, a fix), shown as a label.</summary>
    public TweakPurpose Purpose { get; init; } = TweakPurpose.Speed;

    /// <summary>When the change reaches games, where that isn't straight away (a graphics driver setting), shown as a label.</summary>
    public TakesEffect TakesEffect { get; init; } = TakesEffect.Usual;

    /// <summary>
    /// For a driver setting: the GPU vendor whose graphics driver holds it. Its row sits under "Graphics driver" with
    /// that vendor's GPU named, one group per vendor, and it shows only on PCs where that driver's settings can be read.
    /// </summary>
    public Drivers.GpuVendor? DriverVendor { get; init; }

    /// <summary>Anti-cheats that object to this tweak. The app warns and never blocks.</summary>
    public IReadOnlyList<AntiCheatConflict> AntiCheat { get; init; } = [];

    /// <summary>The hardware, edition and build this tweak fits.</summary>
    public Applicability Applicability { get; init; } = Applicability.Always;

    /// <summary>
    /// The app whose own settings the tweak changes (OneDrive's bandwidth caps). On a PC without that app installed the
    /// tweak doesn't apply, and with <see cref="Applicability.Hide"/> it isn't listed at all.
    /// </summary>
    public Apps.RemovableApp? ForApp { get; init; }

    /// <summary>Warnings that only show on PCs with particular hardware, e.g. dual-CCD X3D CPUs.</summary>
    public IReadOnlyList<HardwareNote> HardwareNotes { get; init; } = [];

    /// <summary>
    /// Takes effect immediately with no reboot and no signed-in session step, so a per-game profile may apply and
    /// undo it. Never true for reboot-needing, destructive or Security tweaks.
    /// </summary>
    public bool ProfileEligible { get; init; }

    /// <summary>
    /// Ends on its own after a while (the 35-day update pause). Drift never reports or re-applies it once it ran out,
    /// so a bounded change can't be renewed forever.
    /// </summary>
    public bool Expires { get; init; }

    /// <summary>A per-game choice listed before a game is picked (see <see cref="PerGameTweak"/>). It can't be applied itself.</summary>
    public bool PerGame { get; init; }

    /// <summary>
    /// A transient, on-the-PC condition that must be cleared by hand before the tweak can be applied (e.g. Microsoft
    /// Defender's Tamper Protection being on), with a plain-language guide. The Engine refuses while it is blocking.
    /// </summary>
    public IApplyGuard? Guard { get; init; }
}

/// <summary>
/// One declarative piece of a tweak. Behaviour comes from shared step types (registry value today;
/// services, tasks, BCD and the rest later), not per-tweak code.
/// </summary>
public abstract record TweakStep
{
    /// <summary>What this step changes, checked against <see cref="HardRules"/> before anything runs.</summary>
    public abstract ChangeTarget Target { get; }

    /// <summary>The exact change, as shown in the detail pane.</summary>
    public abstract string DescribeChange();

    /// <summary>
    /// The whole store this step changes, backed up before the first change of its kind; null when the journal
    /// alone is enough (registry values).
    /// </summary>
    public virtual Safety.BackupStore? Store => null;

    /// <summary>
    /// Why this PC doesn't have what the step changes (e.g. a Windows feature only some PCs ship), or null when it
    /// does. Checked as well as the tweak's <see cref="Applicability"/>.
    /// </summary>
    public virtual string? WhyNotHere(SystemAdapters system) => null;

    /// <summary>Whether the system is already in this step's desired state.</summary>
    public abstract bool IsApplied(SystemAdapters system);

    /// <summary>Reads the exact prior state, before anything is changed.</summary>
    public abstract StepRecord Capture(SystemAdapters system);

    public abstract void Apply(SystemAdapters system);
}
