using System.Net;
using Elynt.Core.Connection;

namespace Elynt.Core.Tests.Connection;

/// <summary>
/// ICMP echoes answered from a script: each address's round trips in turn, and the routers on the way to an address for
/// a traceroute. It records every echo sent, so a test can show where every probe went.
/// </summary>
public sealed class FakePinger : IPinger
{
    /// <summary>
    /// An ordinary echo leaves with Windows' 128 hops; one with fewer than this is a traceroute's, which takes the
    /// script's first answer when it reaches its target, without using one up.
    /// </summary>
    private const int TracerouteBelow = 64;

    private readonly Lock _gate = new();
    private readonly Dictionary<IPAddress, (double?[] RoundTrips, int Next)> _answers = [];
    private readonly Dictionary<IPAddress, IPAddress?[]> _routes = [];

    /// <summary>Every echo sent: where to, and the hops it was given.</summary>
    public List<(IPAddress Target, int Ttl)> Probes { get; } = [];

    /// <summary>
    /// <paramref name="address"/> answers its echoes with these round trips (ms) in turn, round and round; a null is
    /// an echo that gets no answer. An address with no script never answers.
    /// </summary>
    public FakePinger Answers(string address, params double?[] roundTripsMs)
    {
        lock (_gate)
            _answers[IPAddress.Parse(address)] = (roundTripsMs, 0);
        return this;
    }

    /// <summary>
    /// The routers on the way to <paramref name="target"/>, nearest first; a null one never answers. An echo given more
    /// hops than there are routers reaches the target.
    /// </summary>
    public FakePinger Route(string target, params string?[] hops)
    {
        lock (_gate)
            _routes[IPAddress.Parse(target)] = [.. hops.Select(h => h is null ? null : IPAddress.Parse(h))];
        return this;
    }

    /// <summary>The addresses echoes went to, each once.</summary>
    public IReadOnlyList<string> Targets()
    {
        lock (_gate)
            return [.. Probes.Select(p => p.Target.ToString()).Distinct()];
    }

    public Task<PingAnswer> PingAsync(IPAddress target, int ttl, TimeSpan timeout, CancellationToken cancellation = default)
    {
        lock (_gate)
        {
            Probes.Add((target, ttl));
            if (_routes.TryGetValue(target, out var hops) && ttl <= hops.Length)
                return Task.FromResult(hops[ttl - 1] is { } hop ? new PingAnswer(PingOutcome.TtlExpired, hop, ttl) : PingAnswer.None);
            if (!_answers.TryGetValue(target, out var script))
                return Task.FromResult(PingAnswer.None);
            var roundTrip = script.RoundTrips[script.Next % script.RoundTrips.Length];
            if (ttl >= TracerouteBelow)
                _answers[target] = script with { Next = script.Next + 1 };
            return Task.FromResult(roundTrip is { } ms ? new PingAnswer(PingOutcome.Reply, target, ms) : PingAnswer.None);
        }
    }
}
