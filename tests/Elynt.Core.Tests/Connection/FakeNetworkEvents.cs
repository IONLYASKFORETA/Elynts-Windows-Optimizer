using System.Net;
using Elynt.Core.Connection;

namespace Elynt.Core.Tests.Connection;

/// <summary>
/// Kernel network events that play scripted packets, as Windows would report them, to the capture running now, and the
/// programs running as each process, as Windows names them, while they run. It can also fail to start, with a reason.
/// </summary>
public sealed class FakeNetworkEvents : INetworkEvents
{
    private readonly Lock _gate = new();
    private readonly Dictionary<int, NetworkProgram> _programs = [];
    private Action<NetworkPacket>? _running;
    private string? _failNext;

    /// <summary>
    /// The program <paramref name="exePath"/> runs as process <paramref name="processId"/>, its .exe described as
    /// <paramref name="description"/>, hosting <paramref name="services"/> (a Service Host's).
    /// </summary>
    public FakeNetworkEvents Runs(int processId, string? exePath, string? description = null, params HostedService[] services)
    {
        lock (_gate)
            _programs[processId] = new NetworkProgram(exePath, description, services);
        return this;
    }

    /// <summary>The process has closed, so Windows can no longer name it.</summary>
    public void Closes(int processId)
    {
        lock (_gate)
            _programs.Remove(processId);
    }

    /// <summary>How many times a program was asked for, so a test can see each is named once.</summary>
    public int Named { get; private set; }

    public NetworkProgram? ProgramOf(int processId)
    {
        lock (_gate)
        {
            Named++;
            return _programs.GetValueOrDefault(processId);
        }
    }

    /// <summary>How many captures were started.</summary>
    public int Starts { get; private set; }

    /// <summary>A capture is running now.</summary>
    public bool Running => _running is not null;

    /// <summary>The next capture can't start, for this reason.</summary>
    public void FailNext(string reason) => _failNext = reason;

    public INetworkCapture Start(Action<NetworkPacket> packet)
    {
        Starts++;
        if (_failNext is { } reason)
        {
            _failNext = null;
            throw new InvalidOperationException(reason);
        }
        _running = packet;
        return new Capture(this, packet);
    }

    /// <summary>The capture running now reads these packets, in order; with none running they are lost.</summary>
    public void Play(params IEnumerable<NetworkPacket>[] packets)
    {
        foreach (var packet in packets.SelectMany(p => p))
            _running?.Invoke(packet);
    }

    /// <summary>
    /// <paramref name="count"/> packets between a program and one remote address, <paramref name="every"/> apart from
    /// <paramref name="from"/> (each packet's own time, as Windows stamps it).
    /// </summary>
    public static IEnumerable<NetworkPacket> Traffic(
        int processId, string remote, int count, DateTimeOffset from, TimeSpan every,
        PacketDirection direction = PacketDirection.Received, PacketProtocol protocol = PacketProtocol.Udp, int port = 7000, int bytes = 120)
    {
        var address = IPAddress.Parse(remote);
        for (var i = 0; i < count; i++)
            yield return new NetworkPacket(processId, address, port, bytes, direction, protocol, from + every * i);
    }

    /// <summary>The bytes in a scripted packet of a big transfer: 64 KB, the most Windows hands the network card at once.</summary>
    public const int TransferPacket = 64 * 1024;

    /// <summary>
    /// A program moving <paramref name="bytes"/> to or from one internet address over TCP, in 64 KB packets
    /// <paramref name="every"/> apart from <paramref name="from"/>, as an upload or a download does.
    /// </summary>
    public static IEnumerable<NetworkPacket> Transfer(
        int processId, PacketDirection direction, long bytes, DateTimeOffset from, TimeSpan every, string remote = "203.0.113.80")
    {
        var count = (int)Math.Ceiling(bytes / (double)TransferPacket);
        return Traffic(processId, remote, count, from, every, direction, PacketProtocol.Tcp, port: 443, bytes: TransferPacket);
    }

    private sealed class Capture(FakeNetworkEvents events, Action<NetworkPacket> packet) : INetworkCapture
    {
        public void Dispose()
        {
            if (events._running == packet)
                events._running = null;
        }
    }
}
