namespace Elynt.Core.Measuring;

/// <summary>
/// Cuts a play session's frames as they arrive, so an hour of play never sits in memory frame by frame: the first
/// 2 minutes (loading and the first shader compiles) and gaps over a second (alt-tab, loading screens) are left out,
/// and the rest is cut into 1-minute blocks. A minute spent mostly compiling shaders is left out too, as is the last
/// part-minute. Only the measured frames' times are kept, for the session's own numbers and its frame detail.
/// </summary>
internal sealed class SessionCutter
{
    public static readonly TimeSpan WarmUp = TimeSpan.FromMinutes(2);
    public static readonly TimeSpan Gap = TimeSpan.FromSeconds(1);
    public static readonly TimeSpan Block = TimeSpan.FromMinutes(1);

    /// <summary>A frame longer than this many times the minute's average frame time is a stutter.</summary>
    private const double StutterFactor = 2.5;

    /// <summary>
    /// A minute looks capped when this share of its frames sits within <see cref="CapSpread"/> of its median frame
    /// time. An inference from how a frame cap or V-Sync paces frames; real PCs may need other values.
    /// </summary>
    private const double CapShare = 0.9;
    private const double CapSpread = 0.03;

    private readonly List<FrameRow> _block = [];
    private double _blockMs;
    private double _elapsedMs;
    private double _blockStartMs;
    private readonly List<PlayBlock> _blocks = [];
    private readonly List<(TimeSpan From, TimeSpan To)> _spans = [];
    // The measured frames: their times (the frame detail), per-frame FPS from the frames shown, and the input lag.
    private readonly List<float> _frameTimes = [];
    private readonly List<float> _shownFps = [];
    private readonly List<float> _inputLags = [];
    private int _stutters;

    /// <summary>Every frame the capture passed on, the left-out ones included.</summary>
    public int Frames { get; private set; }

    /// <summary>
    /// When each measured minute began and ended, counted in frame time from the first frame, in the order of the
    /// blocks <see cref="Finish"/> gives: what the sensor log's samples are matched to.
    /// </summary>
    public IReadOnlyList<(TimeSpan From, TimeSpan To)> Spans => _spans;

    public void Add(FrameRow frame)
    {
        Frames++;
        _elapsedMs += frame.FrameTimeMs;
        if (_elapsedMs <= WarmUp.TotalMilliseconds || frame.FrameTimeMs > Gap.TotalMilliseconds)
            return;
        if (_block.Count == 0)
            _blockStartMs = _elapsedMs - frame.FrameTimeMs;
        _block.Add(frame);
        _blockMs += frame.FrameTimeMs;
        if (_blockMs >= Block.TotalMilliseconds)
            CloseBlock();
    }

    /// <summary>The measured minutes and the session's numbers over them (null when none), and the measured frame times.</summary>
    public (IReadOnlyList<PlayBlock> Blocks, SessionTotals? Totals, IReadOnlyList<float> FrameTimes) Finish()
    {
        if (_blocks.Count == 0)
            return ([], null, []);
        var shown = _shownFps.ToArray();
        Array.Sort(shown);
        var gpu = _blocks.Where(b => b.GpuBusyShare is not null).ToList();
        var totals = new SessionTotals(
            Minutes: _blocks.Count,
            AverageFps: _frameTimes.Count * 1000 / _frameTimes.Sum(t => (double)t),
            P1Fps: Quantile(shown, 0.01),
            P01Fps: Quantile(shown, 0.001),
            StuttersPerMinute: (double)_stutters / _blocks.Count,
            InputLagMs: _inputLags.Count == 0 ? null : Median(_inputLags.Select(l => (double)l)),
            GpuBoundShare: gpu.Count == 0 ? null : (double)gpu.Count(b => b.GpuBound) / gpu.Count);
        return (_blocks, totals, _frameTimes);
    }

