using Elynt.Core.Checks;
using Elynt.Core.Connection;

namespace Elynt.Core.Ipc;

/// <param name="Desktop">What the window read of the desktop (the monitors) for the checks that need it.</param>
public sealed record ListChecksRequest(DesktopReadings Desktop) : EngineRequest;

public sealed record DismissCheckRequest(string Key) : EngineRequest;

public sealed record ShowCheckAgainRequest(string Key) : EngineRequest;

/// <summary>Long-running: streams a <see cref="TestProgressEvent"/> each second of Check my connection, then the result.</summary>
public sealed record RunConnectionTestRequest : EngineRequest;

/// <summary>Long-running: streams a <see cref="TestProgressEvent"/> each second of the bufferbloat test, then the result.</summary>
public sealed record RunBufferbloatTestRequest : EngineRequest;

/// <summary>Long-running: streams a <see cref="TestProgressEvent"/> each second of the driver latency test's minute, then the result.</summary>
public sealed record RunDriverLatencyTestRequest : EngineRequest;

/// <summary>The mouse polling test's result, which the window measured, for the service to keep.</summary>
public sealed record SaveMousePollingRequest(MousePollingResult Result) : EngineRequest;

/// <summary>The PC checks page's side of the UI's client.</summary>
public sealed partial class EnginePipeClient
{
    public async Task<PcChecksReport> ListChecksAsync(DesktopReadings desktop, CancellationToken cancellation = default) =>
        (await SendAsync(new ListChecksRequest(desktop), cancellation)).Checks ?? throw Missing("PC checks");

    public async Task<CheckCommandResult> DismissCheckAsync(string key, CancellationToken cancellation = default) =>
        (await SendAsync(new DismissCheckRequest(key), cancellation)).CheckResult ?? throw Missing("check result");

    public async Task<CheckCommandResult> ShowCheckAgainAsync(string key, CancellationToken cancellation = default) =>
        (await SendAsync(new ShowCheckAgainRequest(key), cancellation)).CheckResult ?? throw Missing("check result");

    /// <summary>
    /// Runs Check my connection; <paramref name="progress"/> gets each second as it arrives. A long job, so it goes over
    /// the long-job connection and other commands keep answering meanwhile.
    /// </summary>
    public async Task<ConnectionTestResult> RunConnectionTestAsync(IProgress<TestProgress>? progress = null, CancellationToken cancellation = default) =>
        (await SendAsync(new RunConnectionTestRequest(), cancellation, Relay(progress))).ConnectionTest ?? throw Missing("connection test result");

    /// <summary>Runs the bufferbloat test; <paramref name="progress"/> gets each second, the busy minute counting down. A long job.</summary>
    public async Task<BufferbloatResult> RunBufferbloatTestAsync(IProgress<TestProgress>? progress = null, CancellationToken cancellation = default) =>
        (await SendAsync(new RunBufferbloatTestRequest(), cancellation, Relay(progress))).BufferbloatTest ?? throw Missing("bufferbloat test result");

    /// <summary>
    /// Runs the driver latency test; <paramref name="progress"/> gets each second of its minute. A long job. A result
    /// that didn't finish (a game was measured, the trace couldn't start) says why, and the service keeps the last one.
    /// </summary>
    public async Task<DriverLatencyResult> RunDriverLatencyTestAsync(IProgress<TestProgress>? progress = null, CancellationToken cancellation = default) =>
        (await SendAsync(new RunDriverLatencyTestRequest(), cancellation, Relay(progress))).DriverLatencyTest ?? throw Missing("driver latency result");

    /// <summary>Has the service keep the mouse polling test's result the window measured; returns it as kept.</summary>
    public async Task<MousePollingResult> SaveMousePollingAsync(MousePollingResult result, CancellationToken cancellation = default) =>
        (await SendAsync(new SaveMousePollingRequest(result), cancellation)).MousePolling ?? throw Missing("mouse polling result");

    private static Action<EngineEvent> Relay(IProgress<TestProgress>? progress) =>
        e => { if (e is TestProgressEvent p) progress?.Report(p.Progress); };
}
