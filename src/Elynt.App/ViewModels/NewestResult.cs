using System.Globalization;
using Elynt.Core.Measuring;

namespace Elynt.App.ViewModels;

/// <summary>The newest result for Home's card: the game, its verdict's pill and one line, with "Open Results".</summary>
/// <param name="Game">The game.</param>
/// <param name="Pill">Its verdict, as Results shows it.</param>
/// <param name="Line">One line on what changed: "1% lows 141 → 153 fps after 3 changes, over 23 play sessions. Average FPS about the same."</param>
/// <param name="Opens">The Results page, with the game selected.</param>
public sealed record NewestResult(string Game, VerdictPill Pill, string Line, PageTarget Opens)
{
    /// <summary>
    /// The newest settled verdict on the Results list (better, worse or no clear difference): the one of the game played
    /// last, since each play session can change it. Null while no game has one. "Not enough play yet" isn't news.
    /// </summary>
    public static NewestResult? Of(ResultsList results)
    {
        // The list comes newest played first.
        if (results.Games.FirstOrDefault(g => g.Newest is { Verdict: not Verdict.NotEnoughPlay }) is not { Newest: { } newest } game)
            return null;
        return new NewestResult(game.Name, VerdictPill.Of(newest.Verdict), LineOf(newest), new PageTarget(ResultsPageViewModel.Page, game.GameId));
    }

    /// <summary>
    /// What moved and by how much, after which changes and over how many play sessions, then how the other measure fared.
    /// </summary>
    private static string LineOf(Comparison comparison)
    {
        var changes = comparison.Changes.Count == 1 ? comparison.Changes[0].Name : $"{comparison.Changes.Count} changes";
        var over = $"after {changes}, over {comparison.Before.Sessions + comparison.After.Sessions} play sessions.";
        var measures = new[] { ("1% lows", comparison.P1Fps), ("Average FPS", comparison.AverageFps) };
        var moved = measures.Where(m => m.Item2?.Verdict is Verdict.Better or Verdict.Worse).ToList();
        if (moved.Count == 0)
            return $"No change bigger than the normal session-to-session spread {over}";
        var line = $"{string.Join(" and ", moved.Select(m => $"{m.Item1} {Fps(m.Item2!.Before)} → {Fps(m.Item2.After)} fps"))} {over}";
        foreach (var (name, range) in measures.Except(moved))
        {
            line += range?.Verdict == Verdict.NoClearDifference ? $" {name} about the same." : $" {name} not clear yet.";
        }
        return line;
    }

    private static string Fps(double fps) => fps.ToString("0", CultureInfo.CurrentCulture);
}
