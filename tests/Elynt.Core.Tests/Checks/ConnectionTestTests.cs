using Elynt.Core.Checks;
using Elynt.Core.Connection;
using Elynt.Core.Journal;
using Elynt.Core.Tests.Connection;
using Elynt.Core.Tweaks;
using Microsoft.Extensions.Time.Testing;

namespace Elynt.Core.Tests.Checks;

/// <summary>
/// The connection tests the user starts on PC checks, through the Engine's long-job commands over a scripted pinger and
/// the fake clock: Check my connection's 10 seconds of pings and its diagnosis, and the bufferbloat test's idle and busy
/// pings judged by bufferbloat.net's thresholds. The pinger is the only thing that sends, and it never sends load.
/// </summary>
public sealed class ConnectionTestTests
{
    private const string Router = "192.168.1.1";
    private const string Isp = "198.51.100.1";

    /// <summary>The public address the ISP is found toward: its hop-limited echoes run out at the ISP and never reach it.</summary>
    private const string Internet = "8.8.8.8";

    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 9, 19, 0, 0, TimeSpan.Zero));
    private readonly FakePinger _pinger = new FakePinger().Route(Internet, Router, Isp, "198.51.100.9").Answers(Router, 1).Answers(Isp, 9);
    private readonly FakeNetworkInterfaces _interfaces = new(Router);
    // The PC's test results, shared by every account's Engine as the service shares its file.
    private readonly InMemoryTestResultStore _results = new();

    private Engine NewEngine(string user = "S-1-5-21-test") => new(
        Catalogue.Default,
        new SystemAdapters(new FakeRegistry(), new FakeSystemInfo())
        {
            Network = new NetworkAdapters(new FakeNetworkEvents(), _pinger, _interfaces),
        },
        new ChangeJournal(new InMemoryJournalStore()),
        user,
        clock: _clock,
        testResults: _results);

    /// <summary>Starts Check my connection and lets its 10 seconds pass.</summary>
    private async Task<ConnectionTestResult> CheckMyConnectionAsync(CancellationToken cancellation, Engine? engine = null, List<TestProgress>? progress = null)
    {
        var running = (engine ?? NewEngine()).RunConnectionTestAsync(Collect(progress), cancellation);
        _clock.Advance(TimeSpan.FromSeconds(10));
        return await running.WaitAsync(cancellation);
    }

    private int EchoesTo(string address) => _pinger.Probes.Count(p => p.Target.ToString() == address && p.Ttl >= 64);

    private static Collector? Collect(List<TestProgress>? into) => into is null ? null : new Collector(into);

    // ---- Check my connection ----

    [Fact(Timeout = 10_000)]
    public async Task Check_my_connection_pings_the_router_and_the_ISP_once_a_second_for_10_seconds_and_nothing_else()
    {
        var result = await CheckMyConnectionAsync(TestContext.Current.CancellationToken);

        Assert.Equal((Router, 1.0, 0.0, 10), (result.Router.Address, result.Router.Numbers!.MedianMs, result.Router.Numbers.LossPercent, result.Router.Numbers.Probes));
        Assert.Equal((Isp, 9.0, 0.0, 10), (result.Isp.Address, result.Isp.Numbers!.MedianMs, result.Isp.Numbers.LossPercent, result.Isp.Numbers.Probes));
        Assert.Equal((10, 10), (EchoesTo(Router), EchoesTo(Isp)));
        // Toward the internet only echoes with too few hops to get past the ISP: the first to the router, the second to the ISP.
        Assert.Equal([1, 2], _pinger.Probes.Where(p => p.Target.ToString() == Internet).Select(p => p.Ttl));
        Assert.Equal([Internet, Router, Isp], _pinger.Targets());
        Assert.Equal(ConnectionProblem.None, result.Problem);
        Assert.Equal("Steady to your router and past it to your ISP: your home network and your line are fine.", result.Diagnosis);
    }

    [Fact(Timeout = 10_000)]
    public async Task Spikes_at_the_router_are_at_home()
    {
        _pinger.Answers(Router, 1, 1, 1, 1, 24);

        var result = await CheckMyConnectionAsync(TestContext.Current.CancellationToken);

        Assert.Equal(ConnectionProblem.Home, result.Problem);
        Assert.Equal(23, result.Router.Numbers!.JitterMs);
        Assert.Equal(
            "The spikes start at your router, so the problem is at home: Wi-Fi, a cable or the router. A cable instead of Wi-Fi helps most.",
            result.Diagnosis);
    }

    [Fact(Timeout = 10_000)]
    public async Task Spikes_at_the_ISP_with_a_steady_router_are_a_busy_line()
    {
        _pinger.Answers(Isp, 9, 9, 9, 31, 9);

        var result = await CheckMyConnectionAsync(TestContext.Current.CancellationToken);

        Assert.Equal(ConnectionProblem.BusyLine, result.Problem);
        Assert.StartsWith("Your router is steady but the line past it spikes, so the line is busy", result.Diagnosis);
    }

    [Fact(Timeout = 10_000)]
    public async Task Lost_pings_at_the_router_are_at_home_too()
    {
        _pinger.Answers(Router, 1, 1, 1, 1, null);

        var result = await CheckMyConnectionAsync(TestContext.Current.CancellationToken);

        Assert.Equal((ConnectionProblem.Home, 20.0), (result.Problem, result.Router.Numbers!.LossPercent));
    }

    [Fact(Timeout = 10_000)]
    public async Task An_ISP_whose_routers_never_answer_a_traceroute_leaves_the_line_untested_after_three_silent_hops()
    {
        var pinger = new FakePinger().Route(Internet, Router, null, null, null, null, null).Answers(Router, 1);
        var engine = new Engine(Catalogue.Default,
            new SystemAdapters(new FakeRegistry(), new FakeSystemInfo()) { Network = new NetworkAdapters(new FakeNetworkEvents(), pinger, _interfaces) },
            new ChangeJournal(new InMemoryJournalStore()), "S-1-5-21-test", clock: _clock);

        var result = await CheckMyConnectionAsync(TestContext.Current.CancellationToken, engine);

        Assert.Equal([1, 2, 3, 4], pinger.Probes.Where(p => p.Target.ToString() == Internet).Select(p => p.Ttl));
        Assert.Equal([Internet, Router], pinger.Targets());
        Assert.Equal((ConnectionProblem.CantTell, 1.0), (result.Problem, result.Router.Numbers!.MedianMs));
        Assert.Equal(new PingTarget(null, null), result.Isp);
        Assert.Equal(
            "Your router is steady. Your ISP's first router couldn't be found, so the line past your router can't be tested from here.",
            result.Diagnosis);
    }

    [Fact(Timeout = 10_000)]
    public async Task An_ISP_router_that_doesnt_answer_echoes_is_left_alone_after_five()
    {
        _pinger.Answers(Isp, [null]);

        var result = await CheckMyConnectionAsync(TestContext.Current.CancellationToken);

        Assert.Equal(5, EchoesTo(Isp));
        Assert.True(result.Isp.Silent);
        Assert.Equal(ConnectionProblem.CantTell, result.Problem);
        Assert.Equal(
            "Your router is steady. Your ISP's first router doesn't answer ping, so the line past your router can't be tested from here.",
            result.Diagnosis);
    }

    [Fact(Timeout = 10_000)]
    public async Task With_no_router_nothing_is_sent()
    {
        _interfaces.Gateway = null;

        var result = await CheckMyConnectionAsync(TestContext.Current.CancellationToken);

        Assert.Empty(_pinger.Probes);
        Assert.Equal((ConnectionProblem.CantTell, "This PC isn't connected to a router, so there was nothing to test."), (result.Problem, result.Diagnosis));
    }

    [Fact(Timeout = 10_000)]
    public async Task Check_my_connection_counts_down_its_10_seconds_as_it_goes()
    {
        var progress = new List<TestProgress>();

        await CheckMyConnectionAsync(TestContext.Current.CancellationToken, progress: progress);

        Assert.All(progress, p => Assert.Equal((TestIds.Connection, false), (p.TestId, p.UserActs)));
        Assert.Equal("Finding your ISP's first router", progress[0].Step);
        Assert.Equal([10, 9, 8, 7, 6, 5, 4, 3, 2, 1], progress.Skip(1).Select(p => p.SecondsLeft));
        Assert.All(progress.Skip(1), p => Assert.Equal("Pinging your router and your ISP", p.Step));
        Assert.Equal(0.9, progress[^1].Fraction, 3);
    }

    [Fact(Timeout = 10_000)]
    public async Task Each_test_is_not_run_until_its_result_is_kept_for_every_account_on_the_PC()
    {
        Assert.Equal(TestResults.None, NewEngine().ListChecks(new FakeDisplays().Readings()).Tests);

        var result = await CheckMyConnectionAsync(TestContext.Current.CancellationToken);

        var tests = NewEngine("S-1-5-21-another").ListChecks(new FakeDisplays().Readings()).Tests;
        Assert.Equal(result.Diagnosis, tests.Connection?.Diagnosis);
        Assert.Equal(_clock.GetUtcNow() - TimeSpan.FromSeconds(10), tests.Connection?.RanAt);
        Assert.Null(tests.Bufferbloat);
    }

    // ---- The bufferbloat test ----

    /// <summary>Starts the bufferbloat test and lets its quiet 10 seconds and busy minute pass.</summary>
    private async Task<BufferbloatResult> BufferbloatAsync(CancellationToken cancellation, List<TestProgress>? progress = null)
    {
        var running = NewEngine().RunBufferbloatTestAsync(Collect(progress), cancellation);
        _clock.Advance(TimeSpan.FromSeconds(70));
        return await running.WaitAsync(cancellation);
    }

    /// <summary>
    /// An address's pings: <paramref name="idleMs"/> through the quiet 10 seconds, then through the busy minute 30 more
    /// at <paramref name="idleMs"/> and 30 at <paramref name="idleMs"/> plus <paramref name="extraMs"/>, as when the speed
    /// test loads the line for half of it.
    /// </summary>
    private void SpeedTestAdds(string address, double idleMs, double extraMs) => _pinger.Answers(address,
        [.. Enumerable.Repeat<double?>(idleMs, 40), .. Enumerable.Repeat<double?>(idleMs + extraMs, 30)]);

    [Fact(Timeout = 10_000)]
    public async Task The_bufferbloat_test_pings_for_10_quiet_seconds_then_counts_down_a_minute_for_a_speed_test_the_user_runs()
    {
        SpeedTestAdds(Isp, 9, 61);
        var progress = new List<TestProgress>();

        var result = await BufferbloatAsync(TestContext.Current.CancellationToken, progress);

        Assert.Equal((9.0, 70.0, 61.0), (result.IdleMs, result.BusyMs, result.IncreaseMs));
        Assert.Equal((1.0, 1.0, Isp), (result.RouterIdleMs, result.RouterBusyMs, result.Isp));
        // Only echoes, and only to the router and the ISP, once a second: nothing that loads the line.
        Assert.Equal((70, 70), (EchoesTo(Router), EchoesTo(Isp)));
        Assert.Equal([1, 2], _pinger.Probes.Where(p => p.Target.ToString() == Internet).Select(p => p.Ttl));
        Assert.Equal(2 + 70 + 70, _pinger.Probes.Count);
        var quiet = progress.Skip(1).Take(10).ToList();
        Assert.All(quiet, p => Assert.Equal(("Measuring your line while it's quiet. Don't start the speed test yet.", false), (p.Step, p.UserActs)));
        Assert.Equal([10, 9, 8, 7, 6, 5, 4, 3, 2, 1], quiet.Select(p => p.SecondsLeft));
        var busy = progress.Skip(11).ToList();
        Assert.All(busy, p => Assert.Equal(("Run a speed test now", true), (p.Step, p.UserActs)));
        Assert.Equal(Enumerable.Range(1, 60).Reverse(), busy.Select(p => p.SecondsLeft));
        Assert.All(progress, p => Assert.Equal(TestIds.Bufferbloat, p.TestId));
    }

    [Theory(Timeout = 10_000)]
    [InlineData(0, BufferbloatGrade.Fine)]
    [InlineData(24, BufferbloatGrade.Fine)]
    [InlineData(25, BufferbloatGrade.Some)]
    [InlineData(50, BufferbloatGrade.Some)]
    [InlineData(51, BufferbloatGrade.Bufferbloat)]
    public async Task The_increase_is_graded_by_bufferbloat_net_s_thresholds_and_Smart_Queue_Management_is_explained_only_above_them(
        double extraMs, BufferbloatGrade grade)
    {
        SpeedTestAdds(Isp, 9, extraMs);

        var result = await BufferbloatAsync(TestContext.Current.CancellationToken);

        Assert.Equal((grade, extraMs), (result.Grade, result.IncreaseMs));
        if (grade == BufferbloatGrade.Fine)
            Assert.Null(result.SmartQueue);
        else
        {
            Assert.Contains("Smart Queue Management (SQM) with cake or fq_codel", result.SmartQueue);
            Assert.Contains("it never changes your router", result.SmartQueue);
        }
    }

    [Theory(Timeout = 10_000)]
    [InlineData(12, "Your ping rose 12 ms while the speed test ran. Under about 25 ms is fine by bufferbloat.net's measure, so a busy line hardly adds lag. If the speed test didn't run inside the minute, run this test again.")]
    [InlineData(38, "Your ping rose 38 ms while the speed test ran. Between about 25 and 50 ms is some bufferbloat by bufferbloat.net's measure: a download or upload at home adds noticeable lag to games.")]
    [InlineData(140, "Your ping rose 140 ms while the speed test ran. Over about 50 ms is bufferbloat by bufferbloat.net's measure: whenever something at home downloads or uploads, games lag.")]
    public async Task The_verdict_says_how_much_ping_rose_and_what_that_means(double extraMs, string verdict)
    {
        SpeedTestAdds(Isp, 9, extraMs);

        Assert.Equal(verdict, (await BufferbloatAsync(TestContext.Current.CancellationToken)).Verdict);
    }

    [Fact(Timeout = 10_000)]
    public async Task A_router_whose_own_ping_rises_too_is_named_as_part_of_the_lag()
    {
        SpeedTestAdds(Isp, 9, 80);
        SpeedTestAdds(Router, 1, 30);

        var result = await BufferbloatAsync(TestContext.Current.CancellationToken);

        Assert.Equal((1.0, 31.0), (result.RouterIdleMs, result.RouterBusyMs));
        Assert.EndsWith("Your router's own ping rose too, so Wi-Fi or the router itself adds some of it.", result.Verdict);
    }

    [Fact(Timeout = 10_000)]
    public async Task With_no_ISP_router_found_the_test_stops_before_asking_for_a_speed_test()
    {
        _pinger.Route(Internet, Router, null, null, null);
        var progress = new List<TestProgress>();

        var result = await BufferbloatAsync(TestContext.Current.CancellationToken, progress);

        Assert.Equal(BufferbloatGrade.CantTell, result.Grade);
        Assert.Equal("Your ISP's first router couldn't be found, so the test can't see your line. It stopped there, before the speed test.", result.Verdict);
        Assert.Equal((0, 0), (EchoesTo(Router), EchoesTo(Isp)));
        Assert.DoesNotContain(progress, p => p.UserActs);
        Assert.Null(result.SmartQueue);
    }

    [Fact(Timeout = 10_000)]
    public async Task An_ISP_router_that_doesnt_answer_echoes_stops_the_test_in_its_quiet_part()
    {
        _pinger.Answers(Isp, [null]);
        var progress = new List<TestProgress>();

        var result = await BufferbloatAsync(TestContext.Current.CancellationToken, progress);

        Assert.Equal((BufferbloatGrade.CantTell, 5), (result.Grade, EchoesTo(Isp)));
        Assert.Equal("Your ISP's first router doesn't answer ping, so the test can't see your line.", result.Verdict);
        Assert.DoesNotContain(progress, p => p.UserActs);
    }

    [Fact(Timeout = 10_000)]
    public async Task The_bufferbloat_result_is_kept_for_the_whole_PC_beside_Check_my_connection()
    {
        SpeedTestAdds(Isp, 9, 61);

        var result = await BufferbloatAsync(TestContext.Current.CancellationToken);

        var tests = NewEngine("S-1-5-21-another").ListChecks(new FakeDisplays().Readings()).Tests;
        Assert.Equal(result, tests.Bufferbloat);
        Assert.Null(tests.Connection);
    }

    private sealed class Collector(List<TestProgress> into) : IProgress<TestProgress>
    {
        public void Report(TestProgress value) => into.Add(value);
    }
}
