using System.Net;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging;

namespace Elynt.Core.Connection;

/// <summary>
/// The app's ICMP echoes, sent the same way by the connection check during play (<see cref="ConnectionWatch"/>) and the
/// connection tests the user starts (<see cref="ConnectionTests"/>): a traceroute a hop at a time, and one probe at a
/// time of a <see cref="PingSeries"/>. An echo that fails outright (no network) counts as unanswered, and only the first
/// such failure is logged. Once cancelled, a traceroute stops and a probe adds nothing.
/// </summary>
internal sealed class Echoes(IPinger pinger, ILogger log)
{
    /// <summary>Windows' own hops for an echo.</summary>
    private const int Ttl = 128;

    private bool _failed;

    /// <summary>
    /// A traceroute toward <paramref name="target"/>: each router that answers on the way, nearest first, as a plain
    /// address. It stops at the target, after <paramref name="maxHops"/>, or after <paramref name="silentHops"/> hops in a
    /// row with no answer, and throws <see cref="OperationCanceledException"/> once cancelled.
    /// </summary>
    public async IAsyncEnumerable<IPAddress> HopsAsync(
        IPAddress target, int maxHops, int silentHops, [EnumeratorCancellation] CancellationToken cancellation)
    {
        var silent = 0;
        for (var ttl = 1; ttl <= maxHops && silent < silentHops; ttl++)
        {
            cancellation.ThrowIfCancellationRequested();
            var answer = await SendAsync(target, ttl, cancellation);
            if (answer.Outcome == PingOutcome.Reply)
                yield break;
            if (answer is { Outcome: PingOutcome.TtlExpired, From: { } hop })
            {
                yield return PingSeries.Plain(hop);
                silent = 0;
            }
            else
                silent++;
        }
    }

    /// <summary>
    /// One probe of <paramref name="target"/>: its round trip, or a loss, added under <paramref name="gate"/>. A probe
    /// cancelled before it is added adds nothing.
    /// </summary>
    public async Task ProbeAsync(PingSeries target, Lock gate, CancellationToken cancellation)
    {
        try
        {
            var answer = await SendAsync(target.Address, Ttl, cancellation);
            if (cancellation.IsCancellationRequested)
                return;
            lock (gate)
                target.Add(answer.Outcome == PingOutcome.Reply ? answer.RoundTripMs : null);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
        }
    }

    private async Task<PingAnswer> SendAsync(IPAddress target, int ttl, CancellationToken cancellation)
    {
        try
        {
            return await pinger.PingAsync(target, ttl, ConnectionWatch.ProbeTimeout, cancellation);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            if (!_failed)
                log.LogWarning(ex, "A ping to {Target} failed", target);
            _failed = true;
            return PingAnswer.None;
        }
    }
}
