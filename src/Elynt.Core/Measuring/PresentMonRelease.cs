namespace Elynt.Core.Measuring;

/// <summary>
/// The PresentMon release the app bundles (Intel's console tool, MIT; see THIRD-PARTY-NOTICES.md), pinned by its
/// SHA-256, and how the service runs it.
/// </summary>
public static class PresentMonRelease
{
    public const string Version = "2.6.0";

    public const string FileName = "PresentMon-2.6.0-x64.exe";

    /// <summary>The SHA-256 of the official release download, in hex. The service runs no file that doesn't match it.</summary>
    public const string Sha256 = "B2A706BC6AD475749E3B7E3409263AA1E6906D45BDCF993F6DBC0F660188F1AF";

    /// <summary>
    /// The app's own trace session name. Other tools (CapFrameX, FrameView, overlays) run PresentMon under their own
    /// names, and only this one is ever stopped.
    /// </summary>
    public const string SessionName = "ElyntPresentMon";

    /// <summary>
    /// Captures one game process to standard output until it closes: frame types for frame generation, input for the
    /// click-to-photon estimate, and PC latency only for a game built with NVIDIA Reflex. A session of ours left behind
    /// by a crash is stopped first.
    /// </summary>
    public static IReadOnlyList<string> Arguments(int processId, bool trackPcLatency) =>
    [
        "--process_id", processId.ToString(System.Globalization.CultureInfo.InvariantCulture),
        "--output_stdout",
        "--no_console_stats",
        "--qpc_time_ms",
        "--session_name", SessionName,
        "--stop_existing_session",
        "--terminate_on_proc_exit",
        "--track_frame_type",
        .. trackPcLatency ? ["--track_pc_latency"] : Array.Empty<string>(),
    ];

    /// <summary>Stops the app's own trace session, if one is still running, then exits.</summary>
    public static IReadOnlyList<string> StopArguments { get; } = ["--session_name", SessionName, "--terminate_existing_session"];
}
