using Elynt.Core.Checks;
using Elynt.Core.Tweaks;
using Microsoft.Extensions.Logging;

namespace Elynt.Core;

/// <summary>PC checks: hidden performance losses on this PC, each with what it can cost and a fix.</summary>
public partial interface IEngine
{
    /// <summary>
    /// Runs every check that fits this PC and lists what each judged: found, OK, can't tell, or dismissed as on
    /// purpose. A check only reads; nothing is changed. Laptops skip the checks that don't fit them.
    /// </summary>
    /// <param name="desktop">What the window read of the desktop (the monitors), for the checks that need it.</param>
    PcChecksReport ListChecks(DesktopReadings desktop);

    /// <summary>
    /// "This is on purpose": hides a finding from the last list until its reading changes. For the whole PC, so every
    /// administrator account sees it hidden.
    /// </summary>
    CheckCommandResult DismissCheck(string key);

    /// <summary>Shows a dismissed finding again.</summary>
    CheckCommandResult ShowCheckAgain(string key);
}

public sealed partial class Engine
{
    private readonly IDismissalStore _dismissals = checkDismissals ?? new InMemoryDismissalStore();

    /// <summary>What the checks that run during a game found in the last game played on this PC.</summary>
    private readonly IPlayCheckStore _playChecks = playChecks ?? new InMemoryPlayCheckStore();

    // The last list's rows, each with the reading its dismissal would hold for. The monitors come from the window with
    // each list, so a dismissal is judged against the list the user was looking at.
    private IReadOnlyList<(CheckView View, string Fingerprint)> _checked = [];
    private DateTimeOffset _checkedAt = DateTimeOffset.MinValue;

    public PcChecksReport ListChecks(DesktopReadings desktop)
    {
        var reading = new CheckReading(system, desktop, ListGames,
            tweakId => catalogue.TryGet(tweakId, out var tweak) ? SafeDetect(tweak) : null, _playChecks.Load);
        var rows = new List<(CheckView, string)>();
        foreach (var check in CheckCatalogue.Default.Checks.Where(check => check.Fits.Fits(system.System)))
        {
            IReadOnlyList<CheckOutcome> outcomes;
            try
            {
                outcomes = [.. check.Judge(reading)];
            }
            catch (Exception ex)
            {
                // A check that fails its read says so, rather than guessing.
                _log.LogWarning(ex, "The {Check} check couldn't read this PC", check.Id);
                outcomes = [new("", CheckState.CantTell, check.Name, $"Can't tell: {ex.Message}", $"Couldn't read this: {ex.Message}", "")];
            }
            rows.AddRange(outcomes.Select(outcome => (View(check, outcome), outcome.Fingerprint)));
        }
        _checked = rows;
        _checkedAt = _clock.GetUtcNow();
        return ChecksReport();
    }

    public CheckCommandResult DismissCheck(string key)
    {
        var row = _checked.FirstOrDefault(row => row.View.Key == key);
        if (row.View is null)
            return new(false, "That check isn't on the list any more. Check again, then try once more. Nothing was hidden.", ChecksReport());
        if (row.View.State != CheckState.Found)
            return new(false, "Only a finding can be marked as on purpose. Nothing was hidden.", ChecksReport());

        _dismissals.Dismiss(key, row.Fingerprint);
        _log.LogInformation("Dismissed the finding {Check} as on purpose", key);
        return new(true, $"Hidden as on purpose: \"{row.View.Title}\" stays under Dismissed until the reading changes.", ChecksReport());
    }

    public CheckCommandResult ShowCheckAgain(string key)
    {
        if (!_dismissals.Load().ContainsKey(key))
            return new(false, "That finding isn't dismissed, so there is nothing to show again.", ChecksReport());

        _dismissals.ShowAgain(key);
        var title = _checked.FirstOrDefault(row => row.View.Key == key).View?.Title;
        return new(true, title is null ? "It shows again the next time it is found." : $"\"{title}\" shows again.", ChecksReport());
    }

