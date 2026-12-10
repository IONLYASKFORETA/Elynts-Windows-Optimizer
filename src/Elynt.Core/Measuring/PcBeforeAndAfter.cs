namespace Elynt.Core.Measuring;

/// <summary>
/// What one kind of This PC reading is called and how it is judged: real restarts for boot time, sign-ins for
/// background load.
/// </summary>
/// <param name="One">One reading, in words: "restart".</param>
/// <param name="Many">Several: "restarts".</param>
/// <param name="Minimum">Each side needs this many readings before a verdict.</param>
/// <param name="Measures">Its numbers, each with what it is called in a reason and its usual spread (a share).</param>
internal sealed record PcKind(string One, string Many, int Minimum, IReadOnlyList<(PcMeasure Measure, string Name, double Spread)> Measures);

/// <summary>One reading for a before-and-after: when, the changes on then, and its numbers in the kind's order.</summary>
internal sealed record PcPoint(DateTimeOffset At, SessionTags Tags, double[] Values);

/// <summary>
/// Works out This PC's before-and-afters by the same rules as a game's (#93): readings whose changes match make a
/// stretch, each change of the changes on starts a new stretch, and the stretch before it is compared with the stretch
/// after. A Windows or graphics driver update starts the comparison again. The statistic is the difference in the
/// median reading, with a 95% range from a bootstrap over whole readings, judged against the normal spread from an A/A
/// split of the readings before, or the usual spread until there are enough of them. Lower is better for every number.
/// </summary>
internal static class PcBeforeAndAfter
{
    /// <summary>Boot time: at least 5 real restarts on each side (spec 264), and a usual spread of 10%.</summary>
    public static PcKind Boots { get; } = new("restart", "restarts", 5, [(PcMeasure.BootTime, "boot time", 0.10)]);

    /// <summary>
    /// Background load: at least 5 sign-ins on each side, like boot time. The usual spread is 5% for programs running
    /// and memory in use, and 25% for idle CPU, which is a small number that moves a lot from one sign-in to the next.
    /// </summary>
    public static PcKind SignIns { get; } = new("sign-in", "sign-ins", 5,
    [
        (PcMeasure.Programs, "programs running", 0.05),
        (PcMeasure.MemoryInUse, "memory in use", 0.05),
        (PcMeasure.IdleCpu, "idle CPU", 0.25),
    ]);

    private const int Resamples = 1000;

    /// <param name="points">The readings, in any order.</param>
    /// <param name="nameOf">What a change that was on is called.</param>
    /// <param name="seed">Mixed with the compared readings' times to seed each bootstrap.</param>
    public static PcPart Of(IEnumerable<PcPoint> points, PcKind kind, Func<SessionChange, string> nameOf, int seed)
    {
        var ordered = points.OrderBy(p => p.At).ToList();
        var stretches = new List<(List<PcPoint> Points, StartedAgain? Restart)>();
        StartedAgain? startedAgain = null;
        var known = new BeforeAndAfter.Versions(null, null, null);
        foreach (var point in ordered)
        {
            var update = stretches.Count == 0 ? null : known.UpdateTo(point.Tags);
            known = known.With(point.Tags);
            if (update is not null)
                startedAgain = new StartedAgain(point.At, update);
            if (stretches.Count == 0 || update is not null || !BeforeAndAfter.SameChanges(stretches[^1].Points[0].Tags, point.Tags))
                stretches.Add(([], update is null ? null : startedAgain));
            stretches[^1].Points.Add(point);
        }

        var comparisons = new List<PcComparison>();
        for (var i = 1; i < stretches.Count; i++)
        {
            if (stretches[i].Restart is not null)
                continue;
            var (before, after) = (stretches[i - 1].Points, stretches[i].Points);
            var changes = BeforeAndAfter.ChangesBetween(before[0].Tags, after[0].Tags, nameOf, "");
            comparisons.Add(Compare(before, after, changes, kind, seed));
        }
        comparisons.Reverse();

        var last = ordered.LastOrDefault();
        return new PcPart(ordered.Count, comparisons)
        {
            StartedAgain = startedAgain,
            LastAt = last?.At,
            Last = last is null ? [] : [.. kind.Measures.Select((m, i) => new PcValue(m.Measure, last.Values[i]))],
        };
    }

    private static PcComparison Compare(List<PcPoint> before, List<PcPoint> after, List<ComparedChange> changes, PcKind kind, int seed)
    {
        var subject = changes.Count == 1 ? "the change" : "the changes";
        var changedBy = after[0].At;
        if (before.Count < kind.Minimum)
            return new PcComparison(Verdict.NotEnoughPlay,
                $"Too few {kind.Many} before {subject} to compare: a verdict needs {kind.Minimum} on each side", changes, changedBy, before.Count, after.Count);
        if (after.Count < kind.Minimum)
        {
            var more = kind.Minimum - after.Count;
            return new PcComparison(Verdict.NotEnoughPlay, MoreReadings(more, kind, subject), changes, changedBy, before.Count, after.Count)
            {
                More = more,
            };
        }

        var random = new Random(seed ^ BeforeAndAfter.Seed(before.Concat(after).Select(p => p.At)));
        var ranges = Ranges(before, after, kind.Measures.Count, random);
        var spreads = Spreads(before, kind);
        var judged = kind.Measures.Select((m, i) => (m.Measure, m.Name, Range: Judged(ranges[i], spreads?[i] ?? m.Spread))).ToList();
        var verdict = BeforeAndAfter.Combine([.. judged.Select(j => j.Range.Verdict!.Value)]);
        int? moreReadings = null;
        var reason = verdict switch
        {
            Verdict.Better or Verdict.Worse => Moved(judged),
            Verdict.NoClearDifference => $"No change bigger than the normal spread from one {kind.One} to the next",
            _ => BeforeAndAfter.MoreToSettle(judged.Where(j => j.Range.Verdict == Verdict.NotEnoughPlay).Select(j => j.Range), after.Count) is { } more
                ? MoreReadings((moreReadings = more).Value, kind, subject)
                : $"Too close to call: the difference is about as big as the normal spread from one {kind.One} to the next",
        };
        return new PcComparison(verdict, reason, changes, changedBy, before.Count, after.Count)
        {
            Ranges = [.. judged.Select(j => new PcRange(j.Measure, j.Range))],
            SpreadMeasured = spreads is not null,
            More = moreReadings,
        };
    }

