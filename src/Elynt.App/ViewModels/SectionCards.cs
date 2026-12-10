using Elynt.Core.Cleanup;
using Elynt.Core.Overview;
using Elynt.Core.Tweaks;

namespace Elynt.App.ViewModels;

/// <summary>One of Home's section cards: the section, one useful line, and a meter when the section has switches.</summary>
/// <param name="Fraction">How much of the section is on, from 0 to 1, or null for a section of tools, which shows no meter.</param>
public sealed record SectionCard(string Section, string Line, double? Fraction)
{
    public bool HasMeter => Fraction is not null;

    /// <summary>The meter's value; 0 for a card with no meter, which doesn't show it.</summary>
    public double MeterValue => Fraction ?? 0;
}

/// <summary>
/// What Home knows about each section of tools, from what its page last loaded: nothing here reads the PC again.
/// A null means the page hasn't loaded it since the window connected.
/// </summary>
public sealed record ToolFacts
{
    /// <summary>How many of Windows' repair tools the Repair page lists; 0 before they load.</summary>
    public int RepairTools { get; init; }

    /// <summary>The repair tool running now, by name.</summary>
    public string? RepairRunning { get; init; }

    /// <summary>Installed apps with an update in winget, once the Apps page has read what is installed.</summary>
    public int? AppUpdates { get; init; }

    /// <summary>Startup items that are on, once the Startup &amp; Services page has read them.</summary>
    public int? StartupItemsOn { get; init; }

    /// <summary>GPUs that can be tuned from Windows.</summary>
    public int TunableGpus { get; init; }

    /// <summary>Every tunable GPU is on its default settings.</summary>
    public bool GpusAtDefaults { get; init; } = true;

    /// <summary>The CPU can be tuned from Windows (through PawnIO).</summary>
    public bool CpuTuning { get; init; }

    /// <summary>The Drivers page's state, or null when the service couldn't detect the GPUs.</summary>
    public DriverFacts? Drivers { get; init; }

    /// <summary>What the ticked categories of the last scan take, until they are cleaned.</summary>
    public long? BytesToClean { get; init; }

    /// <summary>What the last clean freed.</summary>
    public long? BytesFreed { get; init; }

    /// <summary>Weekly cleaning of the safe categories is on.</summary>
    public bool WeeklyCleanup { get; init; }
}

/// <summary>The Drivers page as Home sees it.</summary>
/// <param name="Problem">No driver could be found to check (no graphics card, or detection failed).</param>
/// <param name="Checked">A driver was looked up since the window connected.</param>
/// <param name="Updates">Drivers with a newer one at their last check.</param>
public sealed record DriverFacts(bool Problem, bool Checked, int Updates);

/// <summary>Home's section cards, in sidebar order, each with a useful line instead of an empty meter.</summary>
public static class SectionCards
{
    public static IReadOnlyList<SectionCard> Of(IEnumerable<SectionCount> counts, ToolFacts tools) =>
        counts.Select(count => ToolLine(count.Section, tools) is { } line
                ? new SectionCard(count.Section, line, null)
                : count.Total == 0
                    ? new SectionCard(count.Section, "No tweaks fit this PC", null)
                    : new SectionCard(count.Section, new TweakCount(count.On, count.Total).Text, (double)count.On / count.Total))
            .ToList();

    /// <summary>A section of tools' line, or null for a section of tweaks.</summary>
    private static string? ToolLine(string section, ToolFacts tools) => section switch
    {
        Sections.Repair => tools switch
        {
            { RepairRunning: { } running } => $"Running: {running}",
            { RepairTools: 0 } => "Windows' own repair tools",
            _ => Count(tools.RepairTools, "repair tool", "repair tools"),
        },
        Sections.Apps => tools.AppUpdates switch
        {
            null => "Install apps from a reviewed list",
            0 => "No app updates",
            var updates => Count(updates.Value, "app update", "app updates"),
        },
        Sections.StartupAndServices => tools.StartupItemsOn switch
        {
            null => "Choose what starts at sign-in",
            0 => "No startup items on",
            var on => Count(on.Value, "startup item on", "startup items on"),
        },
        Sections.Overclocking => tools switch
        {
            { TunableGpus: > 0, GpusAtDefaults: false } => "GPU tuned",
            { TunableGpus: 1 } => "GPU on default settings",
            { TunableGpus: > 1 } => "GPUs on default settings",
            { CpuTuning: true } => "CPU tuning available",
            _ => "Temperatures and BIOS guides",
        },
        Sections.Drivers => tools.Drivers switch
        {
            null or { Problem: true } => "No driver to check",
            { Checked: false } => "Not checked yet",
            { Updates: 0 } => "Up to date at the last check",
            { Updates: var updates } => updates == 1 ? "1 newer driver found" : $"{updates} newer drivers found",
        },
        // Cleanup has the hibernation file's switch too, but the card says what the page is mostly for.
        Sections.Cleanup => tools switch
        {
            { BytesFreed: { } freed } => $"Freed {CleanupSizes.Format(freed)}",
            { BytesToClean: { } found } => $"About {CleanupSizes.Format(found)} to clean",
            { WeeklyCleanup: true } => "Cleans the safe caches weekly",
            _ => "Not scanned yet",
        },
        _ => null,
    };

    private static string Count(int count, string one, string many) => count == 1 ? $"1 {one}" : $"{count} {many}";
}
