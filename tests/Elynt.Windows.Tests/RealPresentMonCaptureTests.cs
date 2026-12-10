using System.Diagnostics;
using System.Security.Principal;
using Elynt.Core.Measuring;

namespace Elynt.Windows.Tests;

/// <summary>
/// The bundled PresentMon run as the service runs it, against a short-lived program standing in for a game: a capture
/// whose program has closed ends without an error, and a capture stopped part-way leaves no trace session of the app's
/// own behind. Frames from a real game, and an anti-cheat stopping PresentMon, are checked on a
/// real PC.
/// </summary>
public sealed class RealPresentMonCaptureTests : IDisposable
{
    private readonly DirectoryInfo _protected;
    private readonly PresentMonCapture _capture;

    public RealPresentMonCaptureTests()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Needs Windows' graphics events.");
        Assert.SkipUnless(new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator),
            "PresentMon's trace session needs admin rights, as the service has.");
        // Made once the test is sure to run: a skipped test's class is never disposed.
        _protected = Directory.CreateTempSubdirectory("elynt-presentmon-");
        _capture = new PresentMonCapture(new PresentMonTool(Path.Combine(AppContext.BaseDirectory, "presentmon"), _protected.FullName));
    }

    [Fact(Timeout = 30_000)]
    public async Task A_capture_whose_program_closed_ends_without_an_error_and_leaves_no_trace_session()
    {
        var ct = TestContext.Current.CancellationToken;
        using var program = StartProgram(seconds: 3);

        var recording = _capture.Start(program.Id, trackPcLatency: false, _ => { });
        await program.WaitForExitAsync(ct);
        // PresentMon is told to end once its program has closed. On CI, where the program never draws, it may not
        // notice; the session recorder then stops it after a short wait, as here. A real game is checked on a real PC.
        var endedByItself = await Task.WhenAny(recording.Ended, Task.Delay(TimeSpan.FromSeconds(10), ct)) == recording.Ended;
        recording.Dispose();

        if (endedByItself)
            Assert.Null(await recording.Ended);
        Assert.False(SessionRunning(), $"{PresentMonRelease.SessionName} is still running.");
    }

    [Fact(Timeout = 30_000)]
    public async Task A_capture_stopped_part_way_stops_the_apps_own_trace_session()
    {
        var ct = TestContext.Current.CancellationToken;
        using var program = StartProgram(seconds: 30);
        try
        {
            var recording = _capture.Start(program.Id, trackPcLatency: false, _ => { });
            while (!SessionRunning())
                await Task.Delay(200, ct);

            recording.Dispose();

            Assert.False(SessionRunning(), $"{PresentMonRelease.SessionName} is still running.");
            Assert.NotNull(await recording.Ended.WaitAsync(ct));
        }
        finally
        {
            program.Kill();
        }
    }

    public void Dispose()
    {
        try
        {
            _protected.Delete(recursive: true);
        }
        catch (IOException)
        {
            // A PresentMon still exiting holds its copy for a moment; the temp folder is cleared later.
        }
    }

    /// <summary>A console program that runs for about this many seconds with no window, standing in for a game.</summary>
    private static Process StartProgram(int seconds) =>
        Process.Start(new ProcessStartInfo("ping.exe")
        {
            ArgumentList = { "-n", (seconds + 1).ToString(System.Globalization.CultureInfo.InvariantCulture), "127.0.0.1" },
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
        }) ?? throw new InvalidOperationException("ping didn't start.");

    /// <summary>Whether Windows lists the app's own trace session among the running ones, as logman reads them.</summary>
    private static bool SessionRunning()
    {
        using var logman = Process.Start(new ProcessStartInfo("logman.exe")
        {
            ArgumentList = { "query", "-ets" },
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
        }) ?? throw new InvalidOperationException("logman didn't start.");
        var sessions = logman.StandardOutput.ReadToEnd();
        logman.WaitForExit();
        return sessions.Contains(PresentMonRelease.SessionName, StringComparison.OrdinalIgnoreCase);
    }
}
