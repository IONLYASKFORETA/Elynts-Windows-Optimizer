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

/// <summary>Starts an on-off test of one instant change in a game's per-game profile.</summary>
public sealed record StartOnOffTestRequest(string ExePath, string TweakId) : EngineRequest;

/// <summary>Ends a game's on-off test and puts the change back to the user's own setting.</summary>
public sealed record StopOnOffTestRequest(string ExePath) : EngineRequest;

public sealed record ListOnOffTestsRequest : EngineRequest;

/// <summary>The profile editor's side of the UI's client.</summary>
public sealed partial class EnginePipeClient
{
    /// <summary>Whether the profile could be saved, with the game's anti-cheat warnings. Saves nothing.</summary>
    public async Task<ProfileResult> CheckProfileAsync(GameProfile profile, CancellationToken cancellation = default) =>
        (await SendAsync(new CheckProfileRequest(profile), cancellation)).ProfileResult ?? throw Missing("result");

    /// <summary>The core choice the editor offers on this PC: the V-Cache cores, the P-cores, or none.</summary>
    public async Task<CoreChoice> ProfileCoreChoiceAsync(CancellationToken cancellation = default) =>
        (await SendAsync(new ProfileCoreChoiceRequest(), cancellation)).CoreChoice ?? throw Missing("core choice");

    /// <summary>Starts an on-off test of one instant change in the game, making its profile when it has none.</summary>
    public async Task<ProfileResult> StartOnOffTestAsync(string exePath, string tweakId, CancellationToken cancellation = default) =>
        (await SendAsync(new StartOnOffTestRequest(exePath, tweakId), cancellation)).ProfileResult ?? throw Missing("result");

    /// <summary>Ends the game's on-off test and puts the change back to the user's own setting.</summary>
    public async Task<ProfileResult> StopOnOffTestAsync(string exePath, CancellationToken cancellation = default) =>
        (await SendAsync(new StopOnOffTestRequest(exePath), cancellation)).ProfileResult ?? throw Missing("result");

    /// <summary>The on-off tests running in this account's per-game profiles, with how far along each is.</summary>
    public async Task<IReadOnlyList<Measuring.OnOffTestView>> ListOnOffTestsAsync(CancellationToken cancellation = default) =>
        (await SendAsync(new ListOnOffTestsRequest(), cancellation)).OnOffTests ?? throw Missing("on-off tests");
}
