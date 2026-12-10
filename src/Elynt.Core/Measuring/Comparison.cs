namespace Elynt.Core.Measuring;

/// <summary>
/// Works out a game's before-and-afters from its play sessions, by #93's method. Sessions whose changes match make a
/// stretch of play; each change of the changes on starts a new stretch, and the stretch before it is compared with the
/// stretch after. A Windows, graphics driver or game update starts the comparison again: no stretch from before it is
/// compared with one after. A failed capture and a marked session are left out, and so is a session played while an
/// on-off test ran, which gets a comparison of its own (<see cref="OnOff"/>).
/// </summary>
/// <remarks>
/// Only minutes played under the same conditions are compared: the most-played condition both stretches share. The
/// statistic is the difference in the median minute, with a 95% range from a bootstrap over whole sessions (resampling
/// sessions, not minutes, so one long session can't count as many). The normal spread comes from an A/A split of the
/// play before the change, or is 3% for average FPS and 5% for 1% lows when there's too little of it.
/// </remarks>
internal static class BeforeAndAfter
{
    /// <summary>Each side needs this many sessions with compared minutes before a verdict.</summary>
    public const int MinimumSessions = 3;

    /// <summary>Each side needs this many compared minutes before a verdict.</summary>
    public const int MinimumMinutes = 20;

    /// <summary>The normal spread of average FPS until there's enough play before the change to measure it.</summary>
    public const double DefaultFpsSpread = 0.03;

    /// <summary>The normal spread of 1% lows until there's enough play before the change to measure it.</summary>
    public const double DefaultLowsSpread = 0.05;

    private const int Resamples = 1000;

    /// <summary>A minute with at least this share of generated frames ran with frame generation on.</summary>
    private const double FrameGenerationShare = 0.25;

    /// <summary>More play than this to settle a verdict is too much to ask: an on-off test or spot test is offered instead.</summary>
    private const int MostMoreSessions = 50;

    private static readonly Func<PlayBlock, double?>[] Measures =
    [
        b => b.AverageFps,
        b => b.P1Fps,
        b => b.Stutters,
        b => b.InputLagMs,
    ];

    /// <param name="sessions">One game's play sessions, in any order.</param>
    /// <param name="nameOf">What a change that was on is called.</param>
    /// <param name="game">The game's name, which names its per-game profile.</param>
    /// <param name="seed">Mixed with the compared sessions' start times to seed each bootstrap.</param>
    /// <param name="newestOnly">Work out only the newest comparison since the last update, as the Results list needs.</param>
    public static GameComparisons Of(
        IEnumerable<PlaySession> sessions, Func<SessionChange, string> nameOf, string game, int seed, bool newestOnly = false)
    {
        var stretches = Stretches(sessions.Where(s => Comparable(s) || s.Tags?.OnOff is not null).OrderBy(s => s.StartedAt), out var startedAgain);
        var pairs = new List<(Stretch Before, Stretch After)>();
        for (var i = 1; i < stretches.Count; i++)
        {
            if (stretches[i].Restart is null && !stretches[i].AfterTest)
                pairs.Add((stretches[i - 1], stretches[i]));
        }

        // A change on in the newest session that no comparison made: made before the game was first measured, or with an update.
        var compared = pairs.SelectMany(p => p.After.Tags.Changes.Select(c => c.Id).Except(p.Before.Tags.Changes.Select(c => c.Id))).ToHashSet();
        var newest = stretches.LastOrDefault()?.Tags.Changes ?? [];
        var withoutBefore = newest.Where(c => !compared.Contains(c.Id)).DistinctBy(c => c.TweakId)
            .Select(c => new ComparedChange(c.TweakId, nameOf(c))).ToList();

        // The newest pair is since the last update when its later stretch is the newest: an update would have started another.
        if (newestOnly)
            pairs = pairs.Count > 0 && pairs[^1].After == stretches[^1] ? [pairs[^1]] : [];
        var comparisons = pairs
            .Select(p => Compare(p.Before.Sessions, p.After.Sessions, ChangesBetween(p.Before.Tags, p.After.Tags, nameOf, game), seed,
                p.After.Sessions[0].StartedAt, matchBuild: true))
            .Reverse()
            .ToList();
        return new GameComparisons(comparisons, startedAgain, withoutBefore)
        {
            Made = [.. pairs.Select(p => Made(p.Before.Tags, p.After.Tags)).Reverse()],
        };
    }

