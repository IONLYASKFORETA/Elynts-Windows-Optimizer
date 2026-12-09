using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging;

namespace Elynt.Core.Connection;

/// <summary>
/// The connection check of one running game, in the service, from the game starting to it closing. The game's server
/// is its busiest internet address in Windows' kernel network events over a few seconds, found again every few seconds
/// because it changes between matches. A traceroute toward it finds the ISP's first router and the last router that
/// answers, and then the router, the ISP and the server each get one ICMP echo a second. Only echoes are ever sent:
/// never a packet to a game's port. A server that doesn't answer ping falls back to the last router before it, and if
/// that doesn't answer either, to timing the gaps between the game's own incoming packets.
/// </summary>
public sealed class ConnectionWatch : IDisposable
{
    /// <summary>Each target gets one probe this often.</summary>
    public static readonly TimeSpan ProbeEvery = TimeSpan.FromSeconds(1);

    /// <summary>How long the game's packets are counted before its busiest address is taken as its server.</summary>
    public static readonly TimeSpan FindEvery = TimeSpan.FromSeconds(5);

    /// <summary>A probe with no answer in this time is lost.</summary>
    public static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(1);

    /// <summary>Each target's numbers are over this many of its newest probes.</summary>
    public const int Probes = 100;

    /// <summary>
    /// Packets the busiest address needs in <see cref="FindEvery"/> to count as the server: 10 a second, under the
    /// 20 to 128 a second a game swaps with its server, and over a menu's odd web request.
    /// </summary>
    private const int ServerPackets = 50;

    /// <summary>Windows' own hops for an echo.</summary>
    private const int Ttl = 128;

    /// <summary>A traceroute goes no further than this many hops, as Windows' tracert.</summary>
    private const int MaxHops = 30;

    /// <summary>A traceroute stops after this many hops in a row with no answer: nothing further along will answer.</summary>
    private const int SilentHops = 5;

    /// <summary>
    /// A target spikes when its jitter (95th-percentile ping minus the lowest) reaches this, enough to feel in a fast
    /// game. A router on a cable stays near 0.
    /// </summary>
    private const double SpikeMs = 10;

    /// <summary>A target spikes when this share of its probes is lost.</summary>
    private const double LossPercent = 2;

    /// <summary>The diagnosis waits for this many probes to the server, or seconds of its packets.</summary>
    private const int DiagnoseAfter = 10;

    /// <summary>A target that hasn't answered any of this many probes doesn't answer ping, and is left alone.</summary>
    private const int SilentAfter = 5;

    /// <summary>Downstream timing is over this much of the game's newest packets from its server.</summary>
    private static readonly TimeSpan DownstreamOver = TimeSpan.FromSeconds(100);

    /// <summary>A gap between the server's packets this long is a stall: a quarter-second hitch players feel.</summary>
    private const double StallMs = 250;

    /// <summary>A gap this long isn't a stall: the game stopped talking to the server (a menu, a loading screen).</summary>
    private const double QuietMs = 5000;

    private readonly int _processId;
    private readonly bool _relay;
    private readonly NetworkAdapters _network;
    private readonly ILogger _log;
    private readonly Action<ConnectionCheck>? _live;
    private readonly Lock _gate = new();
    private readonly CancellationTokenSource _stopping = new();
    private readonly Dictionary<IPAddress, Window> _window = [];
    private readonly int _findTicks = (int)(FindEvery / ProbeEvery);
    private ITimer? _timer;
    private INetworkCapture? _capture;
    private long _ticks;
    private Target? _router;
    private Target? _isp;
    private Target? _server;
    private List<DateTimeOffset> _arrivals = [];
    private bool _traced;
    private IPAddress? _lastHop;
    private Target? _lastRouter;
    private bool _stopped;
    private bool _pingFailed;

    private ConnectionWatch(int processId, bool relay, NetworkAdapters network, ILogger log, Action<ConnectionCheck>? live)
    {
        _processId = processId;
        _relay = relay;
        _network = network;
        _log = log;
        _live = live;
    }

