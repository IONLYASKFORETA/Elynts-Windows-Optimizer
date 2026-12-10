namespace Elynt.Core.Connection;

/// <summary>
/// A play session's connection check: ping, jitter and loss to the router, the ISP and the game's server side by side,
/// each over its last 100 probes, and in plain words where a problem is. It shows live while the game runs, and the
/// session keeps it as it stood when the game closed.
/// </summary>
/// <param name="Router">The router (the default gateway): spikes here are at home.</param>
/// <param name="Isp">The ISP's first router on the way to the server.</param>
/// <param name="Server">The game's server: the busiest internet address the game talks to.</param>
/// <param name="Problem">Where the problem is, from the split.</param>
/// <param name="Diagnosis">The same in plain words.</param>
public sealed record ConnectionCheck(PingTarget Router, PingTarget Isp, PingTarget Server, ConnectionProblem Problem, string Diagnosis)
{
    /// <summary>
    /// The game plays through Valve's Steam Datagram Relay, which hides the game server's address: the server here is
    /// the nearest relay.
    /// </summary>
    public bool Relay { get; init; }

    /// <summary>
    /// The first fall-back, once the server doesn't answer ping: the last router before it on the way that answers,
    /// pinged in its place. Null while the server answers, or when no router past the ISP answered the traceroute.
    /// </summary>
    public PingTarget? LastRouter { get; init; }

    /// <summary>
    /// The second fall-back, once neither the server nor a router before it answers ping: jitter and stalls timed from
    /// the game's own incoming packets. Null otherwise.
    /// </summary>
    public DownstreamTiming? Downstream { get; init; }
}

/// <summary>One place the connection check pings, and what its pings got.</summary>
/// <param name="Address">Its address, or null when it couldn't be found.</param>
/// <param name="Numbers">Over its last 100 probes, or null before any probe has been answered.</param>
public sealed record PingTarget(string? Address, PingNumbers? Numbers)
{
    /// <summary>
    /// It hasn't answered a single ping from the first, so it doesn't answer ping at all: never shown as 100% loss.
    /// Pinging it stops.
    /// </summary>
    public bool Silent { get; init; }
}

/// <summary>
/// Downstream timing, from the gaps between the packets the game received from its server over their last 100
/// seconds, as Windows stamped them. Nothing is sent, so nothing is lost to count: only the game knows what it missed.
/// </summary>
/// <param name="JitterMs">The 95th-percentile gap minus the usual (median) gap.</param>
/// <param name="Stalls">Gaps of a quarter of a second or more, while the game was still talking to the server.</param>
/// <param name="Packets">How many packets these are from.</param>
public sealed record DownstreamTiming(double JitterMs, int Stalls, int Packets);

/// <summary>A target's pings, over its last 100 probes, one a second.</summary>
/// <param name="MedianMs">The middle round trip of the answered probes.</param>
/// <param name="JitterMs">The 95th-percentile round trip minus the lowest: how far the spikes rise above the best.</param>
/// <param name="LossPercent">The share of probes that got no answer.</param>
/// <param name="Probes">How many probes these are from: up to 100.</param>
public sealed record PingNumbers(double MedianMs, double JitterMs, double LossPercent, int Probes);

/// <summary>Where a connection problem is.</summary>
public enum ConnectionProblem
{
    /// <summary>Too few pings so far to say.</summary>
    CantTell,

    /// <summary>Steady all the way to the server.</summary>
    None,

    /// <summary>Spikes from the router on: Wi-Fi, a cable or the router itself.</summary>
    Home,

    /// <summary>Spikes from the ISP on, with a steady router: the line is busy or bloated.</summary>
    BusyLine,

    /// <summary>Spikes at the server only: the route to it or the server, which nothing on the PC can fix.</summary>
    RouteOrServer,
}

/// <summary>How far a connection's pings reach, which its diagnosis names.</summary>
internal enum Reach
{
    /// <summary>The game's server (or the last router before it, or its own packets): the connection check during play.</summary>
    Server,

    /// <summary>Valve's relay, which a Steam game's packets go through instead of its server.</summary>
    Relay,

    /// <summary>No further than the ISP's first router: Check my connection, which needs no game.</summary>
    Isp,
}

/// <summary>
/// Where a connection problem is, in plain words: the one wording for the connection check during play and Check my
/// connection, so the two never tell the same split differently.
/// </summary>
internal static class ConnectionWords
{
    private const string BusyLine =
        "Your router is steady but the line past it spikes, so the line is busy: something on your network may be downloading or uploading.";

    /// <summary>
    /// The diagnosis of <paramref name="problem"/> for pings that reach <paramref name="far"/>. Check my connection
    /// words its own "can't tell", since it says which router didn't answer.
    /// </summary>
    public static string Of(ConnectionProblem problem, Reach far) => problem switch
    {
        ConnectionProblem.None => far switch
        {
            Reach.Isp => "Steady to your router and past it to your ISP: your home network and your line are fine.",
            Reach.Relay => "Steady all the way to Valve's relay: nothing on this PC needs fixing.",
            _ => "Steady all the way to the server: nothing on this PC needs fixing.",
        },
        ConnectionProblem.Home => "The spikes start at your router, so the problem is at home: Wi-Fi, a cable or the router. A cable instead of Wi-Fi helps most.",
        ConnectionProblem.BusyLine => far == Reach.Isp ? $"{BusyLine} The bufferbloat test shows how much lag a busy line adds." : BusyLine,
        ConnectionProblem.RouteOrServer => far == Reach.Relay
            ? "Only Valve's relay spikes, so the problem is the route to it or Valve's network, which nothing on this PC can fix."
            : "Only the server spikes, so the problem is the route to it or the server itself, which nothing on this PC can fix.",
        _ => "Still measuring: the diagnosis needs 10 seconds of pings to the server.",
    };
}
