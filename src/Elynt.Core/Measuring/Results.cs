using System.Text.Json.Serialization;

namespace Elynt.Core.Measuring;

/// <summary>The Results page's list: every game with play sessions, newest played first, and the switch for all games.</summary>
/// <param name="MeasureEveryGame">The "Measure every game I play" switch. On by default.</param>
public sealed record ResultsList(bool MeasureEveryGame, IReadOnlyList<GameResult> Games);

/// <summary>
/// One game on the Results page: its name, how many play sessions it has, the newest of them, and its newest
/// before-and-after.
/// </summary>
/// <param name="Latest">Its newest play session, or null while its first one is still being played.</param>
public sealed record GameResult(string GameId, string Name, int Sessions, SessionView? Latest)
{
    /// <summary>The newest before-and-after since the last update, or null when there is none.</summary>
    public Comparison? Newest { get; init; }

    /// <summary>The update that started the game's comparison again, or null when none has.</summary>
    public StartedAgain? StartedAgain { get; init; }

    /// <summary>The game is running and being measured now: its row says "Playing now", and its report shows it live.</summary>
    public bool Playing { get; init; }
}

/// <summary>
/// One change on the Results page's By change tab and in its tweak's "On this PC": what it is, where it lives, and its
/// verdict in each game whose play compared it.
/// </summary>
/// <param name="ChangeId">Its Undo history entry, which "Undo this change" undoes.</param>
/// <param name="TweakId">What it changed, as the tweak lists and the Undo history have it.</param>
/// <param name="Name">What it is called, as the Undo history names it.</param>
/// <param name="Where">Where it lives: its page, and its group there ("Gaming · Graphics driver").</param>
/// <param name="Games">Its verdict in each game, the newest played first.</param>
public sealed record ChangeResult(Guid ChangeId, string TweakId, string Name, string Where, IReadOnlyList<ChangeInGame> Games)
{
    /// <summary>It is still in place and can be undone: the newest change to its tweak, and not a destructive one.</summary>
    public bool CanUndo { get; init; }
}

/// <summary>
/// A change's result in one game: the game's before-and-after that compared it, whose one verdict covers every change
/// made with it. It is never worked out for the change alone.
/// </summary>
/// <param name="StartedAgain">
/// An update that has started the game's comparison again since, so the verdict is from before it; null otherwise.
/// </param>
public sealed record ChangeInGame(string GameId, string Game, Comparison Comparison, StartedAgain? StartedAgain = null)
{
    /// <summary>How many other changes were made with it, which normal play can't tell apart from it.</summary>
    [JsonIgnore]
    public int OtherChanges => Comparison.Changes.Count - 1;
}

/// <summary>A play session as the window shows it: when, and its numbers or why it couldn't be measured.</summary>
/// <param name="Failure">Why it couldn't be measured, or null when it was.</param>
/// <param name="Totals">Its numbers over its measured minutes, or null when no minute was measured.</param>
/// <param name="FrameDetail">Its frame-by-frame detail is still kept (only a game's last 10 sessions keep it).</param>
public sealed record SessionView(
    Guid Id,
    DateTimeOffset StartedAt,
    DateTimeOffset EndedAt,
    string? Failure,
    SessionTotals? Totals,
    bool FrameDetail)
{
    /// <summary>Its connection check as it stood when the game closed, or null when the game talked to no server.</summary>
    public Connection.ConnectionCheck? Connection { get; init; }
}

/// <summary>A game's report in the detail pane: its play sessions, its last measured one in full, and its switch.</summary>
/// <param name="Measured">The game's own measuring switch.</param>
/// <param name="MeasureEveryGame">The switch for every game, which must be on too for the game to be measured.</param>
/// <param name="Sessions">Newest first.</param>
public sealed record GameReport(string GameId, string Name, bool Measured, bool MeasureEveryGame, IReadOnlyList<SessionView> Sessions)
{
    /// <summary>The newest session with measured minutes, in full, or null when none has any.</summary>
    public SessionDetail? LastMeasured { get; init; }

    /// <summary>Every before-and-after, newest first: one per group of changes made between two play sessions.</summary>
    public IReadOnlyList<Comparison> Comparisons { get; init; } = [];

    /// <summary>The update that started the game's comparison again, or null when none has.</summary>
    public StartedAgain? StartedAgain { get; init; }

    /// <summary>
    /// Changes on in the newest play session with no before-and-after: made before the game was first measured, or
    /// with an update. Only an on-off test or a spot test can check them.
    /// </summary>
    public IReadOnlyList<ComparedChange> WithoutBefore { get; init; } = [];

    /// <summary>The newest before-and-after since the last update, the one the report leads with, or null when there is none.</summary>
    [JsonIgnore]
    public Comparison? Newest => Comparisons.FirstOrDefault(c => StartedAgain is null || c.ChangedBy > StartedAgain.At);
}

/// <summary>A measured session's minutes and, while its frame detail is kept, its frame times for the chart.</summary>
public sealed record SessionDetail(Guid SessionId, IReadOnlyList<PlayBlock> Minutes, FrameTimeChart? FrameTimes);

/// <summary>A session's frame times, thinned out for a chart that still shows every spike.</summary>
/// <param name="SlowestMs">The session's measured frames in order, cut into equal stretches: the slowest frame time of each.</param>
/// <param name="MedianMs">The median frame time over every measured frame.</param>
public sealed record FrameTimeChart(IReadOnlyList<double> SlowestMs, double MedianMs);

/// <summary>The answer to switching measuring, clearing a game's play sessions, or a live readout ending.</summary>
public sealed record MeasuringResult(bool Succeeded, string Message);

/// <summary>A game the account measures, as the session recorder needs it.</summary>
/// <param name="TrackPcLatency">Also read PC latency, which only games built with NVIDIA Reflex report.</param>
public sealed record MeasuredGame(string GameId, string Name, bool TrackPcLatency = false);
