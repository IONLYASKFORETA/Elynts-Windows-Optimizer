namespace Elynt.Core;

/// <summary>
/// The middle values every measurement uses, worked out one way everywhere: a play session's 1% lows and median input
/// lag, a minute's sensor readings, a spot test's runs, a ping series' jitter, a check's usual clock, and the bootstrap's
/// ranges (<see cref="Measuring.Bootstrap"/>). Each returns NaN when there are no values.
/// </summary>
/// <remarks>
/// A percentile is the nearest rank: the smallest value with at least that share of the values at or under it, so it
/// is always one of the values measured (the 1% low of 200 frames is the second slowest). The bootstrap's 95% ranges
/// alone interpolate (<see cref="InterpolatedPercentileOfSorted"/>), since their thousand rounds are not readings
/// themselves and their ends move smoothly that way; the two are kept apart so no verdict moves.
/// </remarks>
public static class Statistics
{
    /// <summary>The middle value, or halfway between the two middle ones when there is an even number of values.</summary>
    public static double Median(IEnumerable<double> values) => MedianOfSorted(Sorted(values));

    /// <summary>As <see cref="Median"/>, of values already sorted lowest first, without sorting them again.</summary>
    public static double MedianOfSorted(ReadOnlySpan<double> sorted)
    {
        if (sorted.Length == 0)
            return double.NaN;
        var middle = sorted.Length / 2;
        return sorted.Length % 2 == 1 ? sorted[middle] : (sorted[middle - 1] + sorted[middle]) / 2;
    }

    /// <summary>
    /// The smallest value with at least <paramref name="share"/> of the values at or under it (0.95 for the 95th
    /// percentile): the nearest rank.
    /// </summary>
    public static double Percentile(IEnumerable<double> values, double share) => PercentileOfSorted(Sorted(values), share);

    /// <summary>As <see cref="Percentile"/>, of values already sorted lowest first, without sorting them again.</summary>
    public static double PercentileOfSorted(ReadOnlySpan<double> sorted, double share) =>
        sorted.Length == 0 ? double.NaN : sorted[Math.Clamp((int)Math.Ceiling(share * sorted.Length) - 1, 0, sorted.Length - 1)];

    /// <summary>
    /// The value at <paramref name="share"/> of the way from the lowest to the highest of values sorted lowest first,
    /// between the two nearest: only for the ends of the bootstrap's 95% ranges.
    /// </summary>
    public static double InterpolatedPercentileOfSorted(ReadOnlySpan<double> sorted, double share)
    {
        if (sorted.Length == 0)
            return double.NaN;
        var at = share * (sorted.Length - 1);
        var below = (int)Math.Floor(at);
        var above = Math.Min(below + 1, sorted.Length - 1);
        return sorted[below] + (sorted[above] - sorted[below]) * (at - below);
    }

    private static double[] Sorted(IEnumerable<double> values)
    {
        var sorted = values.ToArray();
        Array.Sort(sorted);
        return sorted;
    }
}