    /// <summary>
    /// Starts checking the connection of the game running as <paramref name="processId"/> from
    /// <paramref name="exePath"/>. <paramref name="live"/> gets the check each second once the server is found. Throws
    /// when the network capture can't start.
    /// </summary>
    public static ConnectionWatch Start(
        int processId, string exePath, NetworkAdapters network, TimeProvider clock, ILogger log, Action<ConnectionCheck>? live = null)
    {
        var watch = new ConnectionWatch(processId, SteamDatagramRelay.Plays(exePath), network, log, live);
        if (network.Interfaces.DefaultGateway() is { } gateway)
            watch._router = new Target(gateway);
        watch._capture = network.Events.Start(watch.OnPacket);
        watch._timer = clock.CreateTimer(_ => watch.Tick(), null, ProbeEvery, ProbeEvery);
        return watch;
    }

    /// <summary>
    /// Stops the check and gives it as it stands: null when the game talked to no server, so there was nothing to check.
    /// </summary>
    public ConnectionCheck? Stop()
    {
        lock (_gate)
        {
            if (_stopped)
                return null;
            _stopped = true;
        }
        // Outside the lock: stopping the capture waits for its last packets, which take the lock.
        Dispose();
        lock (_gate)
            return Check();
    }

    public void Dispose()
    {
        lock (_gate)
            _stopped = true;
        _timer?.Dispose();
        _capture?.Dispose();
        _stopping.Cancel();
    }

    /// <summary>
    /// One packet from the capture: the game's packets to and from internet addresses are counted, and the times of
    /// those it receives kept, for the server's downstream timing.
    /// </summary>
    private void OnPacket(NetworkPacket packet)
    {
        if (packet.ProcessId != _processId)
            return;
        var remote = Plain(packet.Remote);
        if (!IsInternet(remote))
            return;
        lock (_gate)
        {
            if (!_window.TryGetValue(remote, out var window))
                _window[remote] = window = new Window();
            window.Packets++;
            if (packet.Direction == PacketDirection.Received)
            {
                window.Received.Add(packet.At);
                if (remote.Equals(_server?.Address))
                    _arrivals.Add(packet.At);
            }
        }
    }

    private void Tick()
    {
        IPAddress? found;
        lock (_gate)
        {
            if (_stopped)
                return;
            _ticks++;
            found = _ticks % _findTicks == 0 ? FindServer() : null;
        }
        if (found is not null)
            _ = TraceAsync(found);

        Target[] targets;
        lock (_gate)
        {
            targets = [.. new[] { _router, _isp, FarEnd() }.OfType<Target>().Where(t => !t.Silent)];
            ForgetOldArrivals();
        }
        foreach (var target in targets)
            _ = ProbeAsync(target);

        ConnectionCheck? check;
        lock (_gate)
            check = _stopped ? null : Check();
        if (check is not null)
            _live?.Invoke(check);
    }

    /// <summary>
    /// The game's busiest internet address since the last look becomes its server, when it is busy enough and isn't
    /// already. Returns the new server, or null when it hasn't changed.
    /// </summary>
    private IPAddress? FindServer()
    {
        var busiest = _window.OrderByDescending(p => p.Value.Packets).ThenBy(p => p.Key.ToString(), StringComparer.Ordinal).FirstOrDefault();
        _window.Clear();
        if (busiest.Value is null || busiest.Value.Packets < ServerPackets || busiest.Key.Equals(_server?.Address))
            return null;
        _log.LogInformation("The game's server is now {Server}", busiest.Key);
        _server = new Target(busiest.Key);
        _arrivals = busiest.Value.Received;
        (_traced, _lastHop, _lastRouter) = (false, null, null);
        return busiest.Key;
    }

    /// <summary>
    /// Where the server's pings go: the server, or once it doesn't answer, the last router before it (when the
    /// traceroute found one past the ISP); null when neither answers, so nothing more is sent. Under the lock.
    /// </summary>
    private Target? FarEnd()
    {
        if (_server is not { Silent: true })
            return _server;
        if (_lastRouter is null && _lastHop is not null)
        {
            _log.LogInformation("The game's server {Server} doesn't answer ping, so the last router before it, {Router}, is pinged", _server.Address, _lastHop);
            _lastRouter = new Target(_lastHop);
        }
        return _lastRouter;
    }

    /// <summary>Keeps the server's packets from its newest 100 seconds, read in any order. Under the lock.</summary>
    private void ForgetOldArrivals()
    {
        if (_arrivals.Count == 0)
            return;
        var since = _arrivals.Max() - DownstreamOver;
        _arrivals.RemoveAll(at => at < since);
    }

