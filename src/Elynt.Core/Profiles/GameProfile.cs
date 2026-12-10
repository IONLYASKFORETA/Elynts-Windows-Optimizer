using Elynt.Core.Games;

namespace Elynt.Core.Profiles;

/// <summary>How much CPU time Windows gives the game while it runs. Realtime is never offered: it can starve Windows itself.</summary>
public enum GamePriority
{
    Normal,
    AboveNormal,
    High,
}

/// <summary>
/// A per-game profile: instant changes made when the game's .exe starts and undone 15 seconds after it closes.
/// New kinds of change are added as further init properties, so saved profiles keep loading.
/// </summary>
/// <param name="ExePath">The game's .exe, matched against starting processes by full path.</param>
public sealed record GameProfile(string ExePath)
{
    /// <summary>Profile-eligible catalogue tweaks (power plan, Game Mode and the like), applied as temporary changes.</summary>
    public IReadOnlyList<string> TweakIds { get; init; } = [];

    /// <summary>Background programs, by .exe, closed when the game starts and reopened after it closes.</summary>
    public IReadOnlyList<string> AppsToClose { get; init; } = [];

    /// <summary>The game process's priority, or null to leave it as Windows sets it.</summary>
    public GamePriority? Priority { get; init; }

    /// <summary>Asks Windows for a 0.5 ms timer while the game runs.</summary>
    public bool RaiseTimerResolution { get; init; }

    /// <summary>GPU settings while the game runs, one entry per GPU. Applied without the confirm window, since nobody is watching.</summary>
    public IReadOnlyList<GpuProfileTuning> GpuTuning { get; init; } = [];

    /// <summary>A CPU tune while the game runs, or null to leave the CPU as it is.</summary>
    public CpuProfileTuning? CpuTuning { get; init; }

    /// <summary>
    /// Sets apps already running beside the game, in the same sign-in session, from Normal to Below normal priority, so
    /// the game gets the processor first. Gentler than closing them. Never anti-cheat, the game's own children, or a
    /// launcher the game needs.
    /// </summary>
    public bool LowerBackgroundPriority { get; init; }

    /// <summary>
    /// Keeps Windows from putting the game in Efficiency mode (EcoQoS), where it runs at low clocks on efficient cores.
    /// It lasts until the game's process ends.
    /// </summary>
    public bool KeepOutOfEfficiencyMode { get; init; }

    /// <summary>The cores the game is kept on (CPU sets) until its process ends: every core unless the processor offers a choice.</summary>
    public CoreChoice Cores { get; init; }

    /// <summary>One app whose uploads are limited while the game runs, or null to leave every app's uploads alone.</summary>
    public UploadCap? UploadCap { get; init; }

    /// <summary>
    /// The on-off test running in this game, or null when none is. Saving the profile from the editor keeps it as it
    /// is: only the on-off test commands start or end it.
    /// </summary>
    public OnOffTest? OnOffTest { get; init; }

    public bool Equals(GameProfile? other) =>
        other is not null && WinPath.Same(ExePath, other.ExePath) && TweakIds.SequenceEqual(other.TweakIds) &&
        AppsToClose.SequenceEqual(other.AppsToClose) && Priority == other.Priority && RaiseTimerResolution == other.RaiseTimerResolution &&
        GpuTuning.SequenceEqual(other.GpuTuning) && CpuTuning == other.CpuTuning && LowerBackgroundPriority == other.LowerBackgroundPriority &&
        KeepOutOfEfficiencyMode == other.KeepOutOfEfficiencyMode && Cores == other.Cores && UploadCap == other.UploadCap &&
        OnOffTest == other.OnOffTest;

    public override int GetHashCode() =>
        HashCode.Combine(ExePath.ToUpperInvariant(), Priority, RaiseTimerResolution, LowerBackgroundPriority, KeepOutOfEfficiencyMode, Cores, UploadCap, OnOffTest);
}

/// <summary>
/// A limit on one app's uploads while a game runs, so a cloud backup or another big upload can't flood the line
/// mid-match. Windows applies it (a QoS throttle policy), so the app itself needs no change.
/// </summary>
/// <param name="App">The app, by its full .exe path.</param>
/// <param name="BitsPerSecond">The most the app may send, in bits per second.</param>
public sealed record UploadCap(string App, ulong BitsPerSecond)
{
    /// <summary>The cap in the units a speed test shows: "1 Mbit/s".</summary>
    public string Rate => Describe(BitsPerSecond);

    /// <summary>A speed in the units a speed test shows: "1 Mbit/s", "0.5 Mbit/s", or "250 kbit/s" below half a megabit.</summary>
    public static string Describe(ulong bitsPerSecond) => bitsPerSecond >= 500_000
        ? $"{bitsPerSecond / 1_000_000.0:0.##} Mbit/s"
        : $"{bitsPerSecond / 1_000.0:0.##} kbit/s";
}

/// <summary>The outcome of saving or deleting a profile.</summary>
/// <param name="Warnings">Anti-cheat clashes between the profile's changes and the game. They warn and never block.</param>
public sealed record ProfileResult(bool Succeeded, string Message, GameProfile? Profile, IReadOnlyList<string> Warnings)
{
    public static ProfileResult Failed(string message) => new(false, message, null, []);
}

/// <summary>What happened when a profile started or stopped, or when changes left behind were recovered.</summary>
/// <param name="Problems">Each change that couldn't be made or undone; the rest still went ahead.</param>
public sealed record ProfileRunResult(bool Succeeded, string Message, IReadOnlyList<string> Problems)
{
    /// <summary>
    /// A per-game tweak offered instead of a change the game refused (its priority from the next launch, when the
    /// running game refused it); null when nothing is offered. The tray note opens it.
    /// </summary>
    public string? OfferedTweakId { get; init; }
}