    /// <summary>
    /// The Undo history's changes made between two stretches, each tweak once: a change made again with another value
    /// undoes the one before it.
    /// </summary>
    internal static List<SessionChange> Made(SessionTags before, SessionTags after)
    {
        var wasOn = before.Changes.Select(c => c.Id).ToHashSet();
        return after.Changes.Where(c => !wasOn.Contains(c.Id)).DistinctBy(c => c.TweakId).ToList();
    }

    /// <summary>A session counts: measured, tagged and not marked.</summary>
    private static bool Comparable(PlaySession session) =>
        session.Failure is null && session.Blocks.Count > 0 && session.Marks.Count == 0 && session.Tags is not null;

    /// <summary>
    /// Cuts the sessions, oldest first, into stretches with the same changes on. An update starts a stretch that
    /// isn't compared with the one before it; <paramref name="startedAgain"/> is the newest such update. Sessions played
    /// while an on-off test ran are left out, and the changes on either side of the test aren't compared either: the
    /// test may have undone the user's change under test and made it again, and its profile may be new.
    /// </summary>
    private static List<Stretch> Stretches(IEnumerable<PlaySession> sessions, out StartedAgain? startedAgain)
    {
        startedAgain = null;
        var stretches = new List<Stretch>();
        var known = new Versions(null, null, null);
        var afterTest = false;
        foreach (var session in sessions)
        {
            var tags = session.Tags!;
            if (tags.OnOff is not null)
            {
                afterTest = stretches.Count > 0;
                continue;
            }
            var update = stretches.Count == 0 ? null : known.UpdateTo(tags);
            known = known.With(tags);
            if (update is not null)
                startedAgain = new StartedAgain(session.StartedAt, update);
            if (stretches.Count == 0 || update is not null || !SameChanges(stretches[^1].Tags, tags))
                stretches.Add(new Stretch(tags, update is null ? null : startedAgain, afterTest));
            afterTest = false;
            stretches[^1].Sessions.Add(session);
        }
        return stretches;
    }

    internal static bool SameChanges(SessionTags a, SessionTags b) =>
        a.Profile == b.Profile && a.Tuning == b.Tuning &&
        a.Changes.Select(c => c.Id).ToHashSet().SetEquals(b.Changes.Select(c => c.Id));

    /// <summary>The changes made between two stretches: those made, those undone, and the per-game profile's edits.</summary>
    internal static List<ComparedChange> ChangesBetween(SessionTags before, SessionTags after, Func<SessionChange, string> nameOf, string game)
    {
        var isOn = after.Changes.Select(c => c.Id).ToHashSet();
        var made = Made(before, after);
        // A change made again with another value undoes the one before it: it is named once.
        var undone = before.Changes.Where(c => !isOn.Contains(c.Id) && !made.Any(m => m.TweakId == c.TweakId)).DistinctBy(c => c.TweakId);
        var changes = made.Select(c => new ComparedChange(c.TweakId, nameOf(c)))
            .Concat(undone.Select(c => new ComparedChange(c.TweakId, nameOf(c), Undone: true)))
            .ToList();
        if (before.Profile != after.Profile)
            changes.Add(new ComparedChange(null, $"{game}'s per-game profile"));
        if (before.Tuning != after.Tuning)
            changes.Add(new ComparedChange(null, $"The GPU and CPU tuning in {game}'s per-game profile"));
        return changes;
    }

