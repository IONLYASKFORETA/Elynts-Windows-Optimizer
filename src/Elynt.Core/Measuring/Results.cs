using System.Text.Json.Serialization;

namespace Elynt.Core.Measuring;

/// <summary>The Results page's list: every game with play sessions, newest played first, and the switch for all games.</summary>
/// <param name="MeasureEveryGame">The "Measure every game I play" switch. On by default.</param>
public sealed record ResultsList(bool MeasureEveryGame, IReadOnlyList<GameResult> Games)
{
    /// <summary>The account's spot test that is running, in whichever game, or null: while there is one, the hotkey starts its runs.</summary>
    public SpotTest? SpotTest { get; init; }
}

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

    /// <summary>Its tweak is an instant change, so an on-off test in one of its games can check it alone.</summary>
    public bool CanTestOnOff { get; init; }
}

/// <summary>
/// An on-off test as the profile editor and Results show it: the change under test, how much play each side has, and
/// once it has ended, its verdict.
/// </summary>
/// <param name="ExePath">The game's .exe, which names its per-game profile.</param>
/// <param name="Game">The game's name.</param>
/// <param name="TweakId">The change under test.</param>
/// <param name="Name">What the change is called.</param>
/// <param name="Off">The play compared with the change off: sessions with compared minutes, and those minutes.</param>
/// <param name="On">The play compared with the change on.</param>
public sealed record OnOffTestView(
    Guid Id,
    string ExePath,
    string Game,
    string TweakId,
    string Name,
    DateTimeOffset StartedAt,
    ComparedPlay Off,
    ComparedPlay On)
{
    /// <summary>It is still running in the game's profile.</summary>
    public bool Running { get; init; }

    /// <summary>
    /// While it runs, about how many play sessions it needs in all, those so far included: each side needs 3 sessions
    /// and 20 compared minutes, and about half of the sessions land on each side.
    /// </summary>
    public int AboutSessions { get; init; }

    /// <summary>
    /// Once it has ended, its verdict by the before-and-after rules, with the change off as "before" and on as "after";
    /// null while it runs.
    /// </summary>
    public Comparison? Result { get; init; }

    /// <summary>The play sessions that count so far, on either side.</summary>
    [JsonIgnore]
    public int Sessions => Off.Sessions + On.Sessions;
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
    /// <summary>The .exe the game last ran as, which names its per-game profile and so where an on-off test runs.</summary>
    public string? ExePath { get; init; }

    /// <summary>How many other changes were made with it, which normal play can't tell apart from it.</summary>
    [JsonIgnore]
    public int OtherChanges => Comparison.Changes.Count - 1;
}

/// <summary>
/// A change on in a game's newest play session with no before-and-after: made before the game was first measured, or
/// with an update. Its report offers an on-off test for an instant one; the spot test can try any it can switch.
/// </summary>
/// <param name="TweakId">What it changed, as the tweak lists have it.</param>
/// <param name="Name">What it is called, as the Undo history names it.</param>
public sealed record ChangeWithoutBefore(string TweakId, string Name)
{
    /// <summary>Its tweak is an instant change undo can put back, so an on-off test in the game can check it alone.</summary>
    public bool CanTestOnOff { get; init; }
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

    /// <summary>
    /// The other programs that used the connection while it ran, the busiest first, each named in the report: "Microsoft
    /// OneDrive uploaded 1.2 GB during this match". Null when the PC's network events couldn't be read.
    /// </summary>
    public IReadOnlyList<Connection.ProgramTransfer>? Transfers { get; init; }

    /// <summary>
    /// Why it is left out of before-and-after, besides a failed capture: each in-game finding, or a spot test that was
    /// running. Empty for an ordinary session.
    /// </summary>
    public IReadOnlyList<string> Marks { get; init; } = [];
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
    public IReadOnlyList<ChangeWithoutBefore> WithoutBefore { get; init; } = [];

    /// <summary>The .exe the game last ran as, which names its per-game profile and so where an on-off test runs; null with no play session.</summary>
    public string? ExePath { get; init; }

    /// <summary>The game's on-off tests: the running one first, then those that have ended, the newest first.</summary>
    public IReadOnlyList<OnOffTestView> OnOffTests { get; init; } = [];

    /// <summary>The game's spot test: the one running, else the last one whose runs were all done, or null when there is none.</summary>
    public SpotTest? SpotTest { get; init; }

    /// <summary>The newest before-and-after since the last update, the one the report leads with, or null when there is none.</summary>
    [JsonIgnore]
    public Comparison? Newest => Comparisons.FirstOrDefault(c => StartedAgain is null || c.ChangedBy > StartedAgain.At);
}

/// <summary>A measured session's minutes and, while its frame detail is kept, its frame times for the chart.</summary>
public sealed record SessionDetail(Guid SessionId, IReadOnlyList<PlayBlock> Minutes, FrameTimeChart? FrameTimes)
{
    /// <summary>Each temperature and clock over the session's measured minutes, in the order the sensors were read.</summary>
    public IReadOnlyList<SensorRange> Sensors { get; init; } = [];
}

/// <summary>One temperature or clock over a play session's measured minutes.</summary>
/// <param name="Name">The sensor's name: "NVIDIA GeForce RTX 3080 temperature".</param>
/// <param name="Typical">The middle of its minutes' values.</param>
/// <param name="Lowest">Its lowest minute.</param>
/// <param name="Highest">Its highest minute.</param>
public sealed record SensorRange(string Id, string Name, Sensors.SensorKind Kind, string Unit, double Typical, double Lowest, double Highest)
{
    /// <summary>A session's temperatures and clocks, from the values each measured minute kept.</summary>
    public static IReadOnlyList<SensorRange> Of(IEnumerable<PlayBlock> minutes) => [.. minutes
        .SelectMany(minute => minute.Sensors)
        .GroupBy(sensor => sensor.Id)
        .Select(sensor =>
        {
            var values = sensor.Select(s => s.Value).Order().ToArray();
            var middle = values.Length % 2 == 1 ? values[values.Length / 2] : (values[values.Length / 2 - 1] + values[values.Length / 2]) / 2;
            var first = sensor.First();
            return new SensorRange(first.Id, first.Name, first.Kind, first.Unit, Math.Round(middle), values[0], values[^1]);
        })];
}

/// <summary>A session's frame times, thinned out for a chart that still shows every spike.</summary>
/// <param name="SlowestMs">The session's measured frames in order, cut into equal stretches: the slowest frame time of each.</param>
/// <param name="MedianMs">The median frame time over every measured frame.</param>
public sealed record FrameTimeChart(IReadOnlyList<double> SlowestMs, double MedianMs);

/// <summary>The answer to switching measuring, clearing a game's play sessions, or a live readout ending.</summary>
public sealed record MeasuringResult(bool Succeeded, string Message);

/// <summary>A game the account measures, as the session recorder needs it.</summary>
/// <param name="TrackPcLatency">Also read PC latency, which only games built with NVIDIA Reflex report.</param>
public sealed record MeasuredGame(string GameId, string Name, bool TrackPcLatency = false);
