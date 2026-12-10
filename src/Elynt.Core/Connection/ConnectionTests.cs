using System.Globalization;
using System.Net;
using Elynt.Core.Checks;
using Microsoft.Extensions.Logging;

namespace Elynt.Core.Connection;

/// <summary>
/// Check my connection's last run: ten seconds of pings to the router and the ISP, with no game needed, and the same
/// plain-words diagnosis as a play session's connection check.
/// </summary>
/// <param name="RanAt">When the test started.</param>
/// <param name="Router">The router (the default gateway): spikes here are at home.</param>
/// <param name="Isp">The ISP's first router: spikes here with a steady router mean a busy line.</param>
/// <param name="Problem">Where the problem is, from the split: home, a busy line, none, or can't tell.</param>
/// <param name="Diagnosis">The same in plain words.</param>
public sealed record ConnectionTestResult(DateTimeOffset RanAt, PingTarget Router, PingTarget Isp, ConnectionProblem Problem, string Diagnosis);

/// <summary>How much lag a busy line adds, by bufferbloat.net's thresholds.</summary>
public enum BufferbloatGrade
{
    /// <summary>The test couldn't measure the line (no router, or the ISP doesn't answer ping).</summary>
    CantTell,

    /// <summary>Under about 25 ms extra: bufferbloat is under control.</summary>
    Fine,

    /// <summary>Between about 25 and 50 ms extra: some bufferbloat.</summary>
    Some,

    /// <summary>Over about 50 ms extra: bufferbloat.</summary>
    Bufferbloat,
}

/// <summary>
/// The bufferbloat test's last run: the ISP's ping while the line was quiet and while the user ran a web speed test,
/// judged by bufferbloat.net's thresholds. The app never makes the load itself.
/// </summary>
/// <param name="RanAt">When the test started.</param>
/// <param name="Grade">How much lag the busy line added.</param>
/// <param name="Verdict">What it found, in plain words.</param>
public sealed record BufferbloatResult(DateTimeOffset RanAt, BufferbloatGrade Grade, string Verdict)
{
    /// <summary>The ISP's first router, whose ping shows the line's queue. Null when it couldn't be found.</summary>
    public string? Isp { get; init; }

    /// <summary>The ISP's median ping during the quiet part.</summary>
    public double? IdleMs { get; init; }

    /// <summary>
    /// The ISP's ping during the busy minute, as its 90th percentile: the speed test's busiest stretch counts even when
    /// it filled only part of the minute.
    /// </summary>
    public double? BusyMs { get; init; }

    /// <summary>Busy minus idle: the lag a busy line adds.</summary>
    public double? IncreaseMs { get; init; }

    /// <summary>The router's median ping during the quiet part.</summary>
    public double? RouterIdleMs { get; init; }

    /// <summary>The router's 90th-percentile ping during the busy minute.</summary>
    public double? RouterBusyMs { get; init; }

    /// <summary>
    /// Smart Queue Management on the router, explained, once the increase is past "fine". Never set by the app. Null
    /// otherwise.
    /// </summary>
    public string? SmartQueue { get; init; }
}

/// <summary>
/// The two connection tests the user starts on PC checks. Both find the ISP's first router with a traceroute toward a
/// public address whose echoes run out of hops at the ISP, then ping the router and the ISP once a second. Only ICMP
/// echoes are sent, through the pinger: the app never makes load of its own, so the bufferbloat test asks the user to
/// run a free web speed test during its busy minute.
/// </summary>
internal sealed class ConnectionTests(NetworkAdapters network, TimeProvider clock, ILogger log)
{
    /// <summary>Check my connection pings for this long.</summary>
    public const int CheckSeconds = 10;

    /// <summary>The bufferbloat test's quiet part, before the user starts the speed test.</summary>
    public const int IdleSeconds = 10;

    /// <summary>
    /// The bufferbloat test's busy minute, while the user runs the speed test: long enough for a web speed test's
    /// download and upload, short enough that a repair or driver install waiting in the long-job lane doesn't wait long.
    /// </summary>
    public const int BusySeconds = 60;

