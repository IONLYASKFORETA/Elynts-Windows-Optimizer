using Elynt.Core.Profiles;

namespace Elynt.Core.Ipc;

public sealed record ListProfilesRequest : EngineRequest;

public sealed record SaveProfileRequest(GameProfile Profile) : EngineRequest;

/// <summary>Checks a profile being edited, without saving it.</summary>
public sealed record CheckProfileRequest(GameProfile Profile) : EngineRequest;

public sealed record DeleteProfileRequest(string ExePath) : EngineRequest;

public sealed record TakeProfileNotesRequest : EngineRequest;

/// <summary>Which cores a profile can keep its game on, on this PC.</summary>
public sealed record ProfileCoreChoiceRequest : EngineRequest;

/// <summary>The profile editor's side of the UI's client.</summary>
public sealed partial class EnginePipeClient
{
    /// <summary>Whether the profile could be saved, with the game's anti-cheat warnings. Saves nothing.</summary>
    public async Task<ProfileResult> CheckProfileAsync(GameProfile profile, CancellationToken cancellation = default) =>
        (await SendAsync(new CheckProfileRequest(profile), cancellation)).ProfileResult ?? throw Missing("result");

    /// <summary>The core choice the editor offers on this PC: the V-Cache cores, the P-cores, or none.</summary>
    public async Task<CoreChoice> ProfileCoreChoiceAsync(CancellationToken cancellation = default) =>
        (await SendAsync(new ProfileCoreChoiceRequest(), cancellation)).CoreChoice ?? throw Missing("core choice");
}