    /// <summary>
    /// Judges what was read while a game ran, once it has closed, with each check that runs during a game and fits this
    /// PC, and keeps the results for the whole PC in place of the last game's. A check whose judging fails says it can't
    /// tell, rather than guessing.
    /// </summary>
    private PlayCheckResults JudgePlay(PlayReadings play)
    {
        var outcomes = new Dictionary<string, IReadOnlyList<CheckOutcome>>();
        foreach (var check in CheckCatalogue.Default.Checks.Where(check => check.JudgePlay is not null && check.Fits.Fits(system.System)))
        {
            try
            {
                outcomes[check.Id] = [.. check.JudgePlay!(play)];
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "The {Check} check couldn't judge {Game}", check.Id, play.Game);
                outcomes[check.Id] = [new("", CheckState.CantTell, check.Name, $"Can't tell: {ex.Message}", $"Couldn't judge this: {ex.Message}", "")];
            }
        }
        var results = new PlayCheckResults(play.Game, play.EndedAt, outcomes);
        _playChecks.Save(results);
        return results;
    }

    /// <summary>The last list's rows, with the findings dismissed at the reading they still have marked as dismissed.</summary>
    private PcChecksReport ChecksReport()
    {
        var dismissed = _dismissals.Load();
        return new([.. _checked.Select(row =>
                row.View.State == CheckState.Found && dismissed.TryGetValue(row.View.Key, out var at) && at == row.Fingerprint
                    ? row.View with { State = CheckState.Dismissed }
                    : row.View)],
            _checkedAt)
        {
            Tests = _testResults.Load(),
        };
    }

    private CheckView View(CheckDefinition check, CheckOutcome outcome)
    {
        // An outcome's own fixes are offered as far as they fit; with none that fits, the check's own fix stands.
        var fixes = outcome.Fixes?.Select(Offered).OfType<FixView>().ToList() ?? [];
        return new(
            outcome.Subject.Length == 0 ? check.Id : $"{check.Id}:{outcome.Subject}",
            check.Id,
            check.Name,
            check.Area,
            outcome.State,
            outcome.Title,
            outcome.Line,
            outcome.Reading,
            outcome.Cost ?? check.Cost,
            check.Evidence,
            check.Sources,
            fixes.FirstOrDefault() ?? FixOf(check.Fix))
        {
            Note = outcome.Note,
            MoreFixes = [.. fixes.Skip(1)],
        };
    }

    /// <summary>
    /// One of an outcome's own fixes as the window shows it, or null when it doesn't fit: a profile never closes or caps
    /// what it would refuse to save (anti-cheat, Windows itself, the launcher the game needs).
    /// </summary>
    private FixView? Offered(CheckFix fix)
    {
        if (fix.Kind is not (CheckFixKind.CloseInProfile or CheckFixKind.CapUploadsInProfile))
            return FixOf(fix);
        if (fix is not { App: { } app, Game: { } game })
            return null;
        // Only the program is judged, so any speed above 0 stands in for the one the user picks.
        var profile = fix.Kind == CheckFixKind.CloseInProfile
            ? new Profiles.GameProfile(game) { AppsToClose = [app] }
            : new Profiles.GameProfile(game) { UploadCap = new Profiles.UploadCap(app, 1_000_000) };
        return WhyNotInProfile(profile) is null ? new(fix.Kind, fix.HowTo, fix.Button, null, null) { App = app, Game = game } : null;
    }

    /// <summary>
    /// A check's fix as the window shows it: a tweak's fix opens its row, and only while its page lists it; a BIOS
    /// guide's opens Overclocking with the guide unfolded.
    /// </summary>
    private FixView FixOf(CheckFix fix) => fix.Kind switch
    {
        CheckFixKind.Tweak when fix.TweakId is { } id && catalogue.TryGet(id, out var tweak) && IsListed(tweak) =>
            new(fix.Kind, fix.HowTo, fix.Button ?? $"Open in {tweak.Section}", id, tweak.Section),
        CheckFixKind.Tweak => new(CheckFixKind.Advice, fix.HowTo, null, null, null),
        CheckFixKind.Cleanup => new(fix.Kind, fix.HowTo, fix.Button ?? "Clean up", null, Sections.Cleanup),
        CheckFixKind.BiosGuide => new(fix.Kind, fix.HowTo, fix.Button ?? "Open the BIOS guide", null, Sections.Overclocking) { GuideId = fix.GuideId },
        _ => new(fix.Kind, fix.HowTo, fix.Button, null, null),
    };
}
