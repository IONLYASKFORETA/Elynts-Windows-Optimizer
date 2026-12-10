using System.Net;

namespace Elynt.Core.Connection;

/// <summary>
/// What the connection check reads and sends on the PC's network. Real adapters wrap Windows' kernel network events,
/// ICMP and the routing table; fakes play scripted packets and pings.
/// </summary>
/// <param name="Events">Every program's TCP and UDP packets, from Windows' own kernel network events.</param>
/// <param name="Pinger">ICMP echoes. It takes no port, so the app can never send its own packets to a game's ports.</param>
/// <param name="Interfaces">The PC's network adapters: where the router is.</param>
public sealed record NetworkAdapters(INetworkEvents Events, IPinger Pinger, INetworkInterfaces Interfaces);

/// <summary>
/// Windows' kernel network events, read from a private trace session of the app's own: one event per TCP or UDP
/// packet any program sends or receives. They are operating-system telemetry: nothing reads or touches the game.
/// </summary>
public interface INetworkEvents
{
    /// <summary>
    /// Starts reading packets. Each goes to <paramref name="packet"/> on the capture's own thread, a buffer at a time,
    /// so a packet's time is its own <see cref="NetworkPacket.At"/>, never when it arrives. Any exception means the
    /// capture couldn't start, and its message says why in plain words.
    /// </summary>
    INetworkCapture Start(Action<NetworkPacket> packet);

    /// <summary>
    /// The program running as <paramref name="processId"/>, as Windows names it, so a packet's process can be named
    /// while it still runs; null once it has closed, or when Windows won't say. Never on the capture's thread: it reads
    /// the .exe and, for a Service Host, the services in it.
    /// </summary>
    NetworkProgram? ProgramOf(int processId);
}

/// <summary>A program that sent or received packets, as Windows names it.</summary>
/// <param name="ExePath">Its .exe, or null for Windows' own System process, which has none.</param>
/// <param name="Description">The .exe's own description ("Microsoft OneDrive"), or null when it has none.</param>
/// <param name="Services">
/// The Windows services it runs: a Service Host (svchost.exe) runs one or a few, so its traffic is theirs. Empty for
/// any other program.
/// </param>
public sealed record NetworkProgram(string? ExePath, string? Description, IReadOnlyList<HostedService> Services);

/// <summary>A Windows service running in a Service Host.</summary>
/// <param name="Name">Its short name, e.g. "DoSvc".</param>
/// <param name="DisplayName">Its name in Windows' Services list, e.g. "Delivery Optimization".</param>
public sealed record HostedService(string Name, string DisplayName);

/// <summary>A network capture under way. Disposing it stops it.</summary>
public interface INetworkCapture : IDisposable;

/// <summary>Which way a packet went.</summary>
public enum PacketDirection
{
    /// <summary>From this PC to the remote address.</summary>
    Sent,

    /// <summary>From the remote address to this PC.</summary>
    Received,
}

/// <summary>The transport a packet used.</summary>
public enum PacketProtocol
{
    Tcp,
    Udp,
}

/// <summary>One packet a program sent or received.</summary>
/// <param name="ProcessId">The program that sent or received it.</param>
/// <param name="Remote">The other end's address.</param>
/// <param name="RemotePort">The other end's port. Only read, never sent to.</param>
/// <param name="Bytes">Its size.</param>
/// <param name="At">When Windows saw it.</param>
public readonly record struct NetworkPacket(
    int ProcessId,
    IPAddress Remote,
    int RemotePort,
    int Bytes,
    PacketDirection Direction,
    PacketProtocol Protocol,
    DateTimeOffset At);

/// <summary>Sends ICMP echoes (pings). There is no port to give, so no probe can ever reach a game's own port.</summary>
public interface IPinger
{
    /// <summary>
    /// Sends one echo to <paramref name="target"/> that routers drop after <paramref name="ttl"/> hops, and waits up to
    /// <paramref name="timeout"/> for the answer: the target's reply, the router where it ran out of hops, or nothing.
    /// </summary>
    Task<PingAnswer> PingAsync(IPAddress target, int ttl, TimeSpan timeout, CancellationToken cancellation = default);
}

/// <summary>What a ping got back.</summary>
public enum PingOutcome
{
    /// <summary>The target answered.</summary>
    Reply,

    /// <summary>A router on the way said the echo ran out of hops: a traceroute's answer.</summary>
    TtlExpired,

    /// <summary>Nothing came back in time.</summary>
    NoAnswer,
}

/// <summary>One ping's answer.</summary>
/// <param name="From">Who answered: the target, or the router where the echo ran out of hops. Null with no answer.</param>
/// <param name="RoundTripMs">From sending to the answer, timed finer than Windows' whole milliseconds.</param>
public sealed record PingAnswer(PingOutcome Outcome, IPAddress? From, double RoundTripMs)
{
    public static PingAnswer None { get; } = new(PingOutcome.NoAnswer, null, 0);
}

/// <summary>The PC's network adapters.</summary>
public interface INetworkInterfaces
{
    /// <summary>The router this PC sends internet traffic through (the default gateway), or null when there is none.</summary>
    IPAddress? DefaultGateway();

    /// <summary>
    /// Every network adapter Windows lists, physical and virtual. Reads only what any program may read: never Wi-Fi
    /// details that need location permission.
    /// </summary>
    IReadOnlyList<NetworkAdapterReading> Adapters();
}

/// <summary>What kind of link a network adapter is.</summary>
public enum NetworkMedium
{
    /// <summary>Anything else: a VPN tunnel, a phone's mobile data, a loopback.</summary>
    Other,
    Ethernet,
    WiFi,
}

/// <summary>One of the PC's network adapters, as the Wi-Fi check reads it.</summary>
/// <param name="Name">Windows' name for it, e.g. "Intel(R) Wi-Fi 6E AX211 160MHz".</param>
/// <param name="Medium">Ethernet, Wi-Fi or something else.</param>
/// <param name="Physical">
/// A real port or radio in the PC (or a dock or USB adapter plugged into it), not a virtual adapter (Hyper-V, a VPN,
/// Docker, Bluetooth) that also calls itself Ethernet.
/// </param>
/// <param name="Connected">Its cable is in, or it has joined a Wi-Fi network.</param>
/// <param name="CarriesInternet">Windows sends internet traffic through it: the routing table's choice.</param>
public sealed record NetworkAdapterReading(string Name, NetworkMedium Medium, bool Physical, bool Connected, bool CarriesInternet);
