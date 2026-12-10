namespace Elynt.Core.Profiles;

/// <summary>
/// An on-off test running in a game's per-game profile: each time the profile starts, it switches one instant change
/// on in a random half of the game's play sessions, as a temporary change, and leaves it off in the rest, until both
/// sides have enough play for a verdict. Only the Engine's on-off test commands start, change or end it.
/// </summary>
/// <param name="Id">Tags the play sessions that count for this test.</param>
/// <param name="TweakId">The change under test.</param>
/// <param name="StartedAt">When the user started it.</param>
/// <param name="WasOn">
/// The user's own setting when it started: on means the user's change was undone for the test and is made again when
/// it ends.
/// </param>
public sealed record OnOffTest(Guid Id, string TweakId, DateTimeOffset StartedAt, bool WasOn)
{
    /// <summary>The draw for the profile's newest run, or null before its first.</summary>
    public OnOffDraw? Draw { get; init; }
}

/// <summary>
/// One run of a profile with an on-off test: whether the change was on, and when the profile started and stopped. A
/// play session counts for the test only when this run was in charge of it.
/// </summary>
/// <param name="On">The change was on for this run.</param>
/// <param name="At">When the profile started, as its game did.</param>
public sealed record OnOffDraw(bool On, DateTimeOffset At)
{
    /// <summary>When the profile was undone, or null while it runs (or when the service stopped mid-game).</summary>
    public DateTimeOffset? EndedAt { get; init; }

    /// <summary>
    /// This run was in charge of a play session: its profile started with the game, within the warm-up that is never
    /// measured, and lasted until the game closed. A session another game's profile was in charge of started long
    /// after the newest run, or after it ended.
    /// </summary>
    public bool Covers(DateTimeOffset sessionStarted, DateTimeOffset sessionEnded) =>
        (At - sessionStarted).Duration() <= Measuring.SessionCutter.WarmUp && (EndedAt is null || EndedAt >= sessionEnded);
}