    /// <summary>
    /// An on-off test's comparison: its sessions with the change off stand for "before" and those with it on for
    /// "after", by the same rules and minimums. A game, driver or Windows update doesn't start it again, since the test
    /// draws each session's side at random, so an update lands on both sides; for the same reason minutes are matched
    /// across game builds.
    /// </summary>
    /// <param name="sessions">The sessions tagged with the test; those that didn't count for it are left out here.</param>
    /// <param name="startedAt">When the test started, which stands for when the change was made.</param>
    public static Comparison OnOff(IEnumerable<PlaySession> sessions, ComparedChange change, DateTimeOffset startedAt, int seed)
    {
        var counted = sessions.Where(s => Comparable(s) && s.Tags!.OnOff?.On is not null).OrderBy(s => s.StartedAt).ToList();
        var off = counted.Where(s => s.Tags!.OnOff!.On == false).ToList();
        var on = counted.Where(s => s.Tags!.OnOff!.On == true).ToList();
        if (counted.Count == 0)
            return new Comparison(Verdict.NotEnoughPlay, "No play sessions yet", [change], startedAt, new(0, 0), new(0, 0));
        return Compare(off, on, [change], seed, startedAt, matchBuild: false);
    }

    /// <summary>
    /// About how many play sessions an on-off test needs in all, those so far included: each side needs 3 sessions and
    /// 20 compared minutes, at the minutes a session has given so far, and each session lands on one side or the
    /// other at random, so about twice the sessions the side furthest from its minimum still needs.
    /// </summary>
    public static int AboutSessions(ComparedPlay off, ComparedPlay on)
    {
        var sessions = off.Sessions + on.Sessions;
        var minutesEach = sessions == 0 ? (double)MinimumMinutes / MinimumSessions : (double)(off.Minutes + on.Minutes) / sessions;
        int More(ComparedPlay side) => Math.Max(0, Math.Max(MinimumSessions - side.Sessions,
            (int)Math.Ceiling((MinimumMinutes - side.Minutes) / Math.Max(minutesEach, 1))));
        return sessions + 2 * Math.Max(More(off), More(on));
    }

    /// <summary>Both sides have the minimum play a verdict needs: 3 sessions and 20 compared minutes each.</summary>
    public static bool Enough(Comparison comparison) => Enough(comparison.Before) && Enough(comparison.After);

    private static Comparison Compare(
        List<PlaySession> beforeSessions, List<PlaySession> afterSessions, List<ComparedChange> changes, int seed, DateTimeOffset changedBy,
        bool matchBuild)
    {
        var condition = SharedCondition(beforeSessions, afterSessions, matchBuild);
        var before = Minutes(beforeSessions, condition, matchBuild);
        var after = Minutes(afterSessions, condition, matchBuild);
        var play = (Before: new ComparedPlay(before.Count, before.Sum(s => s.Length)), After: new ComparedPlay(after.Count, after.Sum(s => s.Length)));
        var subject = changes.Count == 1 ? "the change" : "the changes";

        if (before.Count == 0 || after.Count == 0)
        {
            var (shortReason, more) = TooLittlePlay(play.Before, play.After, subject);
            return new Comparison(Verdict.NotEnoughPlay, shortReason, changes, changedBy, play.Before, play.After)
            {
                GpuBound = condition.GpuBound == true,
                MoreSessions = more,
            };
        }

        var ranges = Ranges(before, after, new Random(seed ^ Seed(beforeSessions.Concat(afterSessions).Select(s => s.StartedAt))));
        var spread = Spread(before);
        var enough = Enough(play.Before) && Enough(play.After);
        var fps = Judged(ranges[0]!, spread?.Fps ?? DefaultFpsSpread, enough);
        var lows = Judged(ranges[1]!, spread?.Lows ?? DefaultLowsSpread, enough);
        var verdict = Combine(fps.Verdict!.Value, lows.Verdict!.Value);

        var (reason, moreSessions) = verdict switch
        {
            Verdict.Better or Verdict.Worse => (Moved(fps, lows), (int?)null),
            Verdict.NoClearDifference => ("No change bigger than the normal session-to-session spread", null),
            _ when !enough => TooLittlePlay(play.Before, play.After, subject),
            _ => TooCloseToCall(new[] { fps, lows }.Where(m => m.Verdict == Verdict.NotEnoughPlay), play.After, subject),
        };
        return new Comparison(verdict, reason, changes, changedBy, play.Before, play.After)
        {
            AverageFps = fps,
            P1Fps = lows,
            Stutters = ranges[2],
            InputLagMs = ranges[3],
            GpuBound = condition.GpuBound == true,
            SpreadMeasured = spread is not null,
            MoreSessions = moreSessions,
            Throttling = verdict == Verdict.Worse ? Throttling(before, after, subject) : null,
        };
    }