    /// <summary>Under this much extra ping, bufferbloat is under control (bufferbloat.net: "about 15–25 ms").</summary>
    public const double FineUnderMs = 25;

    /// <summary>Over this much extra ping is bufferbloat (bufferbloat.net: "above about 50 ms").</summary>
    public const double BloatOverMs = 50;

    /// <summary>
    /// The public address the traceroute aims at. Its echoes are limited in hops and stop at the ISP's first router,
    /// so none is meant to reach it.
    /// </summary>
    private static readonly IPAddress Toward = IPAddress.Parse("8.8.8.8");

    /// <summary>Windows' own hops for an echo.</summary>
    private const int Ttl = 128;

    /// <summary>The ISP's first router is within this many hops, double NAT included.</summary>
    private const int MaxHops = 6;

    /// <summary>The traceroute stops after this many hops in a row with no answer.</summary>
    private const int SilentHops = 3;

    private bool _pingFailed;

    public async Task<ConnectionTestResult> CheckAsync(IProgress<TestProgress>? progress, CancellationToken cancellation)
    {
        var ranAt = clock.GetUtcNow();
        if (network.Interfaces.DefaultGateway() is not { } gateway)
            return new(ranAt, new PingTarget(null, null), new PingTarget(null, null), ConnectionProblem.CantTell,
                "This PC isn't connected to a router, so there was nothing to test.");
        var router = PingSeries.Plain(gateway);
        progress?.Report(new(TestIds.Connection, "Finding your ISP's first router", CheckSeconds, 0));
        var isp = await FindIspAsync(router, cancellation);
        var pinged = await PingAsync(TestIds.Connection, isp is null ? [router] : [router, isp],
            [new Phase(CheckSeconds, "Pinging your router and your ISP")], progress, cancellation);
        var routerView = pinged[0][0].View();
        var ispView = isp is null ? new PingTarget(null, null) : pinged[0][1].View();
        var problem = routerView.Numbers is null || (ispView.Numbers is null && !PingSeries.Spikes(routerView.Numbers))
            ? ConnectionProblem.CantTell
            : PingSeries.Spikes(routerView.Numbers) ? ConnectionProblem.Home
            : PingSeries.Spikes(ispView.Numbers) ? ConnectionProblem.BusyLine
            : ConnectionProblem.None;
        return new(ranAt, routerView, ispView, problem, Diagnosis(problem, routerView, isp));
    }

    private static string Diagnosis(ConnectionProblem problem, PingTarget router, IPAddress? isp) => problem switch
    {
        ConnectionProblem.None => "Steady to your router and past it to your ISP: your home network and your line are fine.",
        ConnectionProblem.Home => "The spikes start at your router, so the problem is at home: Wi-Fi, a cable or the router. A cable instead of Wi-Fi helps most.",
        ConnectionProblem.BusyLine => "Your router is steady but the line past it spikes, so the line is busy: something on your network may be " +
                                      "downloading or uploading. The bufferbloat test shows how much lag a busy line adds.",
        _ when router.Numbers is null => "Your router doesn't answer ping, so the test can't tell where a problem is.",
        _ when isp is null => "Your router is steady. Your ISP's first router couldn't be found, so the line past your router can't be tested from here.",
        _ => "Your router is steady. Your ISP's first router doesn't answer ping, so the line past your router can't be tested from here.",
    };

