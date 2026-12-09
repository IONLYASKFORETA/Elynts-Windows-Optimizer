using Elynt.Core.Measuring;

namespace Elynt.Core.Ipc;

public sealed record ListResultsRequest : EngineRequest;

public sealed record GetGameReportRequest(string GameId) : EngineRequest;

/// <param name="GameId">The game to switch, or null for every game.</param>
public sealed record SetMeasuringRequest(string? GameId, bool On) : EngineRequest;

public sealed record ClearSessionsRequest(string GameId) : EngineRequest;

/// <summary>The Results page's side of the UI's client.</summary>
public sealed partial class EnginePipeClient
{
    public async Task<ResultsList> ListResultsAsync(CancellationToken cancellation = default) =>
        (await SendAsync(new ListResultsRequest(), cancellation)).Results ?? throw Missing("results");

    public async Task<GameReport> GetGameReportAsync(string gameId, CancellationToken cancellation = default) =>
        (await SendAsync(new GetGameReportRequest(gameId), cancellation)).GameReport ?? throw Missing("game report");

    /// <param name="gameId">The game to switch, or null for every game.</param>
    public async Task<MeasuringResult> SetMeasuringAsync(string? gameId, bool on, CancellationToken cancellation = default) =>
        (await SendAsync(new SetMeasuringRequest(gameId, on), cancellation)).Measuring ?? throw Missing("measuring result");

    public async Task<MeasuringResult> ClearSessionsAsync(string gameId, CancellationToken cancellation = default) =>
        (await SendAsync(new ClearSessionsRequest(gameId), cancellation)).Measuring ?? throw Missing("measuring result");
}
