using System.Diagnostics;
using Elynt.Core.Measuring;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Elynt.Windows;

/// <summary>
/// Captures a game's frames with the bundled PresentMon console tool, which the service (SYSTEM) runs under the app's
/// own trace session name and reads as CSV from standard output. PresentMon reads Windows' graphics events (ETW) and
/// never touches the game; it exits by itself once the game has closed.
/// </summary>
public sealed class PresentMonCapture(PresentMonTool tool, ILogger? logger = null) : IFrameCapture
{
    /// <summary>How long a stopped PresentMon, and the run that clears its trace session, get to exit.</summary>
    private static readonly TimeSpan StopWait = TimeSpan.FromSeconds(5);

    private readonly ILogger _log = logger ?? NullLogger.Instance;

    public IFrameRecording Start(int processId, bool trackPcLatency, Action<FrameRow> frame)
    {
        // Checks the copy against the pinned hash before every start.
        var exe = tool.Prepare();
        var process = Process.Start(StartInfo(exe, PresentMonRelease.Arguments(processId, trackPcLatency)))
            ?? throw new InvalidOperationException("PresentMon didn't start.");
        _log.LogInformation("Started PresentMon {Version} for process {ProcessId}", PresentMonRelease.Version, processId);
        return new Recording(process, processId, frame, StopSession, _log);
    }

    /// <summary>Clears the app's own trace session after PresentMon was stopped before it could close it itself.</summary>
    private void StopSession()
    {
        try
        {
            using var process = Process.Start(StartInfo(tool.Prepare(), PresentMonRelease.StopArguments));
            if (process is not null && !process.WaitForExit(StopWait))
                process.Kill();
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Couldn't clear PresentMon's trace session; the next capture stops it");
        }
    }

    private static ProcessStartInfo StartInfo(string exe, IEnumerable<string> arguments)
    {
        var start = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);
        return start;
    }

    private sealed class Recording : IFrameRecording
    {
        private const int ErrorLinesKept = 3;

        private readonly Process _presentMon;
        private readonly int _gameId;
        private readonly Action _stopSession;
        private readonly ILogger _log;
        private readonly Lock _gate = new();
        private readonly Queue<string> _errors = new();
        private bool _stopped;

        public Recording(Process presentMon, int gameId, Action<FrameRow> frame, Action stopSession, ILogger log)
        {
            _presentMon = presentMon;
            _gameId = gameId;
            _stopSession = stopSession;
            _log = log;
            var csv = new PresentMonCsv();
            var output = Task.Run(async () =>
            {
                while (await presentMon.StandardOutput.ReadLineAsync() is { } line)
                {
                    if (csv.Read(line) is not { } row)
                        continue;
                    // Once stopped, no frame reaches the session as it is being finished.
                    lock (_gate)
                    {
                        if (!_stopped)
                            frame(row);
                    }
                }
            });
            var errors = Task.Run(async () =>
            {
                while (await presentMon.StandardError.ReadLineAsync() is { } line)
                {
                    lock (_errors)
                    {
                        _errors.Enqueue(line.Trim());
                        if (_errors.Count > ErrorLinesKept)
                            _errors.Dequeue();
                    }
                }
            });
            Ended = EndAsync(output, errors);
        }

        public Task<string?> Ended { get; }

        private async Task<string?> EndAsync(Task output, Task errors)
        {
            int exitCode;
            try
            {
                await Task.WhenAll(output, errors);
                await _presentMon.WaitForExitAsync();
                exitCode = _presentMon.ExitCode;
            }
            catch (Exception ex)
            {
                // A capture stopped by Dispose can end here too; nothing reads it then.
                lock (_gate)
                {
                    if (!_stopped)
                        _log.LogWarning(ex, "Reading PresentMon's output failed");
                }
                return $"Reading PresentMon's output failed: {ex.Message}";
            }

            var gameRunning = GameRunning();
            if (exitCode == 0 && !gameRunning)
                return null;
            string why;
            lock (_errors)
                why = string.Join(" ", _errors.Where(e => e.Length > 0));
            _log.LogWarning("PresentMon ended with code {ExitCode} while the game was {State}: {Errors}",
                exitCode, gameRunning ? "running" : "closed", why);
            var detail = why.Length > 0 ? $" It said: {why}" : "";
            return gameRunning
                ? $"PresentMon stopped while the game was still running, so an anti-cheat or another capture tool may have stopped it.{detail}"
                : $"PresentMon ended with error code {exitCode}.{detail}";
        }

        /// <summary>Whether the game is still running. A process the service can't open counts as closed.</summary>
        private bool GameRunning()
        {
            try
            {
                using var game = Process.GetProcessById(_gameId);
                return !game.HasExited;
            }
            catch (Exception)
            {
                return false;
            }
        }

        public void Dispose()
        {
            lock (_gate)
                _stopped = true;
            try
            {
                if (_presentMon.HasExited)
                    return;
                _presentMon.Kill(entireProcessTree: true);
                _presentMon.WaitForExit(StopWait);
                // Killed, PresentMon couldn't close its trace session; Windows keeps it running until it is stopped.
                _stopSession();
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "Couldn't stop PresentMon");
            }
            finally
            {
                _presentMon.Dispose();
            }
        }
    }
}