    public async Task<BufferbloatResult> BufferbloatAsync(IProgress<TestProgress>? progress, CancellationToken cancellation)
    {
        var ranAt = clock.GetUtcNow();
        if (network.Interfaces.DefaultGateway() is not { } gateway)
            return new(ranAt, BufferbloatGrade.CantTell, "This PC isn't connected to a router, so there was nothing to test.");
        var router = PingSeries.Plain(gateway);
        progress?.Report(new(TestIds.Bufferbloat, "Finding your ISP's first router", IdleSeconds, 0));
        if (await FindIspAsync(router, cancellation) is not { } isp)
            return new(ranAt, BufferbloatGrade.CantTell,
                "Your ISP's first router couldn't be found, so the test can't see your line. It stopped there, before the speed test.");

        var pinged = await PingAsync(TestIds.Bufferbloat, [router, isp],
            [
                new Phase(IdleSeconds, "Measuring your line while it's quiet. Don't start the speed test yet."),
                new Phase(BusySeconds, "Run a speed test now", UserActs: true),
            ],
            progress, cancellation,
            // Stops early when the ISP doesn't answer ping, rather than asking for a speed test it can't measure.
            stopWhen: series => series[0][1].Silent);
        var (idleIsp, busyIsp) = (pinged[0][1].Answered(), pinged[1][1].Answered());
        if (idleIsp.Length == 0 || busyIsp.Length == 0)
            return new(ranAt, BufferbloatGrade.CantTell,
                "Your ISP's first router doesn't answer ping, so the test can't see your line.") { Isp = isp.ToString() };

        var idle = Statistics.MedianOfSorted(idleIsp);
        var busy = Statistics.PercentileOfSorted(busyIsp, 0.9);
        var increase = Math.Max(0, busy - idle);
        var grade = increase < FineUnderMs ? BufferbloatGrade.Fine : increase <= BloatOverMs ? BufferbloatGrade.Some : BufferbloatGrade.Bufferbloat;
        var (idleRouter, busyRouter) = (pinged[0][0].Answered(), pinged[1][0].Answered());
        double? routerIdle = idleRouter.Length > 0 ? Statistics.MedianOfSorted(idleRouter) : null;
        double? routerBusy = busyRouter.Length > 0 ? Statistics.PercentileOfSorted(busyRouter, 0.9) : null;
        var routerRose = routerBusy - routerIdle >= FineUnderMs;
        log.LogInformation("Bufferbloat test: idle {Idle} ms, busy {Busy} ms, {Grade}", idle, busy, grade);
        return new(ranAt, grade, Verdict(grade, increase, routerRose))
        {
            Isp = isp.ToString(),
            IdleMs = idle,
            BusyMs = busy,
            IncreaseMs = increase,
            RouterIdleMs = routerIdle,
            RouterBusyMs = routerBusy,
            SmartQueue = grade is BufferbloatGrade.Some or BufferbloatGrade.Bufferbloat ? SmartQueueAdvice : null,
        };
    }

    private const string SmartQueueAdvice =
        "The fix is on your router, not on this PC: Smart Queue Management (SQM) with cake or fq_codel keeps a busy line's " +
        "queue short, so game packets don't wait behind a download or upload. OpenWrt, Asuswrt-Merlin (with CakeQOS-Merlin), " +
        "pfSense and OPNsense have it. Measure your line's download and upload speeds, then set SQM's limits to about those " +
        "speeds. The app only explains this: it never changes your router.";

    private static string Verdict(BufferbloatGrade grade, double increase, bool routerRose)
    {
        var rose = $"Your ping rose {Ms(increase)} ms while the speed test ran.";
        var words = grade switch
        {
            BufferbloatGrade.Fine => $"{rose} Under about {Ms(FineUnderMs)} ms is fine by bufferbloat.net's measure, so a busy line hardly " +
                                     "adds lag. If the speed test didn't run inside the minute, run this test again.",
            BufferbloatGrade.Some => $"{rose} Between about {Ms(FineUnderMs)} and {Ms(BloatOverMs)} ms is some bufferbloat by " +
                                     "bufferbloat.net's measure: a download or upload at home adds noticeable lag to games.",
            _ => $"{rose} Over about {Ms(BloatOverMs)} ms is bufferbloat by bufferbloat.net's measure: whenever something at home " +
                 "downloads or uploads, games lag.",
        };
        return routerRose ? $"{words} Your router's own ping rose too, so Wi-Fi or the router itself adds some of it." : words;
    }

