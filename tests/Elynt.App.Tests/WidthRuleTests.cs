using System.Globalization;
using System.Text.RegularExpressions;

namespace Elynt.App.Tests;

/// <summary>
/// The window's one width rule (docs/ui.md "Sizes"), read from its XAML because WPF doesn't run here: every page the
/// window shows holds its rows to the shared widths in <c>Theme/Widths.cs</c> rather than to a number of its own, so no
/// page stretches its rows across a wide screen or stops at a width no other page uses. The screenshot tour's wide
/// shots show how it looks.
/// </summary>
public class WidthRuleTests
{
    /// <summary>
    /// Below this a MaxWidth belongs to a part of a row (a status beside a row's buttons); from it, it is the width of a
    /// page or a column, which comes from the shared widths.
    /// </summary>
    private const double PageSized = 600;

    private static readonly string App = Path.Combine(RepoRoot(), "src", "Elynt.App");

    [Fact]
    public void Every_page_the_window_shows_holds_its_rows_to_the_shared_widths()
    {
        var window = File.ReadAllText(Path.Combine(App, "MainWindow.xaml"));
        var pages = Regex.Matches(window, @"<pages:(\w+Page)\b").Select(m => m.Groups[1].Value).Distinct().ToList();

        var withoutTheRule = pages
            .Where(page => !UsesTheWidths(File.ReadAllText(Path.Combine(App, "Pages", page + ".xaml"))))
            .ToList();
        // The tweak pages have no file of their own: the window holds their notes and list in a page column itself.
        if (!window.Contains("{StaticResource PageColumn}"))
            withoutTheRule.Add("MainWindow (the tweak pages)");

        Assert.Contains("HomePage", pages);
        Assert.Contains("SettingsPage", pages);
        Assert.Empty(withoutTheRule);
    }

    [Fact]
    public void No_page_or_column_stops_at_a_width_of_its_own()
    {
        var theme = Path.Combine(App, "Theme") + Path.DirectorySeparatorChar;
        var ownWidths = Directory.EnumerateFiles(App, "*.xaml", SearchOption.AllDirectories)
            .Where(file => !file.StartsWith(theme, StringComparison.Ordinal) && !IsBuildOutput(file))
            .SelectMany(file => Regex.Matches(File.ReadAllText(file), @"\bMaxWidth=""(\d+(?:\.\d+)?)""")
                .Where(m => double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) >= PageSized)
                .Select(m => $"{Path.GetFileName(file)}: {m.Value}"))
            .ToList();

        Assert.Empty(ownWidths);
    }

    /// <summary>A page uses the rule through the page column style, or by sizing its own columns from the shared widths.</summary>
    private static bool UsesTheWidths(string xaml) =>
        xaml.Contains("{StaticResource PageColumn}") || xaml.Contains("{x:Static theme:Widths.");

    private static bool IsBuildOutput(string file) =>
        file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
        || file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}");

    /// <summary>The repository the tests were built from: the folder above the test's output that holds the solution.</summary>
    internal static string RepoRoot()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
        {
            if (File.Exists(Path.Combine(folder.FullName, "ElyntOptimizer.slnx")))
                return folder.FullName;
        }

        throw new InvalidOperationException($"No ElyntOptimizer.slnx above {AppContext.BaseDirectory}.");
    }
}
