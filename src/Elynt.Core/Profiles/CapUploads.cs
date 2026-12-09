using Elynt.Core.Games;
using Elynt.Core.Qos;
using Elynt.Core.Tweaks;

namespace Elynt.Core.Profiles;

/// <summary>
/// Capping one app's uploads while a game runs, run and journaled like a tweak under its own id
/// (<c>profile.upload-cap|C:\path\app.exe</c>). The cap is a Windows QoS throttle policy in the active store, which
/// Windows forgets when it restarts, so a crash and restart leave nothing behind; a crash of the service alone is put
/// right by undoing the journaled change when it starts again. Only a policy of the app's own name is ever removed.
/// </summary>
public static class CapUploads
{
    public const string IdPrefix = "profile.upload-cap|";

    public static string TweakIdFor(string appExe) => IdPrefix + appExe;

    /// <summary>The QoS policy's name for this app's cap: "Elynt upload cap OneDrive.exe 1A2B3C4D".</summary>
    public static string PolicyNameFor(string appExe) => QosPolicy.NameFor("upload cap", appExe);

    /// <param name="bitsPerSecond">The cap; null when the tweak is only named (the Undo history).</param>
    public static TweakDefinition Define(string appExe, ulong? bitsPerSecond) => new(
        TweakIdFor(appExe),
        Sections.Gaming,
        $"Cap {WinPath.FileName(appExe)}'s uploads while playing",
        bitsPerSecond is { } bits
            ? $"Limits what {WinPath.FileName(appExe)} sends to {new UploadCap(appExe, bits).Rate} while the game runs."
            : $"Limits what {WinPath.FileName(appExe)} sends while the game runs.",
        "Chosen by you in a per-game profile.",
        [],
        EvidenceTier.Situational,
        "Removes the limit after the game closes. A restart removes it too.",
        bitsPerSecond is { } cap
            ? [new QosPolicyStep(new QosPolicy(PolicyNameFor(appExe), appExe, ThrottleBitsPerSecond: cap), QosStore.Active)]
            : [])
    {
        ProfileEligible = true,
    };
}