    /// <summary>
    /// Closes the minute in one pass over its frames, since a minute can hold thousands of them and an hour of play
    /// closes sixty.
    /// </summary>
    private void CloseBlock()
    {
        var blockMs = _blockMs;
        _blockMs = 0;
        var count = _block.Count;
        var shaderMs = 0d;
        foreach (var frame in _block)
            if (frame.ShaderCompile)
                shaderMs += frame.FrameTimeMs;
        if (shaderMs > blockMs / 2)
        {
            _block.Clear();
            return;
        }

        var averageMs = blockMs / count;
        var frameTimes = new double[count];
        var shown = new List<double>(count);
        var lags = new List<double>();
        var gpu = new List<double>();
        var cpu = new List<double>();
        var modes = new List<(string Mode, int Count)>();
        int stutters = 0, generated = 0;
        for (var i = 0; i < count; i++)
        {
            var frame = _block[i];
            frameTimes[i] = frame.FrameTimeMs;
            if (frame.DisplayedTimeMs > 0)
                shown.Add(1000 / frame.DisplayedTimeMs.Value);
            if (frame.FrameTimeMs > StutterFactor * averageMs)
                stutters++;
            if (frame.InputLagMs is { } lag)
                lags.Add(lag);
            if (frame.GpuBusyMs is { } gpuBusy && frame.FrameTimeMs > 0)
                gpu.Add(gpuBusy / frame.FrameTimeMs);
            if (frame.CpuBusyMs is { } cpuBusy)
                cpu.Add(cpuBusy);
            if (Generated(frame))
                generated++;
            var mode = 0;
            while (mode < modes.Count && modes[mode].Mode != frame.PresentMode)
                mode++;
            if (mode == modes.Count)
                modes.Add((frame.PresentMode, 1));
            else
                modes[mode] = (frame.PresentMode, modes[mode].Count + 1);
        }
        // When the capture says nothing about what was shown, every frame counts, timed by its frame time.
        if (shown.Count == 0)
            foreach (var ms in frameTimes)
                if (ms > 0)
                    shown.Add(1000 / ms);
        _block.Clear();

        var sortedTimes = Sorted(frameTimes);
        var median = MedianOfSorted(sortedTimes);
        var steady = 0;
        foreach (var ms in frameTimes)
            if (Math.Abs(ms - median) <= CapSpread * median)
                steady++;
        _spans.Add((TimeSpan.FromMilliseconds(_blockStartMs), TimeSpan.FromMilliseconds(_elapsedMs)));
        _blocks.Add(new PlayBlock(
            AverageFps: count * 1000 / blockMs,
            P1Fps: Quantile(Sorted(shown), 0.01),
            Stutters: stutters,
            InputLagMs: lags.Count == 0 ? null : Median(lags),
            GpuBusyShare: gpu.Count == 0 ? null : Median(gpu),
            CpuBusyMs: cpu.Count == 0 ? null : Median(cpu),
            PresentMode: modes.MaxBy(m => m.Count).Mode,
            GeneratedShare: (double)generated / count,
            Capped: steady >= CapShare * count));

        _stutters += stutters;
        foreach (var ms in frameTimes)
            _frameTimes.Add((float)ms);
        foreach (var fps in shown)
            _shownFps.Add((float)fps);
        foreach (var lag in lags)
            _inputLags.Add((float)lag);
    }

    private static bool Generated(FrameRow frame) =>
        frame.FrameType is { Length: > 0 } type &&
        !type.Equals("Application", StringComparison.OrdinalIgnoreCase) &&
        !type.Equals("NotSet", StringComparison.OrdinalIgnoreCase) &&
        !type.Equals("Unspecified", StringComparison.OrdinalIgnoreCase);

    /// <summary>The value below which a <paramref name="share"/> of the sorted values falls (nearest rank).</summary>
    private static double Quantile<T>(IReadOnlyList<T> sorted, double share) where T : IConvertible =>
        sorted.Count == 0 ? 0 : Convert.ToDouble(sorted[Math.Max(0, (int)Math.Ceiling(share * sorted.Count) - 1)]);

    private static double Median(IEnumerable<double> values) => MedianOfSorted(Sorted(values));

    private static double MedianOfSorted(double[] sorted)
    {
        var middle = sorted.Length / 2;
        return sorted.Length % 2 == 1 ? sorted[middle] : (sorted[middle - 1] + sorted[middle]) / 2;
    }

    /// <summary>The values in a sorted array: an hour of play is a few hundred thousand frames, sorted per minute.</summary>
    private static double[] Sorted(IEnumerable<double> values)
    {
        var sorted = values.ToArray();
        Array.Sort(sorted);
        return sorted;
    }
}
