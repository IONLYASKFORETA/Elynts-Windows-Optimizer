using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using Elynt.Core.Connection;

namespace Elynt.Windows;

/// <summary>
/// ICMP echoes through Windows' own ping (.NET's <see cref="Ping"/>). Windows reports whole milliseconds, too coarse for
/// jitter, so each echo is timed with a stopwatch instead. An echo has no port, so it can never reach a game's port.
/// </summary>
public sealed class WindowsPinger : IPinger
{
    /// <summary>The 32 bytes Windows' own ping sends.</summary>
    private static readonly byte[] Payload = new byte[32];

    public async Task<PingAnswer> PingAsync(IPAddress target, int ttl, TimeSpan timeout, CancellationToken cancellation = default)
    {
        using var ping = new Ping();
        var timer = Stopwatch.StartNew();
        var reply = await ping.SendPingAsync(target, timeout, Payload, new PingOptions(ttl, dontFragment: true), cancellation);
        var ms = timer.Elapsed.TotalMilliseconds;
        return reply.Status switch
        {
            IPStatus.Success => new PingAnswer(PingOutcome.Reply, reply.Address, ms),
            IPStatus.TtlExpired or IPStatus.TimeExceeded => new PingAnswer(PingOutcome.TtlExpired, reply.Address, ms),
            _ => PingAnswer.None,
        };
    }
}
