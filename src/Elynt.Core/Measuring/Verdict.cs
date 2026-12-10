namespace Elynt.Core.Measuring;

/// <summary>The four honest answers a before-and-after gives. Never a score.</summary>
public enum Verdict
{
    /// <summary>
    /// Too little play on one side (under 3 sessions or 20 compared minutes), or the range still reaches both past and
    /// inside the normal spread. The comparison says how much more play is needed.
    /// </summary>
    NotEnoughPlay,

    /// <summary>The whole range is inside the normal session-to-session spread.</summary>
    NoClearDifference,

    /// <summary>The whole range is above the normal spread.</summary>
    Better,

    /// <summary>The whole range is below the normal spread.</summary>
    Worse,
}

/// <summary>
/// A verdict in words: one wording for Results' pills, the tray notes, an on-off test's end note and the reasons that
/// say what moved.
/// </summary>
public static class VerdictWords
{
    /// <summary>"Better", "Worse", "No clear difference" or "Not enough play yet".</summary>
    public static string Of(Verdict verdict) => verdict switch
    {
        Verdict.Better => "Better",
        Verdict.Worse => "Worse",
        Verdict.NoClearDifference => "No clear difference",
        _ => "Not enough play yet",
    };

    /// <summary>
    /// "1% lows up, average FPS about the same": each measure's own verdict, those that moved first. A measure with no
    /// verdict yet is "not clear yet".
    /// </summary>
    /// <param name="lowerIsBetter">Better is down, as for This PC's times and counts; a game's FPS is better up.</param>
    internal static string Moved(IEnumerable<(string Name, Verdict? Verdict)> measures, bool lowerIsBetter = false)
    {
        var (better, worse) = lowerIsBetter ? ("down", "up") : ("up", "down");
        var reason = string.Join(", ", measures
            .OrderBy(m => m.Verdict is Verdict.Better or Verdict.Worse ? 0 : 1)
            .Select(m => m.Verdict switch
            {
                Verdict.Better => $"{m.Name} {better}",
                Verdict.Worse => $"{m.Name} {worse}",
                Verdict.NoClearDifference => $"{m.Name} about the same",
                _ => $"{m.Name} not clear yet",
            }));
        return char.ToUpperInvariant(reason[0]) + reason[1..];
    }
}

/// <summary>
/// A before-and-after in one game: the play sessions from the previous change up to a group of changes made between
/// two sessions, against the sessions after them up to the next change. Only minutes played under the same conditions
/// (game build, present mode, frame generation, frame cap and GPU-bound state) are compared.
/// </summary>
/// <param name="Verdict">
/// From average FPS and 1% lows: worse if either is worse, better if one is better and neither is worse, no clear
/// difference if both show none, otherwise not enough play yet.
/// </param>
/// <param name="Reason">Why, in one line: "1% lows up, average FPS about the same".</param>
/// <param name="Changes">
/// Every change made between the two sessions. One verdict covers them all, since normal play can't tell them apart.
/// </param>
/// <param name="ChangedBy">When the first play session after the changes started: they were made before it.</param>
/// <param name="Before">The play compared from before the changes.</param>
/// <param name="After">The play compared from after them.</param>
public sealed record Comparison(
    Verdict Verdict,
    string Reason,
    IReadOnlyList<ComparedChange> Changes,
    DateTimeOffset ChangedBy,
    ComparedPlay Before,
    ComparedPlay After)
{
    /// <summary>Average FPS, which decides the verdict with the 1% lows. Null until both sides have compared minutes.</summary>
    public MeasureRange? AverageFps { get; init; }

    /// <summary>1% lows, which decide the verdict with average FPS. Null until both sides have compared minutes.</summary>
    public MeasureRange? P1Fps { get; init; }

    /// <summary>Stutters a minute, shown beside the verdict. Null until both sides have compared minutes.</summary>
    public MeasureRange? Stutters { get; init; }

    /// <summary>Estimated input lag in ms, shown beside the verdict. Null unless both sides have minutes with clicks.</summary>
    public MeasureRange? InputLagMs { get; init; }

    /// <summary>The minutes compared were GPU-bound: the graphics card was the limit, so Windows tweaks can't raise FPS.</summary>
    public bool GpuBound { get; init; }

    /// <summary>
    /// The normal spread was measured on this PC, from an A/A split of the play before the changes. Otherwise it is
    /// 3% for average FPS and 5% for 1% lows, until there is enough play before them.
    /// </summary>
    public bool SpreadMeasured { get; init; }

    /// <summary>
    /// About how many more play sessions after the changes would settle a "not enough play yet", or null when the
    /// verdict is settled or more play can't settle it (too little play before the changes, or too close to call).
    /// </summary>
    public int? MoreSessions { get; init; }

    /// <summary>
    /// Beside a "Worse" verdict, when a clock fell after the changes over the compared minutes: what fell and what got
    /// hotter, as a sign the PC was throttling rather than the changes making the game slower. Null otherwise.
    /// </summary>
    public string? Throttling { get; init; }
}