    /// <summary>A clock this much lower after the changes is a sign of throttling.</summary>
    private const double ThrottledClock = 0.95;

    /// <summary>
    /// The clock that fell most after the changes, over the compared minutes, with its temperature beside it: a sign the
    /// PC was throttling. Null when no clock fell by a twentieth or more.
    /// </summary>
    private static string? Throttling(List<PlayBlock[]> before, List<PlayBlock[]> after, string subject)
    {
        double? Middle(List<PlayBlock[]> side, string id)
        {
            var values = side.SelectMany(s => s).SelectMany(b => b.Sensors).Where(r => r.Id == id).Select(r => r.Value).ToArray();
            return values.Length == 0 ? null : Median(values);
        }
        var fell = before.SelectMany(s => s).SelectMany(b => b.Sensors)
            .Where(r => r.Kind == Sensors.SensorKind.Clock)
            .DistinctBy(r => r.Id)
            .Select(r => (Clock: r, Before: Middle(before, r.Id), After: Middle(after, r.Id)))
            .Where(c => c.Before > 0 && c.After < c.Before * ThrottledClock)
            .OrderByDescending(c => 1 - c.After!.Value / c.Before!.Value)
            .FirstOrDefault();
        if (fell.Clock is not { } clock)
            return null;

        var device = clock.Name.EndsWith(" clock", StringComparison.Ordinal) ? clock.Name[..^" clock".Length] : clock.Name;
        var temperatureId = clock.Id.EndsWith(".clock", StringComparison.Ordinal) ? clock.Id[..^".clock".Length] + ".temperature" : null;
        var (hotBefore, hotAfter) = temperatureId is null ? (null, null) : (Middle(before, temperatureId), Middle(after, temperatureId));
        string Number(double value) => Math.Round(value).ToString("#,0", System.Globalization.CultureInfo.InvariantCulture);
        var what = $"{device}'s clock fell from {Number(fell.Before!.Value)} to {Number(fell.After!.Value)} {clock.Unit} after {subject}";
        return hotAfter > hotBefore
            ? $"{what}, and its temperature rose from {Number(hotBefore!.Value)} to {Number(hotAfter!.Value)} °C: the PC was likely throttling, so {subject} may not be what made the game slower."
            : $"{what}: the PC may have been throttling, so {subject} may not be what made the game slower.";
    }

    private static bool Enough(ComparedPlay play) => play.Sessions >= MinimumSessions && play.Minutes >= MinimumMinutes;

    /// <summary>
    /// The condition both stretches played most under, whose minutes alone are compared: the one with the most
    /// minutes on its shorter side.
    /// </summary>
    private static Condition SharedCondition(List<PlaySession> before, List<PlaySession> after, bool matchBuild)
    {
        var inBefore = before.SelectMany(s => s.Blocks.Select(b => Condition.Of(s, b, matchBuild))).CountBy(c => c).ToDictionary();
        var inAfter = after.SelectMany(s => s.Blocks.Select(b => Condition.Of(s, b, matchBuild))).CountBy(c => c).ToDictionary();
        return inBefore.Keys.Union(inAfter.Keys)
            .OrderByDescending(c => Math.Min(inBefore.GetValueOrDefault(c), inAfter.GetValueOrDefault(c)))
            .ThenByDescending(c => inBefore.GetValueOrDefault(c) + inAfter.GetValueOrDefault(c))
            .ThenBy(c => c.ToString(), StringComparer.Ordinal)
            .First();
    }

    /// <summary>Each session's minutes played under the condition, leaving out sessions with none.</summary>
    private static List<PlayBlock[]> Minutes(List<PlaySession> sessions, Condition condition, bool matchBuild) =>
        sessions.Select(s => s.Blocks.Where(b => Condition.Of(s, b, matchBuild) == condition).ToArray()).Where(m => m.Length > 0).ToList();

