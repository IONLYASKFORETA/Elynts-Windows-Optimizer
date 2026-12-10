using System.Text.Json.Serialization;

namespace Elynt.Core.Measuring;

/// <summary>Which way a spot test run has the change: off or on.</summary>
public enum SpotSide
{
    Off,
    On,
}

/// <summary>
/// A spot test: 60-second runs in one spot of a game, or in its built-in benchmark, each started by the hotkey, with
/// one change off and then on. For an instant change, a warm-up run that isn't counted comes first, then runs off and
/// on in turn, three of each, and the app switches the change between runs as a temporary change. For a change that
/// needs a restart, three runs come first, then the user makes the change and restarts, then three more runs. The
/// Engine keeps where the test is with the account's play sessions, so it carries on after a restart.
/// </summary>
/// <param name="Game">The game's name.</param>
/// <param name="TweakId">The change tried, as the tweak lists have it.</param>
/// <param name="Change">What the change is called.</param>
/// <param name="NeedsRestart">The change needs a restart, so the user makes it between the third run and the fourth.</param>
/// <param name="Runs">Every run, in the order they are run.</param>
public sealed record SpotTest(
    Guid Id,
    string GameId,
    string Game,
    string TweakId,
    string Change,
    bool NeedsRestart,
    DateTimeOffset StartedAt,
    IReadOnlyList<SpotRun> Runs)
{
    /// <summary>A flagged run the next press runs again, or null when the next press runs the first run not done yet.</summary>
    public int? Again { get; init; }

    /// <summary>
    /// An instant change the user had on as the test started: their own change is undone for the runs with it off, and
    /// made again once the test ends, so it is on after, as they had it.
    /// </summary>
    public bool WasOn { get; init; }

    /// <summary>When it ended: its last run was done, or the user ended it. Null while it runs.</summary>
    public DateTimeOffset? EndedAt { get; init; }

    /// <summary>What the runs show, once every run is done; null before.</summary>
    public SpotComparison? Result { get; init; }

    /// <summary>
    /// What happens next, in plain words, as the Engine read it: the run the next press starts, or what the user does
    /// first. Null once the test has ended.
    /// </summary>
    public string? Next { get; init; }

    /// <summary>
    /// The user makes the change and restarts the PC before the next run: a change that needs a restart, after its
    /// first three runs, until it is on and the PC has restarted since.
    /// </summary>
    public bool MakeTheChange { get; init; }

    /// <summary>The test is still going: the hotkey starts its next run.</summary>
    [JsonIgnore]
    public bool Running => EndedAt is null;

    /// <summary>The run the next press starts, or null when every run is done.</summary>
    [JsonIgnore]
    public SpotRun? NextRun => Again is { } again ? Runs.FirstOrDefault(r => r.Number == again) : Runs.FirstOrDefault(r => !r.Done);
}

/// <summary>One 60-second run of a spot test, and its numbers once it is done.</summary>
/// <param name="Number">Its place among the runs, from 1.</param>
/// <param name="Side">Whether the change is off or on in it.</param>
public sealed record SpotRun(int Number, SpotSide Side)
{
    /// <summary>The warm-up run before an instant change's runs: it isn't counted.</summary>
    public bool WarmUp { get; init; }

    /// <summary>When it started, or null while it hasn't been run.</summary>
    public DateTimeOffset? RanAt { get; init; }

    /// <summary>Frame count × 1000 ÷ the sum of the frame times, over the run.</summary>
    public double? AverageFps { get; init; }

    /// <summary>1% lows: the 1st percentile of per-frame FPS, from the frames shown.</summary>
    public double? P1Fps { get; init; }

    /// <summary>
    /// Its average FPS is far from the middle of the runs with the change the same way, so it is left out of the result
    /// and "Run again" is offered.
    /// </summary>
    public bool Flagged { get; init; }

    [JsonIgnore]
    public bool Done => RanAt is not null;
}

