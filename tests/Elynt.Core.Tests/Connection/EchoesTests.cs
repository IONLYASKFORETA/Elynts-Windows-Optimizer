using System.Net;
using Elynt.Core.Connection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Elynt.Core.Tests.Connection;

/// <summary>
/// The echoes the connection check during play and the connection tests both send, against scripted routers: a
/// traceroute's hops, a probe's round trip, an echo that fails outright, and the words both give a diagnosis.
/// </summary>
public sealed class EchoesTests
{
    private const string Server = "203.0.113.7";

    [Fact]
    public async Task A_traceroute_names_each_router_that_answers_nearest_first_and_stops_at_the_target()
    {
        var pinger = new FakePinger().Route(Server, "192.168.1.1", null, "198.51.100.1").Answers(Server, 20);
        var echoes = new Echoes(pinger, NullLogger.Instance);

        var hops = await Hops(echoes.HopsAsync(IPAddress.Parse(Server), maxHops: 30, silentHops: 5, TestContext.Current.CancellationToken));

        Assert.Equal(["192.168.1.1", "198.51.100.1"], hops);
        Assert.Equal([1, 2, 3, 4], pinger.Probes.Select(p => p.Ttl));
    }

    [Fact]
    public async Task A_traceroute_stops_after_enough_silent_hops_in_a_row()
    {
        var pinger = new FakePinger().Route(Server, "192.168.1.1", null, null, null, "198.51.100.1");
        var echoes = new Echoes(pinger, NullLogger.Instance);

        var hops = await Hops(echoes.HopsAsync(IPAddress.Parse(Server), maxHops: 30, silentHops: 3, TestContext.Current.CancellationToken));

        Assert.Equal(["192.168.1.1"], hops);
        Assert.Equal(4, pinger.Probes.Count);
    }

    [Fact]
    public async Task A_probe_adds_its_round_trip_and_an_echo_that_fails_outright_counts_as_lost()
    {
        var gate = new Lock();
        var answered = new PingSeries(IPAddress.Parse(Server));
        var failed = new PingSeries(IPAddress.Parse(Server));

        await new Echoes(new FakePinger().Answers(Server, 12), NullLogger.Instance).ProbeAsync(answered, gate, TestContext.Current.CancellationToken);
        await new Echoes(new FailingPinger(), NullLogger.Instance).ProbeAsync(failed, gate, TestContext.Current.CancellationToken);

        Assert.Equal([12.0], answered.Answered());
        Assert.Equal(1, answered.Count);
        Assert.Equal((0, 1), (failed.Answered().Length, failed.Count));
    }

    [Fact]
    public async Task A_probe_once_stopped_adds_nothing()
    {
        var series = new PingSeries(IPAddress.Parse(Server));
        using var stopped = new CancellationTokenSource();
        await stopped.CancelAsync();

        await new Echoes(new FailingPinger(cancelled: true), NullLogger.Instance).ProbeAsync(series, new Lock(), stopped.Token);

        Assert.Equal(0, series.Count);
    }

    [Fact]
    public void A_game_and_Check_my_connection_tell_a_problem_at_home_or_a_busy_line_the_same_way()
    {
        Assert.Equal(ConnectionWords.Of(ConnectionProblem.Home, Reach.Server), ConnectionWords.Of(ConnectionProblem.Home, Reach.Isp));
        Assert.StartsWith(ConnectionWords.Of(ConnectionProblem.BusyLine, Reach.Server), ConnectionWords.Of(ConnectionProblem.BusyLine, Reach.Isp));
        Assert.Equal("Steady all the way to Valve's relay: nothing on this PC needs fixing.", ConnectionWords.Of(ConnectionProblem.None, Reach.Relay));
    }

    private static async Task<List<string>> Hops(IAsyncEnumerable<IPAddress> hops)
    {
        var found = new List<string>();
        await foreach (var hop in hops)
            found.Add(hop.ToString());
        return found;
    }

    /// <summary>A pinger whose every echo fails outright, as with no network, or is cancelled.</summary>
    private sealed class FailingPinger(bool cancelled = false) : IPinger
    {
        public Task<PingAnswer> PingAsync(IPAddress target, int ttl, TimeSpan timeout, CancellationToken cancellation = default) =>
            cancelled ? Task.FromCanceled<PingAnswer>(cancellation) : throw new InvalidOperationException("No network.");
    }
}