    /// <summary>
    /// Each measure's range, by a bootstrap over whole sessions: each round draws as many sessions as each side has,
    /// with replacement, and takes the median minute of the drawn sessions. Null for a measure a side has no minutes of.
    /// </summary>
    private static MeasureRange?[] Ranges(List<PlayBlock[]> before, List<PlayBlock[]> after, Random random)
    {
        var beforeValues = Measures.Select(m => Values(before, m)).ToArray();
        var afterValues = Measures.Select(m => Values(after, m)).ToArray();
        var beforeMedians = Measures.Select(_ => new double[Resamples]).ToArray();
        var afterMedians = Measures.Select(_ => new double[Resamples]).ToArray();
        var pool = new double[Math.Max(before.Max(s => s.Length) * before.Count, after.Max(s => s.Length) * after.Count)];
        var beforeDraw = new int[before.Count];
        var afterDraw = new int[after.Count];
        for (var round = 0; round < Resamples; round++)
        {
            Draw(beforeDraw, random);
            Draw(afterDraw, random);
            for (var m = 0; m < Measures.Length; m++)
            {
                beforeMedians[m][round] = DrawnMedian(beforeValues[m], beforeDraw, pool);
                afterMedians[m][round] = DrawnMedian(afterValues[m], afterDraw, pool);
            }
        }

        var ranges = new MeasureRange?[Measures.Length];
        for (var m = 0; m < Measures.Length; m++)
        {
            var b = beforeValues[m].SelectMany(v => v).ToArray();
            var a = afterValues[m].SelectMany(v => v).ToArray();
            if (b.Length == 0 || a.Length == 0)
                continue;
            var rounds = Enumerable.Range(0, Resamples).Where(r => !double.IsNaN(beforeMedians[m][r]) && !double.IsNaN(afterMedians[m][r])).ToList();
            var beforeRound = rounds.Select(r => beforeMedians[m][r]).Order().ToArray();
            var afterRound = rounds.Select(r => afterMedians[m][r]).Order().ToArray();
            var difference = rounds.Select(r => afterMedians[m][r] - beforeMedians[m][r]).Order().ToArray();
            ranges[m] = new MeasureRange(
                Median(b), Percentile(beforeRound, 0.025), Percentile(beforeRound, 0.975),
                Median(a), Percentile(afterRound, 0.025), Percentile(afterRound, 0.975),
                Percentile(difference, 0.025), Percentile(difference, 0.975));
        }
        return ranges;
    }

    private static double[][] Values(List<PlayBlock[]> sessions, Func<PlayBlock, double?> measure) =>
        sessions.Select(s => s.Select(measure).OfType<double>().ToArray()).ToArray();

    private static void Draw(int[] draw, Random random)
    {
        for (var i = 0; i < draw.Length; i++)
            draw[i] = random.Next(draw.Length);
    }

    /// <summary>The median of the drawn sessions' minutes, or NaN when they have none of this measure.</summary>
    private static double DrawnMedian(double[][] sessions, int[] draw, double[] pool)
    {
        var count = 0;
        foreach (var session in draw)
        {
            sessions[session].CopyTo(pool, count);
            count += sessions[session].Length;
        }
        if (count == 0)
            return double.NaN;
        var drawn = pool.AsSpan(0, count);
        drawn.Sort();
        return count % 2 == 1 ? drawn[count / 2] : (drawn[count / 2 - 1] + drawn[count / 2]) / 2;
    }

    /// <summary>
    /// The normal spread of average FPS and 1% lows, as shares: the difference between the first and second half of
    /// the play before the change (an A/A split). Null when either half is short of the minimum play.
    /// </summary>
    private static (double Fps, double Lows)? Spread(List<PlayBlock[]> before)
    {
        var first = before.Take(before.Count / 2).ToList();
        var second = before.Skip(before.Count / 2).ToList();
        if (!Enough(new ComparedPlay(first.Count, first.Sum(s => s.Length))) || !Enough(new ComparedPlay(second.Count, second.Sum(s => s.Length))))
            return null;
        double Share(Func<PlayBlock, double> measure)
        {
            var a = Median(first.SelectMany(s => s).Select(measure).ToArray());
            var b = Median(second.SelectMany(s => s).Select(measure).ToArray());
            return a == 0 ? 0 : Math.Abs(b - a) / a;
        }
        return (Share(b => b.AverageFps), Share(b => b.P1Fps));
    }

