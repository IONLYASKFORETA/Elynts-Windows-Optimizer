namespace Elynt.Core.Tweaks;

/// <summary>
/// Guidance the app can't apply itself, because Windows has no documented way to (Xbox mode), shown on its page only
/// on PCs it fits. It changes nothing, so it has no switch and no undo.
/// </summary>
/// <param name="Section">The page it shows on.</param>
/// <param name="Text">Plain words: what it is, who it helps and how to do it by hand.</param>
public sealed record Advice(string Id, string Section, string Title, string Text, IReadOnlyList<Source> Sources)
{
    /// <summary>The hardware, edition and build it fits; on any other PC it isn't shown at all.</summary>
    public Applicability Applicability { get; init; } = Applicability.Always;

    /// <summary>The advice as the window shows it.</summary>
    public AdviceView View => new(Id, Section, Title, Text, Sources);
}

/// <summary>A piece of advice as the window shows it, on a PC it fits.</summary>
public sealed record AdviceView(string Id, string Section, string Title, string Text, IReadOnlyList<Source> Sources);
