using System.Net;
using System.Net.Sockets;

namespace Elynt.Core.Connection;

/// <summary>
/// One address the app pings, and its newest probes. The connection check in every play session and the connection
/// tests the user starts both turn them into median, jitter and loss, and judge spikes by the same rule, so their
/// diagnoses agree.
/// </summary>
internal sealed class PingSeries(IPAddress address)
{
    /// <summary>The numbers are over this many of the newest probes.</summary>
    public const int Kept = 100;

    /// <summary>An address that hasn't answered any of this many probes doesn't answer ping, and is left alone.</summary>
    public const int SilentAfter = 5;

    /// <summary>
    /// An address spikes when its jitter (95th-percentile ping minus the lowest) reaches this, enough to feel in a fast
    /// game. A router on a cable stays near 0.
    /// </summary>
    private const double SpikeMs = 10;

    /// <summary>An address spikes when this share of its probes is lost.</summary>
    private const double SpikeLossPercent = 2;

    private readonly Queue<double?> _probes = new();
    private bool _answered;

    public IPAddress Address { get; } = address;

    /// <summary>How many probes it has been sent and answered or lost.</summary>
    public int Count { get; private set; }

    /// <summary>It hasn't answered any of its first probes: it doesn't answer ping.</summary>
    public bool Silent => !_answered && Count >= SilentAfter;

    /// <summary>A probe's round trip, or null when it was lost. Only the newest <see cref="Kept"/> are kept.</summary>
    public void Add(double? roundTripMs)
    {
        Count++;
        _answered |= roundTripMs is not null;
        _probes.Enqueue(roundTripMs);
        if (_probes.Count > Kept)
            _probes.Dequeue();
    }

    /// <summary>Median, jitter (95th percentile minus the lowest) and loss over the newest probes; null with no answer.</summary>
    public PingNumbers? Numbers()
    {
        var answered = Answered();
        if (answered.Count == 0)
            return null;
        var loss = (_probes.Count - answered.Count) * 100.0 / _probes.Count;
        return new PingNumbers(Median(answered), Percentile(answered, 0.95) - answered[0], loss, _probes.Count);
    }

    /// <summary>The answered round trips, lowest first.</summary>
    public List<double> Answered() => [.. _probes.OfType<double>().Order()];

    /// <summary>As the connection check shows it: its address, numbers, and whether it doesn't answer ping.</summary>
    public PingTarget View() => new(Address.ToString(), Numbers()) { Silent = Silent };

    /// <summary>Spikes: jitter or loss enough to feel in a fast game.</summary>
    public static bool Spikes(PingNumbers? numbers) =>
        numbers is not null && (numbers.JitterMs >= SpikeMs || numbers.LossPercent >= SpikeLossPercent);

    /// <summary>The middle of round trips sorted lowest first.</summary>
    public static double Median(IReadOnlyList<double> sorted)
    {
        var middle = sorted.Count / 2;
        return sorted.Count % 2 == 1 ? sorted[middle] : (sorted[middle - 1] + sorted[middle]) / 2;
    }

    /// <summary>The round trip a <paramref name="share"/> of them (0.95 for 95%) are at or under, of round trips sorted lowest first.</summary>
    public static double Percentile(IReadOnlyList<double> sorted, double share) =>
        sorted[Math.Max(0, (int)Math.Ceiling(sorted.Count * share) - 1)];

    /// <summary>An IPv4 address carried in IPv6 is read as IPv4.</summary>
    public static IPAddress Plain(IPAddress address) => address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;

    /// <summary>
    /// An address out on the internet: not this PC, the home network, a link-local or multicast address, or a carrier's
    /// shared range, none of which is a game server.
    /// </summary>
    public static bool IsInternet(IPAddress address)
    {
        if (IPAddress.IsLoopback(address) || address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any))
            return false;
        if (address.AddressFamily == AddressFamily.InterNetworkV6)
            return !(address.IsIPv6LinkLocal || address.IsIPv6SiteLocal || address.IsIPv6UniqueLocal || address.IsIPv6Multicast);
        var b = address.GetAddressBytes();
        return !(b[0] is 0 or 10 or 127 or >= 224
            || (b[0] == 169 && b[1] == 254)
            || (b[0] == 172 && b[1] is >= 16 and <= 31)
            || (b[0] == 192 && b[1] == 168)
            || IsSharedByCarrier(address));
    }

    /// <summary>A carrier-grade NAT address (100.64.0.0/10): the ISP's side of double NAT.</summary>
    public static bool IsSharedByCarrier(IPAddress address) =>
        address.AddressFamily == AddressFamily.InterNetwork && address.GetAddressBytes() is [100, >= 64 and <= 127, ..];

    /// <summary>
    /// The ISP's first router among a traceroute's hops: the first one past the home network that isn't the router (a
    /// carrier's shared 100.64.0.0/10 address counts as the ISP's, as behind double NAT).
    /// </summary>
    public static bool IsIspHop(IPAddress hop, IPAddress? router) =>
        (IsInternet(hop) || IsSharedByCarrier(hop)) && !hop.Equals(router);
}
