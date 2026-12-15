using Elynt.Core.Checks;

namespace Elynt.App.Tests;

/// <summary>
/// The mouse polling test's maths: two seconds of Raw Input reports, stamped by the window as it reads them, turned
/// into each mouse's rate from the median gap between its reports. Reports read together in one batch share a stamp.
/// </summary>
public sealed class MousePollingTests
{
    /// <summary>The performance counter's ticks a second, as Windows' usually is.</summary>
    private const long TicksPerSecond = 10_000_000;

    private static readonly DateTimeOffset RanAt = new(2026, 12, 9, 19, 0, 0, TimeSpan.Zero);

    private static readonly nint Gaming = 0x1001;
    private static readonly nint Office = 0x1002;

    private static readonly Dictionary<nint, string> Names = new()
    {
        [Gaming] = "Logitech G502 HERO Gaming Mouse",
        [Office] = "Microsoft Basic Optical Mouse",
    };

    /// <summary>
    /// <paramref name="count"/> reports from <paramref name="device"/>, <paramref name="hz"/> a second from
    /// <paramref name="startTicks"/>, each a little early or late as a busy window reads them.
    /// </summary>
    private static IEnumerable<MouseReport> Reports(nint device, double hz, int count, long startTicks = 0, double jitter = 0.02)
    {
        var gap = TicksPerSecond / hz;
        for (var i = 0; i < count; i++)
            yield return new MouseReport(device, startTicks + (long)(gap * i + (i % 2 == 0 ? -1 : 1) * jitter * gap));
    }

    private static MousePollingResult Measure(params IEnumerable<MouseReport>[] reports) =>
        MousePolling.Measure(new MouseRecording([.. reports.SelectMany(r => r).OrderBy(r => r.Ticks)], Names, TicksPerSecond), RanAt);

    [Theory]
    [InlineData(125, 250)]
    [InlineData(500, 1000)]
    [InlineData(1000, 2000)]
    [InlineData(8000, 16000)]
    public void A_mouse_moved_for_two_seconds_shows_its_rate_from_the_median_gap(double hz, int count)
    {
        var result = Measure(Reports(Gaming, hz, count));

        var mouse = Assert.Single(result.Mice);
        Assert.Equal(("Logitech G502 HERO Gaming Mouse", hz, count), (mouse.Name, mouse.Hz, mouse.Reports));
        Assert.Equal(RanAt, result.RanAt);
    }

    [Fact]
    public void Pauses_while_the_hand_turns_dont_lower_the_rate()
    {
        // Moving, a quarter-second still, then moving again: the median ignores the one long gap.
        var result = Measure(Reports(Gaming, 1000, 800), Reports(Gaming, 1000, 800, startTicks: TicksPerSecond * 105 / 100));

        Assert.Equal(1000, Assert.Single(result.Mice).Hz);
    }

    [Fact]
    public void Each_mouse_is_kept_apart_the_one_with_the_most_reports_first()
    {
        var result = Measure(Reports(Office, 125, 250), Reports(Gaming, 1000, 2000));

        Assert.Equal(
            [("Logitech G502 HERO Gaming Mouse", (double?)1000, 2000), ("Microsoft Basic Optical Mouse", 125, 250)],
            result.Mice.Select(m => (m.Name, m.Hz, m.Reports)));
    }

    [Fact]
    public void Reports_read_together_in_one_batch_count_as_spread_over_the_time_since_the_last_batch()
    {
        // At 8000 Hz the window reads them eight at a time, each batch a millisecond after the last.
        var batches = Enumerable.Range(0, 2000).SelectMany(batch => Enumerable.Repeat(new MouseReport(Gaming, batch * TicksPerSecond / 1000), 8));

        Assert.Equal(8000, Assert.Single(Measure(batches).Mice).Hz);
    }

    [Fact]
    public void A_rate_near_none_of_the_usual_ones_shows_as_measured()
    {
        // A wireless mouse saving power.
        Assert.Equal(830, Assert.Single(Measure(Reports(Gaming, 830, 1660, jitter: 0)).Mice).Hz);
    }

    [Fact]
    public void A_mouse_that_sent_too_few_reports_cant_tell()
    {
        var result = Measure(Reports(Gaming, 1000, 2000), Reports(Office, 125, 12, startTicks: TicksPerSecond / 2));

        Assert.Equal([(double?)1000, null], result.Mice.Select(m => m.Hz));
        Assert.Equal(12, result.Mice[1].Reports);
    }

    [Fact]
    public void Input_from_no_device_such_as_a_remote_desktop_is_left_out()
    {
        var result = Measure(Reports(Gaming, 1000, 2000), Reports(0, 1000, 2000));

        Assert.Equal(["Logitech G502 HERO Gaming Mouse"], result.Mice.Select(m => m.Name));
    }

    [Theory]
    [InlineData(125, true)]
    [InlineData(250, true)]
    [InlineData(500, false)]
    [InlineData(1000, false)]
    public void A_rate_under_500_Hz_is_low(double hz, bool low) => Assert.Equal(low, MousePolling.IsLow(hz));
}