    private static string Ms(double ms) => Math.Round(ms).ToString("0", CultureInfo.InvariantCulture);

    /// <summary>
    /// A traceroute toward <see cref="Toward"/> that stops at the first router past the home network: the ISP's first.
    /// Null when none answers within a few hops.
    /// </summary>
    private async Task<IPAddress?> FindIspAsync(IPAddress router, CancellationToken cancellation)
    {
        var silent = 0;
        for (var ttl = 1; ttl <= MaxHops && silent < SilentHops; ttl++)
        {
            var answer = await PingOnceAsync(Toward, ttl, cancellation);
            if (answer.Outcome == PingOutcome.Reply)
                break;
            if (answer is { Outcome: PingOutcome.TtlExpired, From: { } from })
            {
                var hop = PingSeries.Plain(from);
                if (PingSeries.IsIspHop(hop, router))
                    return hop;
                silent = 0;
            }
            else
                silent++;
        }
        log.LogInformation("No router past the home network answered on the way to {Toward}", Toward);
        return null;
    }

    /// <summary>A part of a test: how long it pings, what it says meanwhile, and whether the user acts in it.</summary>
    private sealed record Phase(int Seconds, string Step, bool UserActs = false);

    /// <summary>
    /// Pings each target once a second through each phase in turn, on one timer from the PC's clock, reporting progress
    /// each second. Returns each phase's probes of each target, in the order given. A target that doesn't answer ping
    /// is left alone, and the run ends early once <paramref name="stopWhen"/> says so.
    /// </summary>
    private async Task<PingSeries[][]> PingAsync(
        string testId, IReadOnlyList<IPAddress> targets, IReadOnlyList<Phase> phases, IProgress<TestProgress>? progress,
        CancellationToken cancellation, Func<PingSeries[][], bool>? stopWhen = null)
    {
        var series = phases.Select(_ => targets.Select(target => new PingSeries(target)).ToArray()).ToArray();
        var total = phases.Sum(phase => phase.Seconds);
        var gate = new Lock();
        var probes = new List<Task>();
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var tick = 0;

        void Tick()
        {
            lock (gate)
            {
                if (done.Task.IsCompleted)
                    return;
                if (tick == total || stopWhen?.Invoke(series) == true)
                {
                    done.TrySetResult();
                    return;
                }
                var (phase, start) = (0, 0);
                while (tick >= start + phases[phase].Seconds)
                    start += phases[phase++].Seconds;
                foreach (var target in series[phase].Where(target => !target.Silent))
                    probes.Add(ProbeAsync(target, gate, cancellation));
                progress?.Report(new(testId, phases[phase].Step, start + phases[phase].Seconds - tick, (double)tick / total)
                {
                    UserActs = phases[phase].UserActs,
                });
                tick++;
            }
        }

        using var stop = cancellation.Register(() => done.TrySetCanceled(cancellation));
        Tick();
        await using (clock.CreateTimer(_ => Tick(), null, ConnectionWatch.ProbeEvery, ConnectionWatch.ProbeEvery))
            await done.Task;
        Task[] sent;
        lock (gate)
            sent = [.. probes];
        await Task.WhenAll(sent);
        return series;
    }

    private async Task ProbeAsync(PingSeries target, Lock gate, CancellationToken cancellation)
    {
        var answer = await PingOnceAsync(target.Address, Ttl, cancellation);
        lock (gate)
            target.Add(answer.Outcome == PingOutcome.Reply ? answer.RoundTripMs : null);
    }

    /// <summary>One echo; one that fails outright (no network) counts as unanswered.</summary>
    private async Task<PingAnswer> PingOnceAsync(IPAddress target, int ttl, CancellationToken cancellation)
    {
        try
        {
            return await network.Pinger.PingAsync(target, ttl, ConnectionWatch.ProbeTimeout, cancellation);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            if (!_pingFailed)
                log.LogWarning(ex, "A ping to {Target} failed", target);
            _pingFailed = true;
            return PingAnswer.None;
        }
    }
}