/// <summary>
/// What a spot test's runs show: the verdict from average FPS and 1% lows by the same rules as a before-and-after, with
/// the runs with the change off as "before" and on as "after". Flagged runs are left out.
/// </summary>
/// <param name="Reason">Why, in one line: "Average FPS up, 1% lows about the same".</param>
/// <param name="AverageFps">Average FPS off and on: the middle run and the lowest and highest of each, and the difference's range.</param>
/// <param name="P1Fps">1% lows off and on, the same way.</param>
/// <param name="OffRuns">How many runs with the change off were compared.</param>
/// <param name="OnRuns">How many runs with the change on were compared.</param>
public sealed record SpotComparison(Verdict Verdict, string Reason, MeasureRange? AverageFps, MeasureRange? P1Fps, int OffRuns, int OnRuns);

/// <summary>The answer to a spot test command: whether it did it, what happened in plain words, and the test as it stands.</summary>
public sealed record SpotTestResult(bool Succeeded, string Message, SpotTest? Test);

/// <summary>A change a spot test can try in a game: an instant one the app switches between runs, or one that needs a restart.</summary>
/// <param name="Where">Where it lives: its page, and its group there.</param>
public sealed record SpotTestChange(string TweakId, string Name, string Where, bool NeedsRestart)
{
    /// <summary>An instant change the app made that is on now: the test switches it off for the runs with it off, and back on after.</summary>
    public bool OnNow { get; init; }
}

/// <summary>A spot test run starting or ending, as the window plays its sound. Nothing is drawn over the game.</summary>
/// <param name="Run">The run's place among the runs, from 1.</param>
/// <param name="Runs">How many runs the test has.</param>
/// <param name="Ended">The run has ended; false as it starts.</param>
public sealed record SpotRunProgress(int Run, int Runs, SpotSide Side, bool WarmUp, bool Ended);

/// <summary>
/// A spot test run's frames, as the capture passes them on: summed as they come, for the run's average FPS and 1%
/// lows by the same rules as a play session's minutes. Unlike a play session, nothing is left out, so a run the game
/// wasn't drawing for all along isn't counted.
/// </summary>
internal sealed class SpotRunFrames
{
    private readonly Lock _gate = new();
    private readonly List<double> _shownFps = [];
    private readonly List<double> _timedFps = [];
    private double _ms;
    private int _frames;
    private bool _gap;
    private bool _closed;

    /// <summary>One frame, on the capture's thread.</summary>
    public void Add(FrameRow frame)
    {
        lock (_gate)
        {
            _frames++;
            _ms += frame.FrameTimeMs;
            _gap |= frame.FrameTimeMs > SessionCutter.Gap.TotalMilliseconds;
            if (frame.DisplayedTimeMs > 0)
                _shownFps.Add(1000 / frame.DisplayedTimeMs.Value);
            if (frame.FrameTimeMs > 0)
                _timedFps.Add(1000 / frame.FrameTimeMs);
        }
    }

    /// <summary>The game closed before the run's end.</summary>
    public void Closed()
    {
        lock (_gate)
            _closed = true;
    }

    /// <summary>Why the run can't be counted, in plain words, or null when it can.</summary>
    public string? WhyNotCounted(string game)
    {
        lock (_gate)
        {
            return _closed ? $"{game} closed before it ended."
                : _frames == 0 || _ms <= 0 ? $"no frames of {game} reached the capture."
                : _gap ? $"{game} stopped drawing frames for over a second (a loading screen, or switching away from the game)."
                : null;
        }
    }

    /// <summary>Frame count × 1000 ÷ the sum of the frame times.</summary>
    public double AverageFps
    {
        get
        {
            lock (_gate)
                return _frames * 1000 / _ms;
        }
    }

    /// <summary>The 1st percentile of per-frame FPS from the frames shown, or from every frame when the capture can't tell which were.</summary>
    public double P1Fps
    {
        get
        {
            lock (_gate)
            {
                var fps = (_shownFps.Count > 0 ? _shownFps : _timedFps).ToArray();
                Array.Sort(fps);
                return fps.Length == 0 ? 0 : fps[Math.Max(0, (int)Math.Ceiling(0.01 * fps.Length) - 1)];
            }
        }
    }
}

