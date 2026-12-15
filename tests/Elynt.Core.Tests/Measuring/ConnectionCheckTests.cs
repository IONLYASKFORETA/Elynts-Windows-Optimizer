using Elynt.Core.Connection;
using Elynt.Core.Games;
using Elynt.Core.Journal;
using Elynt.Core.Measuring;
using Elynt.Core.Tests.Connection;
using Elynt.Core.Tests.Profiles;
using Elynt.Core.Tweaks;
using Microsoft.Extensions.Time.Testing;

namespace Elynt.Core.Tests.Measuring;

/// <summary>
/// The connection check in every play session: the game's server found from scripted kernel network events, pings to
/// the router, the ISP and that server from a scripted pinger, and what the Results commands and the live readout say.
/// </summary>
public sealed class ConnectionCheckTests : IDisposable
{
    private const string User = "S-1-5-21-test";
    private const string Valorant = @"C:\Riot Games\VALORANT\live\VALORANT.exe";
    private const string Cs2 = @"C:\Steam\steamapps\common\Counter-Strike Global Offensive\game\bin\win64\cs2.exe";
    private const int Game = 100;

    // The router, the ISP's first router and VALORANT's server, in the ranges kept for examples.
    private const string Router = "192.168.1.1";
    private const string Isp = "198.51.100.1";
    private const string Server = "203.0.113.7";

    private static readonly TimeSpan Minutes3 = TimeSpan.FromMinutes(3);