/// <summary>One change in a before-and-after.</summary>
/// <param name="TweakId">The change's id as the Undo history has it, or null for an edit to the game's per-game profile.</param>
/// <param name="Name">What the change is called.</param>
/// <param name="Undone">The change was undone between the two sessions, rather than made.</param>
public sealed record ComparedChange(string? TweakId, string Name, bool Undone = false);

/// <summary>One side of a before-and-after: the play sessions with compared minutes, and those minutes.</summary>
public sealed record ComparedPlay(int Sessions, int Minutes);

/// <summary>
/// One measure before and after, in its own unit: each side's median minute and its likely (95%) range, the 95% range
/// of the difference (after minus before), and the normal spread a difference must clear.
/// </summary>
/// <param name="NoiseFloor">The normal spread, or null for stutters and input lag, which are shown and don't decide.</param>
/// <param name="Verdict">This measure's own verdict, or null for stutters and input lag.</param>
public sealed record MeasureRange(
    double Before,
    double BeforeLow,
    double BeforeHigh,
    double After,
    double AfterLow,
    double AfterHigh,
    double DifferenceLow,
    double DifferenceHigh,
    double? NoiseFloor = null,
    Verdict? Verdict = null);

/// <summary>
/// An update that started a game's comparison again: play from before it isn't compared with play after it.
/// </summary>
/// <param name="At">When the first play session after the update started.</param>
/// <param name="What">"Windows update to 26100.4946", "Graphics driver update to 595.02" or "Game update to 1.2.0.0", or several joined.</param>
public sealed record StartedAgain(DateTimeOffset At, string What);

/// <summary>
/// What a play session ran with, read when it is kept: the changes on in this account's Undo history, the game's
/// per-game profile and its tuning, and the versions whose update starts a comparison again.
/// </summary>
/// <param name="Changes">The changes on (temporary ones a per-game profile made aside), oldest first.</param>
/// <param name="Profile">The game's per-game profile, as a key that changes when the profile does; null when it has none.</param>
/// <param name="Tuning">The GPU and CPU tuning in that profile, as a key; null when it has none.</param>
/// <param name="OsBuild">The Windows build, or null when it couldn't be read.</param>
/// <param name="GpuDriver">The graphics driver version (each card's, comma-separated), or null when it couldn't be read.</param>
/// <param name="GameVersion">The game .exe's file version, or null when it couldn't be read.</param>
public sealed record SessionTags(
    IReadOnlyList<SessionChange> Changes,
    string? Profile,
    string? Tuning,
    string? OsBuild,
    string? GpuDriver,
    string? GameVersion)
{
    /// <summary>
    /// The on-off test running in the game when the session was played, or null when none was. Such a session is left
    /// out of before-and-after, since the change under test was on in some sessions and off in others.
    /// </summary>
    public OnOffTag? OnOff { get; init; }
}

/// <summary>A play session played while an on-off test ran in its game.</summary>
/// <param name="TestId">The test, as <see cref="Profiles.OnOffTest.Id"/> names it.</param>
/// <param name="TweakId">The change under test.</param>
/// <param name="On">
/// Whether the change was on, or null when the session doesn't count for the test: another game's profile was in
/// charge, so the test's profile never ran.
/// </param>
public sealed record OnOffTag(Guid TestId, string TweakId, bool? On);

/// <summary>A change that was on during a play session: its Undo history entry and what it changed.</summary>
public sealed record SessionChange(Guid Id, string TweakId);

/// <summary>Everything one game's play sessions say about the changes made between them.</summary>
/// <param name="Comparisons">Newest first: one per group of changes made between two play sessions.</param>
/// <param name="StartedAgain">The update that started the current comparison, or null when none has.</param>
/// <param name="WithoutBefore">
/// Changes on in the newest session with no before-and-after: made before the game was first measured, or with an
/// update. Only an on-off test or a spot test can check them.
/// </param>
internal sealed record GameComparisons(
    IReadOnlyList<Comparison> Comparisons,
    StartedAgain? StartedAgain,
    IReadOnlyList<ComparedChange> WithoutBefore)
{
    /// <summary>The newest before-and-after since the last update, or null when there is none.</summary>
    public Comparison? Newest => Comparisons.FirstOrDefault(c => StartedAgain is null || c.ChangedBy > StartedAgain.At);

    /// <summary>
    /// For each of <see cref="Comparisons"/>, in the same order, the Undo history's changes it compares as made (not
    /// undone, and not the per-game profile's edits), which Results by change lists it under.
    /// </summary>
    public IReadOnlyList<IReadOnlyList<SessionChange>> Made { get; init; } = [];
}
