using Elynt.Core.Checks;
using Elynt.Core.Connection;

namespace Elynt.Core;

/// <summary>
/// The connection tests the user starts on PC checks: Check my connection and the bufferbloat test. Each is a long job,
/// and its last result is kept for the whole PC, so PC checks and Home know whether it has been run.
/// </summary>
public partial interface IEngine
{
    /// <summary>
    /// Check my connection: ten seconds of pings to the router and the ISP's first router, with no game needed, and the
    /// same diagnosis as a play session's connection check. A long job; <paramref name="progress"/> gets each second.
    /// Only ICMP echoes are sent.
    /// </summary>
    Task<ConnectionTestResult> RunConnectionTestAsync(IProgress<TestProgress>? progress = null, CancellationToken cancellation = default);

    /// <summary>
    /// The bufferbloat test: ten quiet seconds of pings to the router and the ISP, then a minute while the user runs a
    /// free web speed test, which <paramref name="progress"/> asks for and counts down. It reports idle ping, busy ping
    /// and the increase by bufferbloat.net's thresholds, and explains the router's Smart Queue Management above them.
    /// The app never makes load itself and never changes the router. A long job.
    /// </summary>
    Task<BufferbloatResult> RunBufferbloatTestAsync(IProgress<TestProgress>? progress = null, CancellationToken cancellation = default);
}

public sealed partial class Engine
{
    /// <summary>The tests' last results, for the whole PC.</summary>
    private readonly ITestResultStore _testResults = testResults ?? new InMemoryTestResultStore();

    private const string NoNetwork = "This PC's network can't be read from here, so nothing was tested.";

    public async Task<ConnectionTestResult> RunConnectionTestAsync(IProgress<TestProgress>? progress = null, CancellationToken cancellation = default)
    {
        var result = system.Network is { } network
            ? await new ConnectionTests(network, _clock, _log).CheckAsync(progress, cancellation)
            : new ConnectionTestResult(_clock.GetUtcNow(), new PingTarget(null, null), new PingTarget(null, null), ConnectionProblem.CantTell, NoNetwork);
        _testResults.Update(results => results with { Connection = result });
        return result;
    }

    public async Task<BufferbloatResult> RunBufferbloatTestAsync(IProgress<TestProgress>? progress = null, CancellationToken cancellation = default)
    {
        var result = system.Network is { } network
            ? await new ConnectionTests(network, _clock, _log).BufferbloatAsync(progress, cancellation)
            : new BufferbloatResult(_clock.GetUtcNow(), BufferbloatGrade.CantTell, NoNetwork);
        _testResults.Update(results => results with { Bufferbloat = result });
        return result;
    }
}
