namespace Elynt.Core.Measuring;

/// <summary>One frame of a game, as the frame capture (PresentMon) reports it. Times are in milliseconds.</summary>
/// <param name="FrameTimeMs">Time since the game's previous frame (PresentMon's FrameTime).</param>
/// <param name="DisplayedTimeMs">How long the frame stayed on screen, or null when it was never shown (or the capture can't tell).</param>
/// <param name="GpuBusyMs">Time the graphics card spent working for the game on this frame, when the capture can tell.</param>
/// <param name="CpuBusyMs">Time the CPU spent on the frame before handing it over.</param>
/// <param name="InputLagMs">
/// Input lag: the PC latency a game built with NVIDIA Reflex reports, when it was read, else the capture's estimate
/// from the earliest mouse click that fed this frame to the frame being shown. Null when neither applies.
/// </param>
/// <param name="PresentMode">How the frame reached the screen, e.g. "Hardware: Independent Flip".</param>
/// <param name="FrameType">
/// Who made the frame: "Application" for the game itself, else the driver or SDK that generated it (frame generation).
/// Null when the capture doesn't say.
/// </param>
/// <param name="ShaderCompile">
/// The game was compiling shaders for this frame. PresentMon's console tool doesn't report this, so a real capture
/// leaves it false.
/// </param>
public sealed record FrameRow(
    double FrameTimeMs,
    double? DisplayedTimeMs = null,
    double? GpuBusyMs = null,
    double? CpuBusyMs = null,
    double? InputLagMs = null,
    string PresentMode = "",
    string? FrameType = null,
    bool ShaderCompile = false);

/// <summary>
/// Captures a running game's frames from Windows' own graphics events (PresentMon), without touching the game. The
/// service runs it; nothing is drawn over the game.
/// </summary>
public interface IFrameCapture
{
    /// <summary>
    /// Starts capturing one game process. Each frame goes to <paramref name="frame"/>, in order, on the capture's own
    /// thread. Any exception means the capture couldn't start, and its message says why in plain words.
    /// </summary>
    /// <param name="trackPcLatency">Also read PC latency, which only games built with NVIDIA Reflex report.</param>
    IFrameRecording Start(int processId, bool trackPcLatency, Action<FrameRow> frame);
}

/// <summary>A capture under way. Disposing it stops the capture if it is still running.</summary>
public interface IFrameRecording : IDisposable
{
    /// <summary>
    /// Completes once the capture has ended and passed on its last frame: with null when it ran until the game closed,
    /// otherwise with why it stopped early, in plain words.
    /// </summary>
    Task<string?> Ended { get; }
}
