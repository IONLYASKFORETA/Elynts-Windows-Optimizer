using Elynt.Core.Measuring;

namespace Elynt.Core.Ipc;

public sealed record ListResultsRequest : EngineRequest;

public sealed record GetGameReportRequest(string GameId) : EngineRequest;

public sealed record ListResultsByChangeRequest : EngineRequest;

public sealed record GetThisPcReportRequest : EngineRequest;

/// <param name="GameId">The game to switch, or null for every game.</param>
public sealed record SetMeasuringRequest(string? GameId, bool On) : EngineRequest;

public sealed record ClearSessionsRequest(string GameId) : EngineRequest;

/// <summary>A stream: a <see cref="LiveReadoutEvent"/> per readout while the game runs, then how it ended.</summary>
public sealed record WatchLiveRequest(string GameId) : EngineRequest;

public sealed record ListSpotTestChangesRequest(string GameId) : EngineRequest;

public sealed record StartSpotTestRequest(string GameId, string TweakId) : EngineRequest;

/// <summary>Long-running: a <see cref="SpotRunEvent"/> as the run starts and another as it ends, then the result.</summary>
public sealed record RunSpotTestRequest : EngineRequest;

public sealed record RunSpotTestAgainRequest(string GameId, int Run) : EngineRequest;

public sealed record EndSpotTestRequest : EngineRequest;

/// <summary>The Results page's side of the UI's client.</summary>
public sealed partial class EnginePipeClient
{
    public async Task<ResultsList> ListResultsAsync(CancellationToken cancellation = default) =>
        (await SendAsync(new ListResultsRequest(), cancellation)).Results ?? throw Missing("results");

    public async Task<GameReport> GetGameReportAsync(string gameId, CancellationToken cancellation = default) =>
        (await SendAsync(new GetGameReportRequest(gameId), cancellation)).GameReport ?? throw Missing("game report");

    public async Task<IReadOnlyList<ChangeResult>> ListResultsByChangeAsync(CancellationToken cancellation = default) =>
        (await SendAsync(new ListResultsByChangeRequest(), cancellation)).ResultsByChange ?? throw Missing("results by change");

    public async Task<ThisPcReport> GetThisPcReportAsync(CancellationToken cancellation = default) =>
        (await SendAsync(new GetThisPcReportRequest(), cancellation)).ThisPc ?? throw Missing("This PC report");

    /// <param name="gameId">The game to switch, or null for every game.</param>
    public async Task<MeasuringResult> SetMeasuringAsync(string? gameId, bool on, CancellationToken cancellation = default) =>
        (await SendAsync(new SetMeasuringRequest(gameId, on), cancellation)).Measuring ?? throw Missing("measuring result");

    public async Task<MeasuringResult> ClearSessionsAsync(string gameId, CancellationToken cancellation = default) =>
        (await SendAsync(new ClearSessionsRequest(gameId), cancellation)).Measuring ?? throw Missing("measuring result");

    public async Task<IReadOnlyList<SpotTestChange>> ListSpotTestChangesAsync(string gameId, CancellationToken cancellation = default) =>
        (await SendAsync(new ListSpotTestChangesRequest(gameId), cancellation)).SpotTestChanges ?? throw Missing("spot test changes");

    public async Task<SpotTestResult> StartSpotTestAsync(string gameId, string tweakId, CancellationToken cancellation = default) =>
        (await SendAsync(new StartSpotTestRequest(gameId, tweakId), cancellation)).SpotTest ?? throw Missing("spot test result");

    /// <summary>
    /// Runs the spot test's next run, as the hotkey asks; <paramref name="progress"/> is told as it starts and ends. A
    /// long job, so it goes over the long-job connection and the rest of the window keeps answering meanwhile.
    /// </summary>
    public async Task<SpotTestResult> RunSpotTestAsync(IProgress<SpotRunProgress>? progress = null, CancellationToken cancellation = default) =>
        (await SendAsync(new RunSpotTestRequest(), cancellation,
            e => { if (e is SpotRunEvent run) progress?.Report(run.Progress); })).SpotTest
        ?? throw Missing("spot test result");

    public async Task<SpotTestResult> RunSpotTestAgainAsync(string gameId, int run, CancellationToken cancellation = default) =>
        (await SendAsync(new RunSpotTestAgainRequest(gameId, run), cancellation)).SpotTest ?? throw Missing("spot test result");

    public async Task<SpotTestResult> EndSpotTestAsync(CancellationToken cancellation = default) =>
        (await SendAsync(new EndSpotTestRequest(), cancellation)).SpotTest ?? throw Missing("spot test result");

    /// <summary>
    /// Follows a running game's live readout: <paramref name="readouts"/> gets its newest readout at once, then each one
    /// as it comes, until the game closes. Cancelling <paramref name="cancellation"/> stops it, in the service too. A
    /// stream, so it goes over a connection of its own and other commands keep answering meanwhile.
    /// </summary>
    public async Task<MeasuringResult> WatchLiveAsync(string gameId, IProgress<LiveReadout>? readouts = null, CancellationToken cancellation = default) =>
        (await SendAsync(new WatchLiveRequest(gameId), cancellation,
            e => { if (e is LiveReadoutEvent live) readouts?.Report(live.Readout); })).Measuring
        ?? throw Missing("live readout's end");
}
