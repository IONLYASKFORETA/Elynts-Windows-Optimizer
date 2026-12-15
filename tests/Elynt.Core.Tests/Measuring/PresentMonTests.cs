using System.Security.Cryptography;
using Elynt.Core.Measuring;

namespace Elynt.Core.Tests.Measuring;

/// <summary>
/// The bundled PresentMon: the committed file is the pinned release, the service only runs a copy that matches it, and
/// its CSV output becomes frames. PresentMon itself is never run here.
/// </summary>
public sealed class PresentMonTests : IDisposable
{
    private static readonly string Bundled = Path.Combine(AppContext.BaseDirectory, "presentmon");
    private readonly string _root = Path.Combine(Path.GetTempPath(), "elynt-presentmon-" + Guid.NewGuid().ToString("N"));

    private string ProtectedFolder => Path.Combine(_root, "tools", "presentmon");

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public void The_bundled_PresentMon_is_the_pinned_release()
    {
        var file = Path.Combine(Bundled, PresentMonRelease.FileName);

        Assert.True(File.Exists(file), $"{PresentMonRelease.FileName} should be in third-party/presentmon.");
        Assert.Equal(PresentMonRelease.Sha256, Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file))), ignoreCase: true);
    }

    [Fact]
    public void It_runs_under_our_own_session_name_and_stops_only_that_one()
    {
        var arguments = PresentMonRelease.Arguments(4321, trackPcLatency: false);

        Assert.Equal(["--process_id", "4321"], arguments.SkipWhile(a => a != "--process_id").Take(2));
        Assert.Equal(["--session_name", "ElyntPresentMon"], arguments.SkipWhile(a => a != "--session_name").Take(2));
        Assert.Contains("--stop_existing_session", arguments);
        Assert.Contains("--output_stdout", arguments);
        Assert.Contains("--terminate_on_proc_exit", arguments);
        Assert.Contains("--track_frame_type", arguments);
        Assert.DoesNotContain("--track_pc_latency", arguments);
        Assert.Contains("--track_pc_latency", PresentMonRelease.Arguments(4321, trackPcLatency: true));

        Assert.Equal(["--session_name", "ElyntPresentMon", "--terminate_existing_session"], PresentMonRelease.StopArguments);
    }

    [Fact]
    public void The_tool_copies_the_bundled_file_into_the_protected_folder_and_checks_it()
    {
        var tool = new PresentMonTool(Bundled, ProtectedFolder);

        var path = tool.Prepare();

        Assert.Equal(Path.Combine(ProtectedFolder, PresentMonRelease.FileName), path);
        Assert.Equal(File.ReadAllBytes(Path.Combine(Bundled, PresentMonRelease.FileName)), File.ReadAllBytes(path));
    }

    [Fact]
    public void A_protected_copy_that_no_longer_matches_is_replaced_before_the_next_start()
    {
        var tool = new PresentMonTool(Bundled, ProtectedFolder);
        var path = tool.Prepare();
        File.WriteAllText(path, "swapped");

        Assert.Equal(path, tool.Prepare());

        Assert.Equal(PresentMonRelease.Sha256, Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))), ignoreCase: true);
    }

    [Fact]
    public void A_bundled_file_that_doesnt_match_the_pinned_hash_is_never_copied()
    {
        var bundled = Path.Combine(_root, "bundled");
        Directory.CreateDirectory(bundled);
        File.WriteAllText(Path.Combine(bundled, PresentMonRelease.FileName), "not PresentMon");

        var error = Assert.Throws<InvalidOperationException>(() => new PresentMonTool(bundled, ProtectedFolder).Prepare());

        Assert.Contains("doesn't match", error.Message);
        Assert.False(File.Exists(Path.Combine(ProtectedFolder, PresentMonRelease.FileName)));
    }

    [Fact]
    public void A_missing_bundled_file_says_so()
    {
        var error = Assert.Throws<InvalidOperationException>(
            () => new PresentMonTool(Path.Combine(_root, "nowhere"), ProtectedFolder).Prepare());

        Assert.Contains("missing", error.Message);
    }

    [Fact]
    public void Rows_are_read_by_their_column_names_and_NA_is_nothing()
    {
        var csv = new PresentMonCsv();

        Assert.Null(csv.Read("warning: --no_console_stats added because stdout does not support statistics reporting."));
        Assert.Null(csv.Read(
            "Application,ProcessID,SwapChainAddress,PresentRuntime,SyncInterval,PresentFlags,AllowsTearing,PresentMode,FrameType," +
            "CPUStartTime,MsBetweenSimulationStart,MsBetweenPresents,MsBetweenDisplayChange,MsInPresentAPI,MsRenderPresentLatency," +
            "MsUntilDisplayed,MsPCLatency,FrameTime,CPUBusy,CPUWait,GPULatency,GPUTime,GPUBusy,GPUWait,DisplayLatency," +
            "DisplayedTime,AnimationError,AnimationTime,MsFlipDelay,AllInputToPhotonLatency,ClickToPhotonLatency"));

        var row = csv.Read(
            "game.exe,4321,0x1,DXGI,0,0,1,Hardware: Independent Flip,Application," +
            "1234.5,NA,7.1,6.9,0.1,1.2,9.0,NA,6.94,5.5,1.4,0.3,6.1,6.25,0.6,12.5,6.95,0.0,1.0,0.2,NA,18.75");

        Assert.Equal(new FrameRow(6.94, DisplayedTimeMs: 6.95, GpuBusyMs: 6.25, CpuBusyMs: 5.5, InputLagMs: 18.75,
            PresentMode: "Hardware: Independent Flip", FrameType: "Application"), row);

        var dropped = csv.Read(
            "game.exe,4321,0x1,DXGI,0,0,1,Composed: Flip,NA," +
            "1241.4,NA,6.9,NA,0.1,1.2,NA,NA,6.90,5.4,1.5,0.3,6.0,6.2,0.7,NA,NA,NA,NA,NA,NA,NA");

        Assert.Equal(new FrameRow(6.9, GpuBusyMs: 6.2, CpuBusyMs: 5.4, PresentMode: "Composed: Flip"), dropped);
    }

    [Fact]
    public void Reflex_PC_latency_is_the_input_lag_when_the_game_reports_it()
    {
        var csv = new PresentMonCsv();
        csv.Read("Application,PresentMode,FrameType,MsPCLatency,FrameTime,DisplayedTime,ClickToPhotonLatency");

        Assert.Equal(14.5, csv.Read("game.exe,Hardware: Independent Flip,Application,14.5,6.9,6.9,22.0")!.InputLagMs);
        Assert.Equal(22.0, csv.Read("game.exe,Hardware: Independent Flip,Application,NA,6.9,6.9,22.0")!.InputLagMs);
    }

    [Fact]
    public void Older_column_names_are_read_too()
    {
        var csv = new PresentMonCsv();
        csv.Read("Application,ProcessID,PresentMode,MsBetweenPresents,MsBetweenDisplayChange,MsCPUBusy,MsGPUBusy,MsClickToPhotonLatency");

        Assert.Equal(
            new FrameRow(16.7, DisplayedTimeMs: 16.6, GpuBusyMs: 12.0, CpuBusyMs: 8.0, InputLagMs: 30.0, PresentMode: "Composed: Flip"),
            csv.Read("game.exe,4321,Composed: Flip,16.7,16.6,8.0,12.0,30.0"));
    }

    [Fact]
    public void A_row_that_doesnt_fit_the_header_is_skipped()
    {
        var csv = new PresentMonCsv();
        csv.Read("Application,PresentMode,FrameTime");

        Assert.Null(csv.Read("game.exe,Composed: Flip"));
        Assert.Null(csv.Read("game.exe,Composed: Flip,NA"));
        Assert.NotNull(csv.Read("game.exe,Composed: Flip,7.0"));
    }
}