/// <summary>
/// A spot test's runs judged: which run is far off the others, and what the runs show. The runs with the change off
/// stand for "before" and those with it on for "after", judged by the same rules and normal spread as a before-and-after.
/// </summary>
internal static class SpotRuns
{
    /// <summary>
    /// A run whose average FPS is further than this share from the middle of its side's runs is flagged. At a fixed spot
    /// runs spread by about 1–2% (GamersNexus' passes, via the measuring research), so 5% is far off (inference).
    /// </summary>
    public const double FarOff = 0.05;

    /// <summary>A side is judged for runs far off once it has this many runs: with two, neither can be told from the other.</summary>
    private const int ToJudge = 3;

    /// <summary>Each side needs this many runs left, once flagged ones are left out, for a result.</summary>
    private const int ToCompare = 2;

    /// <summary>The runs with each counted run flagged when its average FPS is far from the middle of its side's runs.</summary>
    public static IReadOnlyList<SpotRun> Flagged(IReadOnlyList<SpotRun> runs)
    {
        var middles = new Dictionary<SpotSide, double>();
        foreach (var side in runs.Where(Counted).GroupBy(r => r.Side).Where(s => s.Count() >= ToJudge))
            middles[side.Key] = Median([.. side.Select(r => r.AverageFps!.Value)]);
        return [.. runs.Select(r => r with
        {
            Flagged = Counted(r) && middles.TryGetValue(r.Side, out var middle) && Math.Abs(r.AverageFps!.Value - middle) > FarOff * middle,
        })];
    }

    /// <summary>What the runs show once every run is done, leaving flagged runs out.</summary>
    public static SpotComparison Compare(IReadOnlyList<SpotRun> runs)
    {
        var off = runs.Where(r => Counted(r) && !r.Flagged && r.Side == SpotSide.Off).ToList();
        var on = runs.Where(r => Counted(r) && !r.Flagged && r.Side == SpotSide.On).ToList();
        if (off.Count < ToCompare || on.Count < ToCompare)
            return new(Verdict.NotEnoughPlay, "Too few runs are left once the flagged ones are left out. Run them again", null, null, off.Count, on.Count);

        var fps = BeforeAndAfter.Judged(Range(off, on, r => r.AverageFps!.Value), BeforeAndAfter.DefaultFpsSpread, enough: true);
        var lows = BeforeAndAfter.Judged(Range(off, on, r => r.P1Fps!.Value), BeforeAndAfter.DefaultLowsSpread, enough: true);
        var verdict = BeforeAndAfter.Combine(fps.Verdict!.Value, lows.Verdict!.Value);
        var reason = verdict switch
        {
            Verdict.Better or Verdict.Worse => BeforeAndAfter.Moved(fps, lows),
            Verdict.NoClearDifference => "No change bigger than the normal spread between runs",
            _ => "Three runs each way can't settle a difference this small. Run the test again, standing still in the same spot",
        };
        return new(verdict, reason, fps, lows, off.Count, on.Count);
    }

    /// <summary>A measure off and on: the middle run and the lowest and highest each way, and the difference's whole range.</summary>
    private static MeasureRange Range(List<SpotRun> off, List<SpotRun> on, Func<SpotRun, double> measure)
    {
        var before = off.Select(measure).ToArray();
        var after = on.Select(measure).ToArray();
        return new MeasureRange(
            Median(before), before.Min(), before.Max(),
            Median(after), after.Min(), after.Max(),
            after.Min() - before.Max(), after.Max() - before.Min());
    }

    /// <summary>A run that counts: done, and not the warm-up.</summary>
    private static bool Counted(SpotRun run) => run.Done && !run.WarmUp;

    private static double Median(double[] values)
    {
        var sorted = values.Order().ToArray();
        var middle = sorted.Length / 2;
        return sorted.Length % 2 == 1 ? sorted[middle] : (sorted[middle - 1] + sorted[middle]) / 2;
    }
}
