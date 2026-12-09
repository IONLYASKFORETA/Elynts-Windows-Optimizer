using System.Net;
using Elynt.Core.Connection;

namespace Elynt.Core.Tests.Connection;

/// <summary>
/// Kernel network events that play scripted packets, as Windows would report them, to the capture running now. It can
/// also fail to start, with a reason.
/// </summary>
public sealed class FakeNetworkEvents : INetworkEvents
{
    private Action<NetworkPacket>? _running;
    private string? _failNext;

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

    private sealed class Capture(FakeNetworkEvents events, Action<NetworkPacket> packet) : INetworkCapture
    {
        public void Dispose()
        {
            if (events._running == packet)
                events._running = null;
        }
    }
}