    private static string MoreReadings(int more, PcKind kind, string subject) =>
        $"About {more} more {(more == 1 ? kind.One : kind.Many)} after {subject}";

    /// <summary>
    /// Judged with lower as better: the difference's range is turned round for the game's rule, which counts up as better.
    /// </summary>
    private static MeasureRange Judged(MeasureRange range, double spread)
    {
        var turned = BeforeAndAfter.Judged(range with { DifferenceLow = -range.DifferenceHigh, DifferenceHigh = -range.DifferenceLow }, spread, enough: true);
        return range with { NoiseFloor = turned.NoiseFloor, Verdict = turned.Verdict };
    }

    /// <summary>"Programs running down, memory in use down, idle CPU about the same": what moved first.</summary>
    private static string Moved(IEnumerable<(PcMeasure Measure, string Name, MeasureRange Range)> judged)
    {
        var reason = string.Join(", ", judged
            .OrderBy(j => j.Range.Verdict is Verdict.Better or Verdict.Worse ? 0 : 1)
            .Select(j => j.Range.Verdict switch
            {
                Verdict.Better => $"{j.Name} down",
                Verdict.Worse => $"{j.Name} up",
                Verdict.NoClearDifference => $"{j.Name} about the same",
                _ => $"{j.Name} not clear yet",
            }));
        return char.ToUpperInvariant(reason[0]) + reason[1..];
    }

    /// <summary>
    /// Each number's range, by a bootstrap over whole readings: each round draws as many readings as each side has,
    /// with replacement, and takes the median of the drawn readings.
    /// </summary>
    private static MeasureRange[] Ranges(List<PcPoint> before, List<PcPoint> after, int measures, Random random)
    {
        var beforeRounds = Enumerable.Range(0, measures).Select(_ => new double[Resamples]).ToArray();
        var afterRounds = Enumerable.Range(0, measures).Select(_ => new double[Resamples]).ToArray();
        var beforeDraw = new int[before.Count];
        var afterDraw = new int[after.Count];
        var pool = new double[Math.Max(before.Count, after.Count)];
        for (var round = 0; round < Resamples; round++)
        {
            Draw(beforeDraw, random);
            Draw(afterDraw, random);
            for (var m = 0; m < measures; m++)
            {
                beforeRounds[m][round] = DrawnMedian(before, beforeDraw, m, pool);
                afterRounds[m][round] = DrawnMedian(after, afterDraw, m, pool);
            }
        }

        var ranges = new MeasureRange[measures];
        for (var m = 0; m < measures; m++)
        {
            var b = beforeRounds[m].Order().ToArray();
            var a = afterRounds[m].Order().ToArray();
            var difference = Enumerable.Range(0, Resamples).Select(r => afterRounds[m][r] - beforeRounds[m][r]).Order().ToArray();
            ranges[m] = new MeasureRange(
                BeforeAndAfter.Median([.. before.Select(p => p.Values[m])]), BeforeAndAfter.Percentile(b, 0.025), BeforeAndAfter.Percentile(b, 0.975),
                BeforeAndAfter.Median([.. after.Select(p => p.Values[m])]), BeforeAndAfter.Percentile(a, 0.025), BeforeAndAfter.Percentile(a, 0.975),
                BeforeAndAfter.Percentile(difference, 0.025), BeforeAndAfter.Percentile(difference, 0.975));
        }
        return ranges;
    }

    private static void Draw(int[] draw, Random random)
    {
        for (var i = 0; i < draw.Length; i++)
            draw[i] = random.Next(draw.Length);
    }

    private static double DrawnMedian(List<PcPoint> points, int[] draw, int measure, double[] pool)
    {
        for (var i = 0; i < draw.Length; i++)
            pool[i] = points[draw[i]].Values[measure];
        var drawn = pool.AsSpan(0, draw.Length);
        drawn.Sort();
        var count = draw.Length;
        return count % 2 == 1 ? drawn[count / 2] : (drawn[count / 2 - 1] + drawn[count / 2]) / 2;
    }

    /// <summary>
    /// Each number's normal spread, as a share: the difference between the first and second half of the readings before
    /// the change (an A/A split). Null when either half is short of the minimum.
    /// </summary>
    private static double[]? Spreads(List<PcPoint> before, PcKind kind)
    {
        var first = before.Take(before.Count / 2).ToList();
        var second = before.Skip(before.Count / 2).ToList();
        if (first.Count < kind.Minimum || second.Count < kind.Minimum)
            return null;
        return [.. kind.Measures.Select((_, m) =>
        {
            var a = BeforeAndAfter.Median([.. first.Select(p => p.Values[m])]);
            var b = BeforeAndAfter.Median([.. second.Select(p => p.Values[m])]);
            return a == 0 ? 0 : Math.Abs(b - a) / a;
        })];
    }
}
