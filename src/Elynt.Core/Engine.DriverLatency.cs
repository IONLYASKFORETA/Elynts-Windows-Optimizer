using Elynt.Core.Checks;

namespace Elynt.Core;

/// <summary>
/// The driver latency test the user starts on PC checks: a minute of each driver's DPC and interrupt times, plus hard
/// page faults, from a private kernel trace session. A long job, kept for the whole PC once it finishes.
/// </summary>
public partial interface IEngine
{
    /// <summary>
    /// The driver latency test: a 60-second private kernel trace of DPC and interrupt time per driver, plus hard page
    /// faults, naming the driver that held up the processor longest. Nothing is installed or changed. It never runs while
    /// a game is measured, and stops if one starts. A long job; <paramref name="progress"/> gets each second.
    /// </summary>
    Task<DriverLatencyResult> RunDriverLatencyTestAsync(IProgress<TestProgress>? progress = null, CancellationToken cancellation = default);
}

public sealed partial class Engine
{
    public async Task<DriverLatencyResult> RunDriverLatencyTestAsync(IProgress<TestProgress>? progress = null, CancellationToken cancellation = default)
    {
        var result = system.KernelLatency is { } kernel
            ? await new DriverLatencyTest(kernel, _live, _clock, _log).RunAsync(progress, cancellation)
            : DriverLatencyTest.NotFinished(_clock.GetUtcNow(), "This PC's kernel events can't be read from here, so nothing was traced.");
        if (result.Finished)
            _testResults.Update(results => results with { DriverLatency = result });
        return result;
    }
}