    /// <summary>
    /// A traceroute toward the server, a hop at a time. Only two routers are kept: the ISP's first, the first one past
    /// the home network (a carrier's shared 100.64.0.0/10 address counts as the ISP's, as behind double NAT), and the
    /// last that answered, past the ISP, for when the server doesn't answer ping. Loss at the routers in between is
    /// usually routers slowing their own replies, so they are never pinged.
    /// </summary>
    private async Task TraceAsync(IPAddress server)
    {
        var hops = new List<IPAddress>();
        var silent = 0;
        for (var ttl = 1; ttl <= MaxHops && silent < SilentHops; ttl++)
        {
            var answer = await PingAsync(server, ttl);
            if (answer.Outcome == PingOutcome.Reply || _stopping.IsCancellationRequested)
                break;
            if (answer is { Outcome: PingOutcome.TtlExpired, From: { } hop })
            {
                hops.Add(Plain(hop));
                silent = 0;
            }
            else
                silent++;
        }

        lock (_gate)
        {
            if (_stopped || !server.Equals(_server?.Address))
                return;
            var isp = hops.FirstOrDefault(h => (IsInternet(h) || IsSharedByCarrier(h)) && !h.Equals(_router?.Address));
            if (!Equals(isp, _isp?.Address))
                _isp = isp is null ? null : new Target(isp);
            var pastIsp = isp is null ? -1 : hops.IndexOf(isp);
            _lastHop = hops.Skip(pastIsp + 1).LastOrDefault(h => !h.Equals(server) && !h.Equals(_router?.Address));
            _traced = true;
        }
    }

    private async Task ProbeAsync(Target target)
    {
        var answer = await PingAsync(target.Address, Ttl);
        if (_stopping.IsCancellationRequested)
            return;
        lock (_gate)
            target.Add(answer.Outcome == PingOutcome.Reply ? answer.RoundTripMs : null);
    }

    /// <summary>One echo; one that fails outright (no network) counts as unanswered.</summary>
    private async Task<PingAnswer> PingAsync(IPAddress target, int ttl)
    {
        try
        {
            return await _network.Pinger.PingAsync(target, ttl, ProbeTimeout, _stopping.Token);
        }
        catch (OperationCanceledException)
        {
            return PingAnswer.None;
        }
        catch (Exception ex)
        {
            if (!_pingFailed)
                _log.LogWarning(ex, "A ping to {Target} failed", target);
            _pingFailed = true;
            return PingAnswer.None;
        }
    }

    /// <summary>The check as it stands, or null before the server is found. Under the lock.</summary>
    private ConnectionCheck? Check()
    {
        if (_server is null)
            return null;
        var router = View(_router);
        var isp = View(_isp);
        var server = View(_server);
        var lastRouter = _server.Silent && _lastRouter is not null ? View(_lastRouter) : null;
        // The second fall-back, once the traceroute is done and no router before the server answers either.
        var downstream = _server.Silent && _traced && (_lastRouter is null ? _lastHop is null : _lastRouter.Silent) ? Downstream() : null;

        // The far end: the server's pings, the last router's in their place, or the game's own packets.
        var (far, ready) = downstream is not null ? (downstream.JitterMs >= SpikeMs || downstream.Stalls > 0, downstream.Packets > 0 && Span() >= DiagnoseAfter)
            : lastRouter is not null ? (Spikes(lastRouter.Numbers), _lastRouter!.Count >= DiagnoseAfter && lastRouter.Numbers is not null)
            : (Spikes(server.Numbers), _server.Count >= DiagnoseAfter && server.Numbers is not null);
        var problem = !ready ? ConnectionProblem.CantTell
            : Spikes(router.Numbers) ? ConnectionProblem.Home
            : Spikes(isp.Numbers) ? ConnectionProblem.BusyLine
            : far ? ConnectionProblem.RouteOrServer
            : ConnectionProblem.None;
        return new ConnectionCheck(router, isp, server, problem, Words(problem, _relay))
        {
            Relay = _relay,
            LastRouter = lastRouter,
            Downstream = downstream,
        };
    }

    private static PingTarget View(Target? target) =>
        new(target?.Address.ToString(), target?.Numbers()) { Silent = target?.Silent == true };

