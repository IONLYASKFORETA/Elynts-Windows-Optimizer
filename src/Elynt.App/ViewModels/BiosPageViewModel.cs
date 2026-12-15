using Elynt.Core.Bios;
using Elynt.Core.Tweaks;

namespace Elynt.App.ViewModels;

/// <summary>The Overclocking section's BIOS page: readouts, guides and stability tools, ready to bind.</summary>
public sealed class BiosPageViewModel(BiosReport report)
{
    public string Hardware { get; } = report.Hardware;

    public IReadOnlyList<ReadoutItem> Readouts { get; } = report.Readouts.Select(r => new ReadoutItem(r.Name, StateText(r.State), r.Detail)).ToList();

    public IReadOnlyList<GuideItem> Guides { get; } = report.Guides
        .Select(g => new GuideItem(g.Id, g.Title, g.Summary, g.Steps.Select((s, i) => $"{i + 1}. {s}").ToList(), g.Sources))
        .ToList();

    public IReadOnlyList<StabilityTool> StabilityTools { get; } = report.StabilityTools;

    /// <summary>
    /// Folds a guide open, as a PC check's "Open the BIOS guide" does. Returns it, or null when this PC's guides don't
    /// include it, which leaves every guide as it was.
    /// </summary>
    public GuideItem? Unfold(string guideId)
    {
        var guide = Guides.FirstOrDefault(g => g.Id == guideId);
        if (guide is not null)
            guide.IsExpanded = true;
        return guide;
    }

    private static string StateText(ReadoutState state) => state switch
    {
        ReadoutState.On => "On",
        ReadoutState.Off => "Off",
        ReadoutState.NotApplicable => "Not on this PC",
        _ => "Can't tell",
    };

    public sealed record ReadoutItem(string Name, string State, string Detail);

    /// <summary>One guide, folded until the user or a PC check's fix opens it.</summary>
    public sealed class GuideItem(string id, string title, string summary, IReadOnlyList<string> steps, IReadOnlyList<Source> sources)
        : ObservableObject
    {
        private bool _isExpanded;

        public string Id { get; } = id;

        public string Title { get; } = title;

        public string Summary { get; } = summary;

        public IReadOnlyList<string> Steps { get; } = steps;

        public IReadOnlyList<Source> Sources { get; } = sources;

        /// <summary>Folded open on the page.</summary>
        public bool IsExpanded
        {
            get => _isExpanded;
            set => Set(ref _isExpanded, value);
        }
    }
}
