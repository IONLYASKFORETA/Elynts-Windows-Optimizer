using Elynt.Core;
using Elynt.Core.Drivers;
using Elynt.Core.Tweaks;

namespace Elynt.App.ViewModels;

/// <summary>What a Worth a look item is about, which sets its icon.</summary>
public enum WorthALookKind
{
    /// <summary>A hidden performance loss a PC check found.</summary>
    Finding,

    /// <summary>A proven tweak that fits this PC and is off.</summary>
    Tweak,

    /// <summary>A check the app hasn't run yet (drivers, cleanup, a PC checks test).</summary>
    NotRun,
}

/// <summary>What an item's button starts once its page is open, as the page's own button would.</summary>
public enum WorthALookStart
{
    Nothing,
    DriverCheck,
    CleanupScan,
}

/// <summary>One item of Home's Worth a look list: what it is, one line on why, and the one button that opens its page.</summary>
/// <param name="Opens">The page the button opens, with the item's row selected.</param>
/// <param name="Starts">What the button starts on that page.</param>
public sealed record WorthALookItem(
    WorthALookKind Kind, string Title, string Line, string Button, PageTarget Opens, WorthALookStart Starts = WorthALookStart.Nothing);

/// <summary>Home's Worth a look list as it shows.</summary>
/// <param name="Items">What shows: findings, the first few tweaks, then the checks not yet run.</param>
/// <param name="MoreTweaks">The other tweaks, in a fold under the list, so a new PC's long list doesn't hide the rest of Home.</param>
public sealed record WorthALookList(IReadOnlyList<WorthALookItem> Items, IReadOnlyList<WorthALookItem> MoreTweaks)
{
    public static WorthALookList Empty { get; } = new([], []);

    public bool HasItems => Items.Count > 0;

    /// <summary>Nothing to suggest, which Home says in words.</summary>
    public bool IsEmpty => !HasItems;

    public bool HasMoreTweaks => MoreTweaks.Count > 0;
}

/// <summary>
/// Home's Worth a look list: what is worth doing next on this PC. It is a list and never a score or a count of
/// problems (the never-list), and it is built from what the window already has, with no extra read of the PC.
/// </summary>
public static class WorthALook
{
    /// <summary>How many tweaks show before the rest go in the fold.</summary>
    public const int TweaksShown = 3;

    /// <param name="tweaks">Every tweak as the window last loaded it.</param>
    /// <param name="driversNotChecked">The Drivers page has a driver to check and none was checked since the window connected.</param>
    /// <param name="gpu">The PC's first graphics card, whose installed driver the drivers item names.</param>
    /// <param name="cleanupNotRun">No cleanup scan or clean since the window connected, and weekly cleaning is off.</param>
    /// <param name="findings">The PC checks' findings, listed first. None until the PC checks page fills them in.</param>
    /// <param name="testsNotRun">The PC checks' tests not yet run, listed last. None until the PC checks page fills them in.</param>
    public static WorthALookList Build(
        IEnumerable<TweakView> tweaks, bool driversNotChecked = false, InstalledGpu? gpu = null, bool cleanupNotRun = false,
        IEnumerable<WorthALookItem>? findings = null, IEnumerable<WorthALookItem>? testsNotRun = null)
    {
        var proven = tweaks
            .Where(WorthTurningOn)
            // Gaming's first: the sidebar's order, which is the order of what the app is for.
            .OrderBy(t => SidebarOrder(t.Section))
            .Select(t => new WorthALookItem(
                WorthALookKind.Tweak, t.Name, "A proven tweak that fits this PC and is off.", $"Open in {t.Section}",
                new PageTarget(t.Section, t.Id)))
            .ToList();
        var items = new List<WorthALookItem>(findings ?? []);
        items.AddRange(proven.Take(TweaksShown));
        if (driversNotChecked)
            items.Add(new(WorthALookKind.NotRun, "Drivers not checked yet", DriversLine(gpu), "Check drivers",
                new PageTarget(Sections.Drivers), WorthALookStart.DriverCheck));
        if (cleanupNotRun)
            items.Add(new(WorthALookKind.NotRun, "Cleanup not run yet",
                "A scan shows how much space caches and leftovers take. Nothing is deleted until you press Clean.", "Scan",
                new PageTarget(Sections.Cleanup), WorthALookStart.CleanupScan));
        items.AddRange(testsNotRun ?? []);
        return new(items, proven.Skip(TweaksShown).ToList());
    }

    private static int SidebarOrder(string section) => Sections.All.ToList().IndexOf(section) is var i and >= 0 ? i : int.MaxValue;

    private static string DriversLine(InstalledGpu? gpu) => gpu?.Vendor switch
    {
        GpuVendor.Nvidia => $"The newest NVIDIA driver may be newer than {gpu.DriverVersion}.",
        GpuVendor.Amd => $"The newest AMD driver may be newer than {gpu.DriverVersion}.",
        GpuVendor.Intel => $"The newest Intel driver may be newer than {gpu.DriverVersion}.",
        _ => "A newer graphics or chipset driver may be out.",
    };

    /// <summary>
    /// A proven tweak that fits this PC, is off and has a switch of its own that can be turned on now. One that can't be
    /// undone, lowers security or can stop Windows starting is never pushed from Home: its own page warns about it.
    /// </summary>
    private static bool WorthTurningOn(TweakView tweak) =>
        tweak is { Tier: EvidenceTier.Proven, Applicable: true, State: TweakState.Off, PerGame: false, Choice: null, Blocked: false } &&
        tweak.Reversibility != Reversibility.Destructive &&
        (tweak.Risks & (RiskFlags.SecurityRisk | RiskFlags.CanStopBoot)) == 0;
}