    /// <summary>A measure that decides the verdict, with its normal spread and its own verdict.</summary>
    internal static MeasureRange Judged(MeasureRange range, double spread, bool enough)
    {
        var floor = spread * range.Before;
        var verdict = !enough ? Verdict.NotEnoughPlay
            : range.DifferenceLow > floor ? Verdict.Better
            : range.DifferenceHigh < -floor ? Verdict.Worse
            : range.DifferenceLow >= -floor && range.DifferenceHigh <= floor ? Verdict.NoClearDifference
            : Verdict.NotEnoughPlay;
        return range with { NoiseFloor = floor, Verdict = verdict };
    }

    /// <summary>
    /// The game's verdict, and This PC's: worse if any measure is worse, better if one is better and none is worse, no
    /// clear difference if all are, otherwise not enough play yet.
    /// </summary>
    internal static Verdict Combine(params IReadOnlyList<Verdict> measures) =>
        measures.Contains(Verdict.Worse) ? Verdict.Worse
        : measures.Contains(Verdict.Better) ? Verdict.Better
        : measures.All(m => m == Verdict.NoClearDifference) ? Verdict.NoClearDifference
        : Verdict.NotEnoughPlay;

    /// <summary>"1% lows up, average FPS about the same": what moved first.</summary>
    internal static string Moved(MeasureRange fps, MeasureRange lows)
    {
        var parts = new[] { ("average FPS", fps.Verdict), ("1% lows", lows.Verdict) }
            .OrderBy(p => p.Verdict is Verdict.Better or Verdict.Worse ? 0 : 1)
            .Select(p => p.Verdict switch
            {
                Verdict.Better => $"{p.Item1} up",
                Verdict.Worse => $"{p.Item1} down",
                Verdict.NoClearDifference => $"{p.Item1} about the same",
                _ => $"{p.Item1} not clear yet",
            });
        var reason = string.Join(", ", parts);
        return char.ToUpperInvariant(reason[0]) + reason[1..];
    }

    /// <summary>Why a side is short of the minimum play, and how much more play after the change would do.</summary>
    private static (string Reason, int? MoreSessions) TooLittlePlay(ComparedPlay before, ComparedPlay after, string subject)
    {
        if (!Enough(before))
            return ($"Too little play before {subject} to compare: an on-off test or a spot test can check it", null);
        var minutesEach = (double)(before.Minutes + after.Minutes) / (before.Sessions + after.Sessions);
        var more = Math.Max(MinimumSessions - after.Sessions, (int)Math.Ceiling((MinimumMinutes - after.Minutes) / minutesEach));
        return (MorePlay(more, subject), more);
    }

    /// <summary>
    /// How much more play after the change would likely settle measures whose range reaches both past and inside the
    /// normal spread. The difference's range is about as wide as each side's put together, and only the side after the
    /// change narrows with more play, as one over the square root of its sessions. It assumes the middle stays put.
    /// </summary>
    private static (string Reason, int? MoreSessions) TooCloseToCall(IEnumerable<MeasureRange> unsettled, ComparedPlay after, string subject) =>
        MoreToSettle(unsettled, after.Sessions) is { } more
            ? (MorePlay(more, subject), more)
            : ("Too close to call from normal play: an on-off test or a spot test can settle it", null);

    /// <summary>
    /// About how many more sessions (or readings) after the change would settle these measures, or null when it is
    /// more than is worth asking for.
    /// </summary>
    internal static int? MoreToSettle(IEnumerable<MeasureRange> unsettled, int after)
    {
        var more = 1;
        foreach (var range in unsettled)
        {
            var middle = (range.DifferenceHigh + range.DifferenceLow) / 2;
            // The range settles once it is narrower than the distance from its middle to the nearest edge of the spread.
            var target = Math.Abs(Math.Abs(middle) - range.NoiseFloor!.Value);
            var beforeWidth = (range.BeforeHigh - range.BeforeLow) / 2;
            var afterWidth = (range.AfterHigh - range.AfterLow) / 2;
            var room = target * target - beforeWidth * beforeWidth;
            var needed = room <= 0 ? double.PositiveInfinity : Math.Ceiling(afterWidth * afterWidth * after / room) - after;
            if (needed > MostMoreSessions)
                return null;
            more = Math.Max(more, (int)needed);
        }
        return more;
    }

