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
    private readonly List<PlayBlock> _blocks = [];
    // The measured frames: their times (the frame detail), per-frame FPS from the frames shown, and the input lag.
    private readonly List<float> _frameTimes = [];
    private readonly List<float> _shownFps = [];
    private readonly List<float> _inputLags = [];
    private int _stutters;

    /// <summary>Every frame the capture passed on, the left-out ones included.</summary>
    public int Frames { get; private set; }

    public void Add(FrameRow frame)
    {
        Frames++;
        _elapsedMs += frame.FrameTimeMs;
        if (_elapsedMs <= WarmUp.TotalMilliseconds || frame.FrameTimeMs > Gap.TotalMilliseconds)
            return;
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
        var shown = _shownFps.Order().ToList();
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

    private void CloseBlock()
    {
        var frames = _block.ToList();
        var blockMs = _blockMs;
        _block.Clear();
        _blockMs = 0;
        if (frames.Where(f => f.ShaderCompile).Sum(f => f.FrameTimeMs) > blockMs / 2)
            return;

        var averageMs = blockMs / frames.Count;
        var shown = ShownFps(frames);
        var stutters = frames.Count(f => f.FrameTimeMs > StutterFactor * averageMs);
        var lags = frames.Where(f => f.ClickToPhotonMs is not null).Select(f => f.ClickToPhotonMs!.Value).ToList();
        var gpu = frames.Where(f => f.GpuBusyMs is not null && f.FrameTimeMs > 0).Select(f => f.GpuBusyMs!.Value / f.FrameTimeMs).ToList();
        var cpu = frames.Where(f => f.CpuBusyMs is not null).Select(f => f.CpuBusyMs!.Value).ToList();
        var median = Median(frames.Select(f => f.FrameTimeMs));
        _blocks.Add(new PlayBlock(
            AverageFps: frames.Count * 1000 / blockMs,
            P1Fps: Quantile(shown.Order().ToList(), 0.01),
            Stutters: stutters,
            InputLagMs: lags.Count == 0 ? null : Median(lags),
            GpuBusyShare: gpu.Count == 0 ? null : Median(gpu),
            CpuBusyMs: cpu.Count == 0 ? null : Median(cpu),
            PresentMode: frames.GroupBy(f => f.PresentMode).MaxBy(g => g.Count())!.Key,
            GeneratedShare: (double)frames.Count(Generated) / frames.Count,
            Capped: frames.Count(f => Math.Abs(f.FrameTimeMs - median) <= CapSpread * median) >= CapShare * frames.Count));

        _stutters += stutters;
        _frameTimes.AddRange(frames.Select(f => (float)f.FrameTimeMs));
        _shownFps.AddRange(shown.Select(fps => (float)fps));
        _inputLags.AddRange(lags.Select(l => (float)l));
    }

    /// <summary>
    /// Per-frame FPS from the frames that were shown, timed by how long each stayed on screen. When the capture says
    /// nothing about what was shown, every frame counts, timed by its frame time.
    /// </summary>
    private static List<double> ShownFps(List<FrameRow> frames)
    {
        var shown = frames.Where(f => f.DisplayedTimeMs > 0).Select(f => 1000 / f.DisplayedTimeMs!.Value).ToList();
        return shown.Count > 0 ? shown : frames.Where(f => f.FrameTimeMs > 0).Select(f => 1000 / f.FrameTimeMs).ToList();
    }

    private static bool Generated(FrameRow frame) =>
        frame.FrameType is { Length: > 0 } type &&
        !type.Equals("Application", StringComparison.OrdinalIgnoreCase) &&
        !type.Equals("NotSet", StringComparison.OrdinalIgnoreCase) &&
        !type.Equals("Unspecified", StringComparison.OrdinalIgnoreCase);

    /// <summary>The value below which a <paramref name="share"/> of the sorted values falls (nearest rank).</summary>
    private static double Quantile<T>(IReadOnlyList<T> sorted, double share) where T : IConvertible =>
        sorted.Count == 0 ? 0 : Convert.ToDouble(sorted[Math.Max(0, (int)Math.Ceiling(share * sorted.Count) - 1)]);

    private static double Median(IEnumerable<double> values)
    {
        var sorted = values.Order().ToList();
        var middle = sorted.Count / 2;
        return sorted.Count % 2 == 1 ? sorted[middle] : (sorted[middle - 1] + sorted[middle]) / 2;
    }
}
