using Elynt.Core.Measuring;

namespace Elynt.Core.Tests.Measuring;

/// <summary>
/// The middle values every measurement uses: medians, the nearest-rank percentile (1% lows, jitter, a usual clock) and
/// the interpolated one the bootstrap's 95% ranges use, then the bootstrap itself and the A/A spread, on worked numbers.
/// </summary>
public sealed class StatisticsTests
{
    [Fact]
    public void A_median_is_the_middle_value_or_halfway_between_the_two_middle_ones()
    {
        Assert.Equal(2, Statistics.Median([3, 1, 2]));
        Assert.Equal(2.5, Statistics.Median([4, 1, 3, 2]));
        Assert.Equal(7, Statistics.Median([7]));
        Assert.Equal(2.5, Statistics.MedianOfSorted([1, 2, 3, 4]));
        Assert.True(double.IsNaN(Statistics.Median([])));
    }

    [Fact]
    public void A_percentile_is_the_smallest_value_with_that_share_at_or_under_it()
    {
        double[] tens = [10, 9, 8, 7, 6, 5, 4, 3, 2, 1];

        Assert.Equal((10.0, 9.0, 5.0, 1.0, 1.0), (
            Statistics.Percentile(tens, 0.95),
            Statistics.Percentile(tens, 0.9),
            Statistics.Percentile(tens, 0.5),
            Statistics.Percentile(tens, 0.01),
            Statistics.Percentile(tens, 0)));
        // The 1% low of 200 frames is the second slowest.
        Assert.Equal(2, Statistics.PercentileOfSorted([.. Enumerable.Range(1, 200).Select(i => (double)i)], 0.01));
        Assert.True(double.IsNaN(Statistics.Percentile([], 0.5)));
    }

    [Fact]
    public void An_interpolated_percentile_lies_between_the_two_nearest_values()
    {
        double[] sorted = [1, 2, 3, 4];

        Assert.Equal(2.5, Statistics.InterpolatedPercentileOfSorted(sorted, 0.5), 9);
        Assert.Equal(1.075, Statistics.InterpolatedPercentileOfSorted(sorted, 0.025), 9);
        Assert.Equal(3.925, Statistics.InterpolatedPercentileOfSorted(sorted, 0.975), 9);
        Assert.Equal(4, Statistics.InterpolatedPercentileOfSorted(sorted, 1));
        Assert.True(double.IsNaN(Statistics.InterpolatedPercentileOfSorted([], 0.5)));
    }

    [Fact]
    public void The_bootstrap_ranges_each_measure_and_leaves_out_one_a_side_never_had()
    {
        // Two measures: the first steady at 100 before and 110 after, the second with no values after.
        double[][] steadyBefore = [[100, 100], [100], [100, 100, 100]];
        double[][] steadyAfter = [[110], [110, 110], [110]];
        double[][] some = [[5], [6], [7]];
        double[][] none = [[], [], []];

        var ranges = Bootstrap.Ranges([steadyBefore, some], [steadyAfter, none], new Random(1));

        Assert.Equal(new MeasureRange(100, 100, 100, 110, 110, 110, 10, 10), ranges[0]);
        Assert.Null(ranges[1]);
    }

    [Fact]
    public void The_bootstrap_range_of_a_difference_holds_the_difference_of_the_medians()
    {
        double[][] before = [[96], [100], [104], [98], [102]];
        double[][] after = [[106], [110], [114], [108], [112]];

        var range = Bootstrap.Ranges([before], [after], new Random(7))[0]!;

        Assert.Equal((100.0, 110.0), (range.Before, range.After));
        Assert.InRange(10, range.DifferenceLow, range.DifferenceHigh);
        Assert.InRange(range.BeforeLow, 96, 100);
        Assert.InRange(range.BeforeHigh, 100, 104);
    }

    [Fact]
    public void The_normal_spread_is_how_far_the_second_half_of_the_play_before_sits_from_the_first()
    {
        var (first, second) = Bootstrap.Halves([1, 2, 3, 4, 5]);

        Assert.Equal([1, 2], first);
        Assert.Equal([3, 4, 5], second);
        Assert.Equal(0.1, Bootstrap.Spread([100, 100], [110, 110]), 9);
        Assert.Equal(0.1, Bootstrap.Spread([100], [90]), 9);
        Assert.Equal(0, Bootstrap.Spread([0, 0], [5]));
    }
}