    private static string MorePlay(int sessions, string subject) =>
        $"About {sessions} more play session{(sessions == 1 ? "" : "s")} after {subject}";

    internal static double Median(double[] values)
    {
        var sorted = values.Order().ToArray();
        var middle = sorted.Length / 2;
        return sorted.Length % 2 == 1 ? sorted[middle] : (sorted[middle - 1] + sorted[middle]) / 2;
    }

    /// <summary>The value at <paramref name="share"/> of the sorted values, between the two nearest.</summary>
    internal static double Percentile(double[] sorted, double share)
    {
        if (sorted.Length == 0)
            return double.NaN;
        var at = share * (sorted.Length - 1);
        var below = (int)Math.Floor(at);
        var above = Math.Min(below + 1, sorted.Length - 1);
        return sorted[below] + (sorted[above] - sorted[below]) * (at - below);
    }

    /// <summary>A seed from the compared sessions' start times (FNV-1a), the same on every run and every PC.</summary>
    internal static int Seed(IEnumerable<DateTimeOffset> times)
    {
        var hash = 2166136261u;
        foreach (var time in times)
        {
            var ticks = time.UtcTicks;
            for (var i = 0; i < 8; i++, ticks >>= 8)
                hash = (hash ^ (byte)ticks) * 16777619u;
        }
        return unchecked((int)hash);
    }

    /// <summary>A stretch of play sessions with the same changes on, oldest first.</summary>
    /// <param name="restart">The update it started after, which keeps it from being compared with the stretch before.</param>
    /// <param name="afterTest">It started after an on-off test, which keeps it from being compared with the stretch before.</param>
    private sealed class Stretch(SessionTags tags, StartedAgain? restart, bool afterTest)
    {
        public SessionTags Tags { get; } = tags;

        public StartedAgain? Restart { get; } = restart;

        public bool AfterTest { get; } = afterTest;

        public List<PlaySession> Sessions { get; } = [];
    }

    /// <summary>The newest known Windows build, graphics driver and game version.</summary>
    internal sealed record Versions(string? Os, string? Gpu, string? Game)
    {
        public Versions With(SessionTags tags) => new(tags.OsBuild ?? Os, tags.GpuDriver ?? Gpu, tags.GameVersion ?? Game);

        /// <summary>What was updated since, in words, or null when nothing was. A version that couldn't be read is no update.</summary>
        public string? UpdateTo(SessionTags tags)
        {
            var updates = new List<string>();
            if (Updated(Os, tags.OsBuild))
                updates.Add($"Windows update to {tags.OsBuild}");
            if (Updated(Gpu, tags.GpuDriver))
                updates.Add($"graphics driver update to {tags.GpuDriver}");
            if (Updated(Game, tags.GameVersion))
                updates.Add($"game update to {tags.GameVersion}");
            if (updates.Count == 0)
                return null;
            var words = updates.Count == 1 ? updates[0] : $"{string.Join(", ", updates[..^1])} and {updates[^1]}";
            return char.ToUpperInvariant(words[0]) + words[1..];
        }

        private static bool Updated(string? was, string? now) => was is not null && now is not null && was != now;
    }

    /// <summary>
    /// What a minute is matched on: the game build, present mode, frame generation, frame cap and whether the graphics
    /// card was the limit (null when the capture couldn't tell).
    /// </summary>
    private readonly record struct Condition(string? Build, string PresentMode, bool FrameGeneration, bool Capped, bool? GpuBound)
    {
        /// <param name="matchBuild">Match the game build too; an on-off test doesn't, since its sides share every update.</param>
        public static Condition Of(PlaySession session, PlayBlock block, bool matchBuild) => new(
            matchBuild ? session.Tags?.GameVersion : null,
            block.PresentMode,
            block.GeneratedShare >= FrameGenerationShare,
            block.Capped,
            block.GpuBusyShare is null ? null : block.GpuBound);
    }
}