    private readonly FakeGameSources _pc = new FakeGameSources().File(Valorant).File(Cs2);
    private readonly InMemoryGameStore _gameStore = new();
    private readonly InMemorySessionStore _sessions = new();
    private readonly ChangeJournal _journal = new(new InMemoryJournalStore());
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 9, 19, 0, 0, TimeSpan.Zero));
    private readonly FakeProcessEvents _events = new();
    private readonly FakeFrameCapture _capture = new();
    private readonly LiveFeed _live = new();
    private readonly FakeNetworkEvents _packets = new();
    private readonly FakePinger _pinger = new FakePinger().Route(Server, Router, Isp, "198.51.100.9").Answers(Router, 1).Answers(Isp, 9).Answers(Server, 28);
    private readonly FakeNetworkInterfaces _interfaces = new(Router);
    private readonly SessionRecorder _recorder;

    public ConnectionCheckTests()
    {
        _recorder = new SessionRecorder(_events, _capture, EngineFor, _clock, live: _live,
            network: new NetworkAdapters(_packets, _pinger, _interfaces));
        Assert.True(Engine.AddGame(Valorant).Succeeded);
    }

    public void Dispose() => _recorder.Dispose();

    private Engine Engine => EngineFor(User);

    private Engine EngineFor(string user) => new(
        Catalogue.Default,
        new SystemAdapters(new FakeRegistry(), new FakeSystemInfo(), Games: _pc),
        _journal,
        user,
        clock: _clock,
        gameStore: _gameStore,
        sessions: _sessions,
        live: _live);

    private DateTimeOffset _startedAt;

    private string _playing = Valorant;

    /// <summary>VALORANT (or another game) starts, and its frames play out over 3 minutes.</summary>
    private void Start(string exe = Valorant)
    {
        _capture.Next(FakeFrameCapture.Steady(100, Minutes3));
        _startedAt = _clock.GetUtcNow();
        _playing = exe;
        _events.Start(Game, exe, User);
    }

    /// <summary>The game receives packets from an address, one every 20 ms from now on.</summary>
    private IEnumerable<NetworkPacket> Traffic(string remote, int count, int processId = Game) =>
        FakeNetworkEvents.Traffic(processId, remote, count, _clock.GetUtcNow(), TimeSpan.FromMilliseconds(20));

    /// <summary>VALORANT closes, at the end of its 3 minutes or now if later, and its session's connection check.</summary>
    private ConnectionCheck? Close()
    {
        var end = _startedAt + Minutes3;
        if (end > _clock.GetUtcNow())
            _clock.Advance(end - _clock.GetUtcNow());
        _events.Exit(Game);
        return Engine.GetGameReport(_playing).Sessions[0].Connection;
    }

    /// <summary>The echoes sent to one address with Windows' full hops: pings, not a traceroute's.</summary>
    private int PingsTo(string address) => _pinger.Probes.Count(p => p.Target.ToString() == address && p.Ttl >= 64);

    [Fact]
    public void The_games_server_is_its_busiest_internet_address_over_a_few_seconds()
    {
        Start();
        // Its own loopback, a PC on the LAN and a multicast group are busier, and so is another program, but none counts.
        _packets.Play(
            Traffic("127.0.0.1", 500), Traffic("192.168.1.20", 400), Traffic("239.255.255.250", 300),
            Traffic("203.0.113.99", 1000, processId: 200),
            Traffic("203.0.113.50", 40), Traffic(Server, 250));
        _clock.Advance(TimeSpan.FromSeconds(5));

        var check = Close();

        Assert.Equal(Server, check?.Server.Address);
    }

    [Fact]
    public void Router_isp_and_server_each_get_median_ping_jitter_and_loss_over_their_last_100_probes()
    {
        Start();
        _packets.Play(Traffic(Server, 250));
        // A minute of a slow server, then a hundred probes that repeat: 85 at 20 ms, 5 spikes to 60 ms and 10 lost.
        _pinger.Answers(Server, 200);
        _clock.Advance(TimeSpan.FromMinutes(1));
        _pinger.Answers(Server, [.. Enumerable.Range(0, 100).Select(i => i % 10 == 0 ? null : i % 20 == 5 ? 60 : (double?)20)]);

        var check = Close();

        Assert.NotNull(check);
        // Of the server's 90 answers the middle is 20 ms and the 95th percentile 60 ms, so jitter is 60 - 20.
        Assert.Equal(
            [(Router, 1d, 0d, 0d, 100), (Isp, 9d, 0d, 0d, 100), (Server, 20d, 40d, 10d, 100)],
            new[] { check.Router, check.Isp, check.Server }.Select(t => (t.Address, t.Numbers!.MedianMs, t.Numbers.JitterMs, t.Numbers.LossPercent, t.Numbers.Probes)));
    }

    public static TheoryData<double?[], double?[], double?[], ConnectionProblem> Diagnoses => new()
    {
        // Steady: a router on a cable at 1 ms, the line and the server flat.
        { [1], [9], [28], ConnectionProblem.None },
        // Wi-Fi: every fourth ping 30 ms late at the router, and so at everything past it.
        { [1, 1, 1, 30], [9, 9, 9, 38], [28, 28, 28, 57], ConnectionProblem.Home },
        // A busy line: the router flat, spikes from the ISP on.
        { [1], [9, 9, 9, 50], [28, 28, 28, 69], ConnectionProblem.BusyLine },
        // Spikes at the server only.
        { [1], [9], [28, 28, 28, 60], ConnectionProblem.RouteOrServer },
        // Loss at the server only: one ping in 20.
        { [1], [9], [.. Enumerable.Repeat<double?>(28, 19), null], ConnectionProblem.RouteOrServer },
    };

    [Theory]
    [MemberData(nameof(Diagnoses))]
    public void The_diagnosis_is_where_the_spikes_start(double?[] router, double?[] isp, double?[] server, ConnectionProblem problem)
    {
        _pinger.Answers(Router, router).Answers(Isp, isp).Answers(Server, server);
        Start();
        _packets.Play(Traffic(Server, 250));

        Assert.Equal(problem, Close()?.Problem);
    }

    [Fact]
    public void The_diagnosis_says_in_plain_words_where_the_problem_is()
    {
        _pinger.Answers(Server, 28, 28, 28, 60);
        Start();
        _packets.Play(Traffic(Server, 250));

        Assert.Equal(
            "Only the server spikes, so the problem is the route to it or the server itself, which nothing on this PC can fix.",
            Close()?.Diagnosis);
    }

    public static TheoryData<string?[], string> Routes => new()
    {
        // The first router past the home network.
        { [Router, Isp, "198.51.100.9"], Isp },
        // Behind double NAT: the second router at home is private too, and a carrier's shared address is the ISP's.
        { [Router, "10.0.0.1", "100.72.0.1", Isp, "198.51.100.9"], "100.72.0.1" },
        { [Router, "172.16.0.1", Isp], Isp },
        // A router that doesn't answer is passed over.
        { [Router, null, Isp], Isp },
    };

    [Theory]
    [MemberData(nameof(Routes))]
    public void The_isp_is_the_first_router_past_the_home_network(string?[] route, string isp)
    {
        _pinger.Route(Server, route).Answers(isp, 9);
        Start();
        _packets.Play(Traffic(Server, 250));

        Assert.Equal(isp, Close()?.Isp.Address);
    }

    [Fact]
    public void Probes_go_only_to_the_router_the_isp_and_the_server_and_only_the_traceroute_runs_out_of_hops()
    {
        Start();
        _packets.Play(Traffic(Server, 250));

        Close();

        // Echoes carry no port, so none can reach a game's port; and the routers between the ISP and the server are
        // only ever reached by the traceroute, never pinged.
        Assert.Equal([Router, Server, Isp], _pinger.Targets());
        Assert.All(_pinger.Probes.Where(p => p.Ttl < 64), p => Assert.Equal(Server, p.Target.ToString()));
        Assert.Equal([1, 2, 3, 4], _pinger.Probes.Where(p => p.Ttl < 64).Select(p => p.Ttl));
    }

    [Fact]
    public void The_server_is_found_again_when_the_game_moves_to_another()
    {
        const string NextServer = "203.0.113.20";
        _pinger.Route(NextServer, Router, Isp, "198.51.100.9").Answers(NextServer, 35);
        Start();
        _packets.Play(Traffic(Server, 250));
        _clock.Advance(TimeSpan.FromMinutes(1));

        // The next match: its server is busier now, and the first one has gone quiet.
        _packets.Play(Traffic(Server, 10), Traffic(NextServer, 250));
        var check = Close();

        Assert.Equal((NextServer, 35d), (check?.Server.Address, check?.Server.Numbers?.MedianMs));
    }

    [Fact]
    public void A_game_that_talks_to_no_server_has_no_connection_check()
    {
        Start();
        // A single-player game: a few web requests from its menu, too few to be a server.
        _packets.Play(Traffic(Server, 20));

        Assert.Null(Close());
        Assert.Equal([Router], _pinger.Targets());
    }

    [Fact]
    public void The_results_list_has_the_last_sessions_connection_check()
    {
        Start();
        _packets.Play(Traffic(Server, 250));
        Close();

        var latest = Assert.Single(Engine.ListResults().Games).Latest;

        Assert.Equal(
            [1d, 9d, 28d],
            new[] { latest?.Connection?.Router, latest?.Connection?.Isp, latest?.Connection?.Server }.Select(t => t?.Numbers?.MedianMs));
    }

    [Fact]
    public void A_network_capture_that_cant_start_leaves_the_session_without_a_connection_check()
    {
        _packets.FailNext("Access is denied.");
        Start();

        Assert.Null(Close());
        Assert.Equal(1, Engine.ListResults().Games[0].Sessions);
    }

    [Fact(Timeout = 10_000)]
    public async Task The_live_readout_shows_the_connection_once_the_server_is_found()
    {
        var ct = TestContext.Current.CancellationToken;
        Start();
        var readouts = new List<LiveReadout>();
        var watching = Engine.WatchLiveAsync(Valorant, new Collect(readouts), ct);

        _packets.Play(Traffic(Server, 250));
        _clock.Advance(TimeSpan.FromSeconds(6));
        _events.Exit(Game);
        await watching.WaitAsync(ct);

        // The frames' second, then a connection readout each second from the fifth, when the server was found.
        Assert.Equal(
            [null, (Server, 1), (Server, 2)],
            readouts.Select(r => r.Connection is { } c ? (c.Server.Address, c.Server.Numbers!.Probes) : ((string?, int)?)null));
        Assert.Equal((1d, 9d, 28d), (readouts[^1].Connection!.Router.Numbers!.MedianMs, readouts[^1].Connection!.Isp.Numbers!.MedianMs, readouts[^1].Connection!.Server.Numbers!.MedianMs));
    }

    [Fact]
    public void A_server_that_never_answers_doesnt_answer_ping_and_the_last_router_before_it_is_pinged_instead()
    {
        const string LastRouter = "198.51.100.17";
        _pinger.Route(Server, Router, Isp, "198.51.100.9", LastRouter).Answers(LastRouter, 31).Answers(Server, [null]);
        Start();
        _packets.Play(Traffic(Server, 250));

        var check = Close()!;

        // Never "100% loss": after 5 unanswered pings the server is left alone.
        Assert.Equal((true, null), (check.Server.Silent, check.Server.Numbers));
        Assert.Equal(5, PingsTo(Server));
        Assert.Equal((LastRouter, 31d, false), (check.LastRouter?.Address, check.LastRouter?.Numbers?.MedianMs, check.LastRouter?.Silent));
        Assert.Null(check.Downstream);
        Assert.Equal(ConnectionProblem.None, check.Problem);
    }

    [Fact]
    public void When_the_last_router_doesnt_answer_either_jitter_and_stalls_are_timed_from_the_games_own_packets()
    {
        const string LastRouter = "198.51.100.9";
        _pinger.Route(Server, Router, Isp, LastRouter).Answers(Server, [null]);
        Start();
        // A server sending every 20 ms for 100 seconds, its packets stamped by Windows: one in ten 15 ms late (a 35 ms
        // gap, then a 5 ms one), and one stall of 400 ms. They are read out of order, as buffers from each CPU are.
        var at = _clock.GetUtcNow();
        var times = new List<DateTimeOffset>();
        for (var i = 0; i < 5000; i++)
        {
            at += TimeSpan.FromMilliseconds(i == 2500 ? 400 : 20);
            times.Add(i % 10 == 5 ? at.AddMilliseconds(15) : at);
        }
        _packets.Play(times.Select((t, i) => new NetworkPacket(Game, System.Net.IPAddress.Parse(Server), 27015, 200, PacketDirection.Received, PacketProtocol.Udp, t))
            .OrderBy(p => p.At.Millisecond % 7));

        var check = Close()!;

        Assert.True(check.Server.Silent);
        Assert.Equal((LastRouter, true), (check.LastRouter?.Address, check.LastRouter?.Silent));
        Assert.Equal((5, 5), (PingsTo(Server), PingsTo(LastRouter)));
        // The usual gap is 20 ms and the 95th percentile 35 ms, so downstream jitter is 35 - 20.
        Assert.Equal((15d, 1), (check.Downstream?.JitterMs, check.Downstream?.Stalls));
        Assert.Equal(ConnectionProblem.RouteOrServer, check.Problem);
    }

    [Fact]
    public void A_server_that_answered_and_then_stopped_shows_its_loss()
    {
        _pinger.Answers(Server, [.. Enumerable.Repeat<double?>(28, 10), .. Enumerable.Repeat<double?>(null, 90)]);
        Start();
        _packets.Play(Traffic(Server, 250));

        var check = Close()!;

        Assert.Equal((false, 90d), (check.Server.Silent, check.Server.Numbers?.LossPercent));
        Assert.Null(check.LastRouter);
    }

    [Fact]
    public void Counter_Strike_2_is_labelled_as_measuring_valves_nearest_relay()
    {
        Assert.True(Engine.AddGame(Cs2).Succeeded);
        _pinger.Answers(Server, 28, 28, 28, 60);
        Start(Cs2);
        _packets.Play(Traffic(Server, 250));

        var check = Close()!;

        Assert.True(check.Relay);
        Assert.Equal(
            "Only Valve's relay spikes, so the problem is the route to it or Valve's network, which nothing on this PC can fix.",
            check.Diagnosis);
    }

    [Fact]
    public void Other_games_are_measured_to_their_own_server()
    {
        Start();
        _packets.Play(Traffic(Server, 250));

        Assert.False(Close()!.Relay);
    }

    private sealed class Collect(List<LiveReadout> into) : IProgress<LiveReadout>
    {
        public void Report(LiveReadout value) => into.Add(value);
    }
}
