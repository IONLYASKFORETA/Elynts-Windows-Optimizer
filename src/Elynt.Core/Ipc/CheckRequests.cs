using Elynt.Core.Checks;

namespace Elynt.Core.Ipc;

/// <param name="Desktop">What the window read of the desktop (the monitors) for the checks that need it.</param>
public sealed record ListChecksRequest(DesktopReadings Desktop) : EngineRequest;

public sealed record DismissCheckRequest(string Key) : EngineRequest;

public sealed record ShowCheckAgainRequest(string Key) : EngineRequest;

/// <summary>The PC checks page's side of the UI's client.</summary>
public sealed partial class EnginePipeClient
{
    public async Task<PcChecksReport> ListChecksAsync(DesktopReadings desktop, CancellationToken cancellation = default) =>
        (await SendAsync(new ListChecksRequest(desktop), cancellation)).Checks ?? throw Missing("PC checks");

    public async Task<CheckCommandResult> DismissCheckAsync(string key, CancellationToken cancellation = default) =>
        (await SendAsync(new DismissCheckRequest(key), cancellation)).CheckResult ?? throw Missing("check result");

    public async Task<CheckCommandResult> ShowCheckAgainAsync(string key, CancellationToken cancellation = default) =>
        (await SendAsync(new ShowCheckAgainRequest(key), cancellation)).CheckResult ?? throw Missing("check result");
}
