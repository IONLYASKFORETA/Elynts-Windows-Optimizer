using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging;

namespace Elynt.Core.Connection;

/// <summary>
/// The connection check of one running game, in the service, from the game starting to it closing. The game's server
/// is its busiest internet address in Windows' kernel network events over a few seconds, found again every few seconds
/// because it changes between matches. A traceroute toward it finds the ISP's first router, and then the router, the
/// ISP and the server each get one ICMP echo a second. Only echoes are ever sent: never a packet to a game's port.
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

    /// <summary>The diagnosis waits for this many probes to the server.</summary>
    private const int DiagnoseAfter = 10;

    private readonly int _processId;
    private readonly NetworkAdapters _network;
    private readonly ILogger _log;
    private readonly Action<ConnectionCheck>? _live;
    private readonly Lock _gate = new();
    private readonly CancellationTokenSource _stopping = new();
    private readonly Dictionary<IPAddress, int> _packets = [];
    private readonly int _findTicks = (int)(FindEvery / ProbeEvery);
    private ITimer? _timer;
    private INetworkCapture? _capture;
    private long _ticks;
    private Target? _router;
    private Target? _isp;
    private Target? _server;
    private bool _stopped;
    private bool _pingFailed;

    private ConnectionWatch(int processId, NetworkAdapters network, ILogger log, Action<ConnectionCheck>? live)
    {
        _processId = processId;
        _network = network;
        _log = log;
        _live = live;
    }

    /// <summary>
    /// Starts checking the connection of the game running as <paramref name="processId"/>. <paramref name="live"/>
    /// gets the check each second once the server is found. Throws when the network capture can't start.
    /// </summary>
    public static ConnectionWatch Start(int processId, NetworkAdapters network, TimeProvider clock, ILogger log, Action<ConnectionCheck>? live = null)
    {
        var watch = new ConnectionWatch(processId, network, log, live);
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

    /// <summary>One packet from the capture: the game's packets to and from internet addresses are counted.</summary>
    private void OnPacket(NetworkPacket packet)
    {
        if (packet.ProcessId != _processId)
            return;
        var remote = Plain(packet.Remote);
        if (!IsInternet(remote))
            return;
        lock (_gate)
            _packets[remote] = _packets.GetValueOrDefault(remote) + 1;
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
            targets = [.. new[] { _router, _isp, _server }.OfType<Target>()];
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
        var busiest = _packets.OrderByDescending(p => p.Value).ThenBy(p => p.Key.ToString(), StringComparer.Ordinal).FirstOrDefault();
        _packets.Clear();
        if (busiest.Value < ServerPackets || busiest.Key.Equals(_server?.Address))
            return null;
        _log.LogInformation("The game's server is now {Server}", busiest.Key);
        _server = new Target(busiest.Key);
        return busiest.Key;
    }

    /// <summary>
    /// A traceroute toward the server, a hop at a time. Only the ISP's first router is kept: the first one past the home
    /// network (a carrier's shared 100.64.0.0/10 address counts as the ISP's, as behind double NAT).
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
        var problem = Diagnose(router.Numbers, isp.Numbers, server.Numbers, _server.Count);
        return new ConnectionCheck(router, isp, server, problem, Words(problem));
    }

    private static PingTarget View(Target? target) => new(target?.Address.ToString(), target?.Numbers());

    /// <summary>
    /// Where the problem is, from where the spikes start: at the router, everything after it spikes too, so the nearest
    /// target that spikes is where the trouble is.
    /// </summary>
    private static ConnectionProblem Diagnose(PingNumbers? router, PingNumbers? isp, PingNumbers? server, int serverProbes) =>
        serverProbes < DiagnoseAfter ? ConnectionProblem.CantTell
        : Spikes(router) ? ConnectionProblem.Home
        : Spikes(isp) ? ConnectionProblem.BusyLine
        : Spikes(server) ? ConnectionProblem.RouteOrServer
        : server is null ? ConnectionProblem.CantTell
        : ConnectionProblem.None;

    private static bool Spikes(PingNumbers? numbers) => numbers is not null && (numbers.JitterMs >= SpikeMs || numbers.LossPercent >= LossPercent);

    private static string Words(ConnectionProblem problem) => problem switch
    {
        ConnectionProblem.None => "Steady all the way to the server: nothing on this PC needs fixing.",
        ConnectionProblem.Home => "The spikes start at your router, so the problem is at home: Wi-Fi, a cable or the router. A cable instead of Wi-Fi helps most.",
        ConnectionProblem.BusyLine => "Your router is steady but the line past it spikes, so the line is busy: something on your network may be downloading or uploading.",
        ConnectionProblem.RouteOrServer => "Only the server spikes, so the problem is the route to it or the server itself, which nothing on this PC can fix.",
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

    /// <summary>One address the check pings, and its newest probes.</summary>
    private sealed class Target(IPAddress address)
    {
        private readonly Queue<double?> _probes = new();

        public IPAddress Address { get; } = address;

        /// <summary>How many probes it has been sent and answered or lost.</summary>
        public int Count { get; private set; }

        /// <summary>A probe's round trip, or null when it was lost. Only the newest 100 are kept.</summary>
        public void Add(double? roundTripMs)
        {
            Count++;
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
