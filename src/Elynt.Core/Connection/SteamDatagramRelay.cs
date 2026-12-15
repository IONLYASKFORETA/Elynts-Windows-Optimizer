using Elynt.Core.Games;

namespace Elynt.Core.Connection;

/// <summary>
/// Games that play through Valve's Steam Datagram Relay, which sends their traffic over Valve's own network and never
/// reveals the game server's address: the busiest address such a game talks to is the nearest relay. They are known by
/// the .exe they run as, since an installed game doesn't carry its Steam app id.
/// </summary>
internal static class SteamDatagramRelay
{
    // Counter-Strike 2 (Steam app 730), Dota 2 (570) and Deadlock (1422450, whose .exe is still named for its code name).
    private static readonly string[] Exes = ["cs2.exe", "dota2.exe", "deadlock.exe", "project8.exe"];

    /// <summary>The game running as <paramref name="exePath"/> plays through Valve's relays.</summary>
    public static bool Plays(string exePath) => Exes.Contains(WinPath.FileName(exePath), StringComparer.OrdinalIgnoreCase);
}
