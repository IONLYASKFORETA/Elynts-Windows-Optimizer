namespace Elynt.Core.Measuring;

/// <summary>
/// The likely range of a before-and-after and the normal spread it is judged against, shared by a game's
/// before-and-afters (<see cref="BeforeAndAfter"/>) and This PC's (<see cref="PcBeforeAndAfter"/>). The range comes from a
/// bootstrap over whole sessions (a This PC reading is a session with one value), so one long session can't count as
/// many; the spread from an A/A split of the play before the change.
/// </summary>
internal static class Bootstrap
{
    private const int Rounds = 1000;

    /// <summary>
    /// Each measure's median before and after and its 95% ranges: each of 1000 rounds draws as many sessions as each
    /// side has, with replacement, and takes the median value of the drawn sessions; the ranges run from the 2.5th to
    /// the 97.5th percentile of the rounds. Null for a measure a side has no values of.
    /// </summary>
    /// <param name="before">Per measure, each session's values before the change, the sessions in the same order for every measure.</param>
    /// <param name="after">The same after the change.</param>
    /// <param name="random">Seeded by the caller, so a range is the same on every run.</param>
    public static MeasureRange?[] Ranges(IReadOnlyList<double[][]> before, IReadOnlyList<double[][]> after, Random random)
    {
        var measures = before.Count;
        var beforeMedians = Enumerable.Range(0, measures).Select(_ => new double[Rounds]).ToArray();
        var afterMedians = Enumerable.Range(0, measures).Select(_ => new double[Rounds]).ToArray();
        var pool = new double[Math.Max(MostDrawn(before), MostDrawn(after))];
        var beforeDraw = new int[before[0].Length];
        var afterDraw = new int[after[0].Length];
        for (var round = 0; round < Rounds; round++)
        {
            Draw(beforeDraw, random);
            Draw(afterDraw, random);
            for (var m = 0; m < measures; m++)
            {
                beforeMedians[m][round] = DrawnMedian(before[m], beforeDraw, pool);
                afterMedians[m][round] = DrawnMedian(after[m], afterDraw, pool);
            }
        }

        var ranges = new MeasureRange?[measures];
        for (var m = 0; m < measures; m++)
        {
            var b = before[m].SelectMany(v => v).ToArray();
            var a = after[m].SelectMany(v => v).ToArray();
            if (b.Length == 0 || a.Length == 0)
                continue;
            var rounds = Enumerable.Range(0, Rounds).Where(r => !double.IsNaN(beforeMedians[m][r]) && !double.IsNaN(afterMedians[m][r])).ToList();
            var beforeRound = rounds.Select(r => beforeMedians[m][r]).Order().ToArray();
            var afterRound = rounds.Select(r => afterMedians[m][r]).Order().ToArray();
            var difference = rounds.Select(r => afterMedians[m][r] - beforeMedians[m][r]).Order().ToArray();
            ranges[m] = new MeasureRange(
                Statistics.Median(b), Low(beforeRound), High(beforeRound),
                Statistics.Median(a), Low(afterRound), High(afterRound),
                Low(difference), High(difference));
        }
        return ranges;
    }

    /// <summary>The play before the change cut in two for the A/A split: the earlier half, then the later (the bigger when odd).</summary>
    public static (List<T> First, List<T> Second) Halves<T>(List<T> before) =>
        (before.Take(before.Count / 2).ToList(), before.Skip(before.Count / 2).ToList());

    /// <summary>
    /// The normal spread of one measure, as a share: how far the median of the later half of the play before the change
    /// sits from the earlier half's. 0 when the earlier half's median is 0.
    /// </summary>
    public static double Spread(IEnumerable<double> first, IEnumerable<double> second)
    {
        var a = Statistics.Median(first);
        var b = Statistics.Median(second);
        return a == 0 ? 0 : Math.Abs(b - a) / a;
    }

    private static double Low(double[] sorted) => Statistics.InterpolatedPercentileOfSorted(sorted, 0.025);

    private static double High(double[] sorted) => Statistics.InterpolatedPercentileOfSorted(sorted, 0.975);

    /// <summary>The most values one round can draw on a side: its longest session, every time.</summary>
    private static int MostDrawn(IReadOnlyList<double[][]> side) =>
        side.Max(sessions => sessions.Length == 0 ? 0 : sessions.Max(values => values.Length) * sessions.Length);

    private static void Draw(int[] draw, Random random)
    {
        for (var i = 0; i < draw.Length; i++)
            draw[i] = random.Next(draw.Length);
    }

    /// <summary>The median of the drawn sessions' values, or NaN when they have none.</summary>
    private static double DrawnMedian(double[][] sessions, int[] draw, double[] pool)
    {
        var count = 0;
        foreach (var session in draw)
        {
            sessions[session].CopyTo(pool, count);
            count += sessions[session].Length;
        }
        var drawn = pool.AsSpan(0, count);
        drawn.Sort();
        return Statistics.MedianOfSorted(drawn);
    }
}
