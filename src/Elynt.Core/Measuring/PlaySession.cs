using Elynt.Core.Games;
using Elynt.Core.Sensors;
using System.Text.Json.Serialization;

namespace Elynt.Core.Measuring;

/// <summary>
/// One measured run of a game, from its .exe starting to it closing, kept for the account that played it: when, the
/// game, and either its measured minutes or why it couldn't be measured.
/// </summary>
/// <param name="GameId">The game, as <see cref="IEngine.GetGameReport"/> names it: its .exe, or its folder when its launcher gives no .exe.</param>
/// <param name="Game">The game's name when it was played.</param>
/// <param name="ExePath">The .exe that ran.</param>
public sealed record PlaySession(Guid Id, string GameId, string Game, string ExePath, DateTimeOffset StartedAt, DateTimeOffset EndedAt)
{
    /// <summary>Why this session couldn't be measured ("couldn't measure this session"), or null when it was.</summary>
    public string? Failure { get; init; }

    /// <summary>
    /// The minutes measured, in order: what is left once the first 2 minutes, gaps over a second and minutes spent
    /// mostly compiling shaders are taken out.
    /// </summary>
    public IReadOnlyList<PlayBlock> Blocks { get; init; } = [];

    /// <summary>The whole session's numbers over its measured minutes, or null when none were measured.</summary>
    public SessionTotals? Totals { get; init; }

    /// <summary>Its frame-by-frame detail is kept: only a game's last 10 sessions keep it.</summary>
    public bool FrameDetail { get; init; }

    /// <summary>What it ran with (the changes on, the profile, the versions), read when it was kept. Null only before then.</summary>
    public SessionTags? Tags { get; init; }

    /// <summary>
    /// Why it is left out of before-and-after, besides a failed capture: an in-game finding or a spot test that was
    /// running. Empty for an ordinary session.
    /// </summary>
    public IReadOnlyList<string> Marks { get; init; } = [];

    /// <summary>
    /// Its connection check as it stood when the game closed, or null when the game talked to no server (or the PC
    /// has no network to check).
    /// </summary>
    public Connection.ConnectionCheck? Connection { get; init; }

    /// <summary>
    /// What the other programs sent and received over the internet while the game ran, the busiest first: those that
    /// moved at least 10 MB one way. Null when the PC's network events couldn't be read.
    /// </summary>
    public IReadOnlyList<Connection.ProgramTransfer>? Transfers { get; init; }
}

/// <summary>One measured minute of a play session.</summary>
/// <param name="AverageFps">Frame count × 1000 ÷ the sum of the frame times.</param>
/// <param name="P1Fps">1% lows: the 1st percentile of per-frame FPS, from the frames shown.</param>
/// <param name="Stutters">Frames longer than 2.5 times the minute's average frame time.</param>
/// <param name="InputLagMs">The median estimated input lag (click to photon), or null when there was no click.</param>
/// <param name="GpuBusyShare">The median of GPU Busy ÷ frame time: near 1 when the graphics card was the limit. Null when unknown.</param>
/// <param name="CpuBusyMs">The median CPU Busy, or null when unknown.</param>
/// <param name="PresentMode">How most frames reached the screen.</param>
/// <param name="GeneratedShare">The share of frames a driver or SDK generated rather than the game (frame generation).</param>
/// <param name="Capped">The frame times bunched at one value, as under a frame cap or V-Sync.</param>
public sealed record PlayBlock(
    double AverageFps,
    double P1Fps,
    int Stutters,
    double? InputLagMs,
    double? GpuBusyShare,
    double? CpuBusyMs,
    string PresentMode,
    double GeneratedShare,
    bool Capped)
{
    /// <summary>GPU Busy ÷ frame time at or above this puts a minute in the GPU-bound class.</summary>
    public const double GpuBoundShare = 0.9;

    /// <summary>The graphics card was the limit in this minute.</summary>
    [JsonIgnore]
    public bool GpuBound => GpuBusyShare >= GpuBoundShare;

    /// <summary>
    /// The PC's temperatures and clocks over this minute: the middle of the samples taken in it, from v1's sensor
    /// sources. Empty when nothing was sampled.
    /// </summary>
    public IReadOnlyList<SensorReading> Sensors { get; init; } = [];
}

/// <summary>A play session's numbers over all its measured minutes.</summary>
/// <param name="Minutes">How many minutes were measured.</param>
/// <param name="P1Fps">1% lows over the whole session.</param>
/// <param name="P01Fps">0.1% lows: kept for a whole session only, since a minute has too few frames for them.</param>
/// <param name="InputLagMs">The median estimated input lag (click to photon), or null when there was no click.</param>
/// <param name="GpuBoundShare">The share of measured minutes the graphics card was the limit in, or null when unknown.</param>
public sealed record SessionTotals(
    int Minutes,
    double AverageFps,
    double P1Fps,
    double P01Fps,
    double StuttersPerMinute,
    double? InputLagMs,
    double? GpuBoundShare)
{
    /// <summary>
    /// The graphics card was the limit for most of the session, so Windows tweaks can't raise its FPS.
    /// </summary>
    [JsonIgnore]
    public bool GpuBound => GpuBoundShare > 0.5;
}

/// <summary>Whether play sessions are recorded: one switch for every game, and one per game. Both must be on.</summary>
/// <param name="GamesOff">The games (by game id) whose own switch is off.</param>
public sealed record MeasuringSettings(bool EveryGame, IReadOnlyList<string> GamesOff)
{
    /// <summary>Measuring is on by default.</summary>
    public static MeasuringSettings Default { get; } = new(true, []);

    /// <summary>The game's own switch.</summary>
    public bool IsGameOn(string gameId) => !GamesOff.Contains(gameId, GameIds.Comparer);

    /// <summary>The game is measured: both its own switch and the one for every game are on.</summary>
    public bool Measures(string gameId) => EveryGame && IsGameOn(gameId);
}
