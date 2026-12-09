using Elynt.Core.Checks;

namespace Elynt.App;

/// <summary>
/// Every mouse's reports as the window receives them, for the mouse polling test. Windows doesn't say a mouse's rate,
/// and a report carries no time of its own, so the window listens to Raw Input and stamps each report as it reads it.
/// </summary>
public interface IMouseInput
{
    /// <summary>Starts listening to every mouse. Throws, saying why in plain words, when Windows won't send mouse reports.</summary>
    IMouseListening Listen();
}

/// <summary>No mouse input to listen to, for a page built without a window; the mouse polling test says so.</summary>
public sealed class NoMice : IMouseInput
{
    public static NoMice Instance { get; } = new();

    public IMouseListening Listen() => throw new InvalidOperationException("this window has no mouse input to listen to.");
}

/// <summary>Mouse reports being collected. Disposing it stops listening.</summary>
public interface IMouseListening : IDisposable
{
    /// <summary>Stops listening and returns every report since listening started, in order, with each mouse's name.</summary>
    MouseRecording Stop();
}

/// <summary>One mouse report, as the window read it.</summary>
/// <param name="Device">The mouse that sent it (Raw Input's device handle); 0 for input from no device, such as a remote desktop's.</param>
/// <param name="Ticks">When the window read it, in the performance counter's ticks. Reports read together share one.</param>
public readonly record struct MouseReport(nint Device, long Ticks);

/// <summary>Every report from the test's two seconds.</summary>
/// <param name="Reports">Each report, in the order read.</param>
/// <param name="Names">Each mouse's name, as Windows gives it.</param>
/// <param name="TicksPerSecond">The performance counter's ticks a second.</param>
public sealed record MouseRecording(IReadOnlyList<MouseReport> Reports, IReadOnlyDictionary<nint, string> Names, long TicksPerSecond);

/// <summary>
/// The mouse polling test's maths: each mouse's rate from the median gap between its reports, so the moments the hand
/// slows or turns don't lower it. At 1000 Hz and above the window reads reports in batches; a batch's reports count as
/// spread evenly over the time since the batch before.
/// </summary>
public static class MousePolling
{
    /// <summary>How long the user moves the mouse.</summary>
    public static readonly TimeSpan Length = TimeSpan.FromSeconds(2);

    /// <summary>A mouse with fewer reports than this was hardly moved, so its rate can't be told.</summary>
    public const int FewestReports = 20;

    /// <summary>
    /// Under this, a game sees movement late: at 125 Hz up to 8 ms after it happens, at 1000 Hz under 1 ms (inference,
    /// from the gap between reports).
    /// </summary>
    public const double LowUnderHz = 500;

    /// <summary>The rates mice offer. A measured rate within a tenth of one is that rate, as a busy window's timing wobbles.</summary>
    private static readonly double[] Usual = [125, 250, 500, 1000, 2000, 4000, 8000];

    public static bool IsLow(double hz) => hz < LowUnderHz;

    /// <summary>Each mouse that moved, the one with the most reports first, with its rate or null when it sent too few.</summary>
    public static MousePollingResult Measure(MouseRecording recording, DateTimeOffset ranAt) => new(
        ranAt,
        [.. recording.Reports
            .Where(report => report.Device != 0)
            .GroupBy(report => report.Device)
            .Select(mouse => new MouseRate(
                recording.Names.TryGetValue(mouse.Key, out var name) ? name : "A mouse",
                Rate([.. mouse.Select(report => report.Ticks)], recording.TicksPerSecond),
                mouse.Count()))
            .OrderByDescending(mouse => mouse.Reports)]);

    /// <summary>Reports a second from the median gap, rounded to a usual rate when it is near one; null with too few reports.</summary>
    private static double? Rate(IReadOnlyList<long> ticks, long ticksPerSecond)
    {
        if (ticks.Count < FewestReports)
            return null;
        var gaps = new List<double>(ticks.Count);
        var (batchStart, previous) = (0, ticks[0]);
        for (var i = 1; i <= ticks.Count; i++)
        {
            if (i < ticks.Count && ticks[i] == ticks[batchStart])
                continue;
            // A batch from batchStart to i shares one stamp: its reports came over the time since the batch before.
            if (batchStart > 0)
            {
                var size = i - batchStart;
                gaps.AddRange(Enumerable.Repeat((double)(ticks[batchStart] - previous) / size, size));
            }
            previous = ticks[batchStart];
            batchStart = i;
        }
        if (gaps.Count == 0)
            return null;
        gaps.Sort();
        var median = gaps.Count % 2 == 1 ? gaps[gaps.Count / 2] : (gaps[gaps.Count / 2 - 1] + gaps[gaps.Count / 2]) / 2;
        if (median <= 0)
            return null;
        var hz = ticksPerSecond / median;
        var usual = Usual.MinBy(rate => Math.Abs(rate - hz));
        return Math.Abs(usual - hz) <= usual / 10 ? usual : Math.Round(hz);
    }
}
