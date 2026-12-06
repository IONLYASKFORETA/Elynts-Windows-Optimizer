using Elynt.Core.Tweaks;

namespace Elynt.Core.Ipc;

public sealed record ListAdviceRequest : EngineRequest;

/// <summary>The advice's side of the UI's client.</summary>
public sealed partial class EnginePipeClient
{
    public async Task<IReadOnlyList<AdviceView>> ListAdviceAsync(CancellationToken cancellation = default) =>
        (await SendAsync(new ListAdviceRequest(), cancellation)).Advice ?? throw Missing("advice");
}
