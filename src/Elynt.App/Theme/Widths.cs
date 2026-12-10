namespace Elynt.App.Theme;

/// <summary>
/// The window's one width rule (docs/ui.md "Sizes"), so no page is a thin strip on a wide screen or a wall of text.
/// A page's rows, tables and cards stop at <see cref="Rows"/> and sit on the left (the <c>PageColumn</c> style in
/// Theme.xaml); body text wraps at <see cref="Reading"/> wherever it sits (<c>Text.Body</c> and <c>Text.Dim</c>).
/// Wide card pages (Home, Overclocking) use the room past <see cref="Rows"/> for a second column instead.
/// </summary>
public static class Widths
{
    /// <summary>Where a page's rows, tables and cards stop: a row's switch stays within reach of its name.</summary>
    public const double Rows = 1176;

    /// <summary>Where a line of reading text wraps (about 100 letters): notes, guides, explanations.</summary>
    public const double Reading = 760;
}