    /// <summary>
    /// Jitter and stalls from the gaps between the server's packets, sorted by Windows' own times, since buffers from
    /// each processor arrive in their own order. Null with too few packets. Under the lock.
    /// </summary>
    private DownstreamTiming? Downstream()
    {
        ForgetOldArrivals();
        var times = _arrivals.Order().ToList();
        var gaps = times.Zip(times.Skip(1), (a, b) => (b - a).TotalMilliseconds).Where(g => g < QuietMs).Order().ToList();
        if (gaps.Count == 0)
            return null;
        var middle = gaps.Count / 2;
        var median = gaps.Count % 2 == 1 ? gaps[middle] : (gaps[middle - 1] + gaps[middle]) / 2;
        var p95 = gaps[(int)Math.Ceiling(gaps.Count * 0.95) - 1];
        return new DownstreamTiming(p95 - median, gaps.Count(g => g >= StallMs), times.Count);
    }

    /// <summary>The seconds the server's kept packets cover. Under the lock.</summary>
    private double Span() => _arrivals.Count < 2 ? 0 : (_arrivals.Max() - _arrivals.Min()).TotalSeconds;

    private static bool Spikes(PingNumbers? numbers) => numbers is not null && (numbers.JitterMs >= SpikeMs || numbers.LossPercent >= LossPercent);

    private static string Words(ConnectionProblem problem, bool relay) => problem switch
    {
        ConnectionProblem.None => relay
            ? "Steady all the way to Valve's relay: nothing on this PC needs fixing."
            : "Steady all the way to the server: nothing on this PC needs fixing.",
        ConnectionProblem.Home => "The spikes start at your router, so the problem is at home: Wi-Fi, a cable or the router. A cable instead of Wi-Fi helps most.",
        ConnectionProblem.BusyLine => "Your router is steady but the line past it spikes, so the line is busy: something on your network may be downloading or uploading.",
        ConnectionProblem.RouteOrServer => relay
            ? "Only Valve's relay spikes, so the problem is the route to it or Valve's network, which nothing on this PC can fix."
            : "Only the server spikes, so the problem is the route to it or the server itself, which nothing on this PC can fix.",
        _ => "Still measuring: the diagnosis needs 10 seconds of pings to the server.",
    };

    /// <summary>An IPv4 address carried in IPv6 is read as IPv4.</summary>
    private static IPAddress Plain(IPAddress address) => address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;

    /// <summary>
    /// An address out on the internet: not this PC, the home network, a link-local or multicast address, or a carrier's
    /// shared range, none of which is a game server.
    /// </summary>
    private static bool IsInternet(IPAddress address)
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
    private static bool IsSharedByCarrier(IPAddress address) =>
        address.AddressFamily == AddressFamily.InterNetwork && address.GetAddressBytes() is [100, >= 64 and <= 127, ..];

    /// <summary>One internet address the game swapped packets with since the last look for its server.</summary>
    private sealed class Window
    {
        public int Packets { get; set; }

        /// <summary>When Windows saw each packet the game received from it.</summary>
        public List<DateTimeOffset> Received { get; } = [];
    }

    /// <summary>One address the check pings, and its newest probes.</summary>
    private sealed class Target(IPAddress address)
    {
        private readonly Queue<double?> _probes = new();
        private bool _answered;

        public IPAddress Address { get; } = address;

        /// <summary>How many probes it has been sent and answered or lost.</summary>
        public int Count { get; private set; }

        /// <summary>It hasn't answered any of its first probes: it doesn't answer ping.</summary>
        public bool Silent => !_answered && Count >= SilentAfter;

        /// <summary>A probe's round trip, or null when it was lost. Only the newest 100 are kept.</summary>
        public void Add(double? roundTripMs)
        {
            Count++;
            _answered |= roundTripMs is not null;
            _probes.Enqueue(roundTripMs);
            if (_probes.Count > Probes)
                _probes.Dequeue();
        }

        /// <summary>Median, jitter (95th percentile minus the lowest) and loss over the newest probes; null with no answer.</summary>
        public PingNumbers? Numbers()
        {
            var answered = _probes.OfType<double>().Order().ToList();
            if (answered.Count == 0)
                return null;
            var middle = answered.Count / 2;
            var median = answered.Count % 2 == 1 ? answered[middle] : (answered[middle - 1] + answered[middle]) / 2;
            var p95 = answered[(int)Math.Ceiling(answered.Count * 0.95) - 1];
            var loss = (_probes.Count - answered.Count) * 100.0 / _probes.Count;
            return new PingNumbers(median, p95 - answered[0], loss, _probes.Count);
        }
    }
}
