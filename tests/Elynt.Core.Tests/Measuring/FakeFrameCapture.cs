using Elynt.Core.Measuring;

namespace Elynt.Core.Tests.Measuring;

/// <summary>
/// A frame capture that plays scripted frames for each game process it is started on, in the order they were
/// scripted, as PresentMon would read them. It can also fail to start, or stop early, with a reason. The sample PC
/// plays its games through it too.
/// </summary>
public sealed class FakeFrameCapture : IFrameCapture
{
    private readonly Queue<Script> _scripts = new();
    private Action<FrameRow>? _playing;

    /// <summary>Every start asked for: the process and whether PC latency was to be read.</summary>
    public List<(int ProcessId, bool TrackPcLatency)> Starts { get; } = [];

    /// <summary>The next capture plays these frames, then ends: by itself when the game closes, or early with a reason.</summary>
    public void Next(IEnumerable<FrameRow> frames, string? stopsEarly = null) => _scripts.Enqueue(new(frames, stopsEarly, null));

    /// <summary>The next capture can't start, for this reason.</summary>
    public void FailNext(string reason) => _scripts.Enqueue(new([], null, reason));

    /// <summary>The game started last plays these frames too, now: a game still running, frame by frame.</summary>
    public void Play(IEnumerable<FrameRow> frames)
    {
        var playing = _playing ?? throw new InvalidOperationException("No capture has started.");
        foreach (var row in frames)
            playing(row);
    }

    public IFrameRecording Start(int processId, bool trackPcLatency, Action<FrameRow> frame)
    {
        Starts.Add((processId, trackPcLatency));
        _playing = frame;
        var script = _scripts.Count > 0 ? _scripts.Dequeue() : new Script([], null, null);
        if (script.CantStart is { } reason)
            throw new InvalidOperationException(reason);
        foreach (var row in script.Frames)
            frame(row);
        return new Recording(script.StopsEarly);
    }

    /// <summary>
    /// Frames at a steady rate for a stretch of play, each shown on screen for its frame time. <paramref name="shape"/>
    /// changes each frame (its index, the frame) to script the rest: GPU Busy, clicks, the present mode.
    /// </summary>
    public static IEnumerable<FrameRow> Steady(double fps, TimeSpan length, Func<int, FrameRow, FrameRow>? shape = null)
    {
        var frameMs = 1000 / fps;
        var count = (int)Math.Round(length.TotalMilliseconds / frameMs);
        for (var i = 0; i < count; i++)
        {
            var row = new FrameRow(frameMs, DisplayedTimeMs: frameMs, PresentMode: "Hardware: Independent Flip", FrameType: "Application");
            yield return shape is null ? row : shape(i, row);
        }
    }

    /// <summary>
    /// A whole play session: 2 minutes of warm-up at 25 FPS (left out), then <paramref name="length"/> of uncapped play
    /// at about <paramref name="fps"/>, its frame times swinging 5% either way, with 1 frame in 50 slowed to
    /// <paramref name="lows"/> FPS, which makes them the 1% lows. A second more is played, so every minute of
    /// <paramref name="length"/> is measured. <paramref name="shape"/> changes each played frame (its index, the frame).
    /// </summary>
    public static IEnumerable<FrameRow> Session(double fps, double lows, TimeSpan length, Func<int, FrameRow, FrameRow>? shape = null)
    {
        foreach (var warmUp in Steady(25, TimeSpan.FromMinutes(2)))
            yield return warmUp;
        var frameMs = 1000 / fps;
        var played = 0d;
        for (var i = 0; played < length.TotalMilliseconds + 1000; i++)
        {
            var ms = i % 50 == 25 ? 1000 / lows : i % 2 == 0 ? frameMs * 0.95 : frameMs * 1.05;
            var row = new FrameRow(ms, DisplayedTimeMs: ms, PresentMode: "Hardware: Independent Flip", FrameType: "Application");
            row = shape is null ? row : shape(i, row);
            played += row.FrameTimeMs;
            yield return row;
        }
    }

    /// <summary>One frame that took <paramref name="length"/>: a gap, such as an alt-tab or a loading screen.</summary>
    public static IEnumerable<FrameRow> Gap(TimeSpan length) =>
        [new FrameRow(length.TotalMilliseconds, DisplayedTimeMs: length.TotalMilliseconds, PresentMode: "Hardware: Independent Flip")];

    private sealed record Script(IEnumerable<FrameRow> Frames, string? StopsEarly, string? CantStart);

    /// <summary>A capture that has already played its frames and ended, as PresentMon does once the game closes.</summary>
    private sealed class Recording(string? stopsEarly) : IFrameRecording
    {
        public Task<string?> Ended { get; } = Task.FromResult(stopsEarly);

        public void Dispose() { }
    }
}
