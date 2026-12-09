using Elynt.Core.Checks;
using Elynt.Core.Journal;
using Elynt.Core.Measuring;
using Elynt.Core.Tweaks;
using Microsoft.Extensions.Time.Testing;
using static Elynt.Core.Tests.Checks.FakeKernelLatencyEvents;

namespace Elynt.Core.Tests.Checks;

/// <summary>
/// The driver latency test the user starts on PC checks, through the Engine's long-job command over scripted kernel
/// events and the fake clock: a minute of each driver's DPC and interrupt times plus hard page faults, the worst driver
/// named with its longest times and how many went over 0.5 ms and 1 ms, and never while a game is measured.
/// </summary>
public sealed class DriverLatencyTests
{
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 9, 19, 0, 0, TimeSpan.Zero));
    private readonly FakeKernelLatencyEvents _kernel = new();
    // The game measured now, PC-wide, as the service shares it between the session recorder and every account's Engine.
    private readonly LiveFeed _live = new();
    // The PC's test results, shared by every account's Engine as the service shares its file.
    private readonly InMemoryTestResultStore _results = new();

    private Engine NewEngine(string user = "S-1-5-21-test") => new(
        Catalogue.Default,
        new SystemAdapters(new FakeRegistry(), new FakeSystemInfo()) { KernelLatency = _kernel },
        new ChangeJournal(new InMemoryJournalStore()),
        user,
        clock: _clock,
        live: _live,
        testResults: _results);

    /// <summary>Starts the test, plays <paramref name="events"/> into its trace, and lets its minute pass.</summary>
    private async Task<DriverLatencyResult> RunAsync(CancellationToken cancellation, params KernelLatencyEvent[] events)
    {
        var running = NewEngine().RunDriverLatencyTestAsync(null, cancellation);
        _kernel.Play(events);
        _clock.Advance(TimeSpan.FromSeconds(60));
        return await running.WaitAsync(cancellation);
    }

    [Fact(Timeout = 10_000)]
    public async Task The_worst_driver_is_the_one_that_held_up_the_processor_longest_with_its_longest_DPC_and_interrupt()
    {
        var result = await RunAsync(TestContext.Current.CancellationToken,
            Dpc("ndis.sys", 120), Dpc("ndis.sys", 310), Dpc("ndis.sys", 80),
            Dpc("nvlddmkm.sys", 400, "NVIDIA Windows Kernel Mode Driver"), Isr("nvlddmkm.sys", 90, "NVIDIA Windows Kernel Mode Driver"),
            Dpc("nvlddmkm.sys", 1_250, "NVIDIA Windows Kernel Mode Driver"), Dpc("nvlddmkm.sys", 620, "NVIDIA Windows Kernel Mode Driver"),
            Isr("storport.sys", 700));

        Assert.True(result.Finished);
        Assert.Equal(["nvlddmkm.sys", "storport.sys", "ndis.sys"], result.Drivers.Select(d => d.Driver));
        var worst = result.Drivers[0];
        Assert.Equal(("NVIDIA Windows Kernel Mode Driver", 1.25, 0.09, 3, 1), (worst.Description, worst.LongestDpcMs, worst.LongestIsrMs, worst.Dpcs, worst.Interrupts));
        Assert.Equal(DriverLatencyGrade.High, result.Grade);
    }

    [Fact(Timeout = 10_000)]
    public async Task Each_driver_counts_its_DPCs_and_interrupts_that_went_over_half_a_millisecond_and_over_one()
    {
        var result = await RunAsync(TestContext.Current.CancellationToken,
            Dpc("ndis.sys", 500), Dpc("ndis.sys", 501), Isr("ndis.sys", 999), Dpc("ndis.sys", 1_000), Isr("ndis.sys", 1_001), Dpc("ndis.sys", 2_400),
            Dpc("ndis.sys", 40));

        var ndis = Assert.Single(result.Drivers);
        Assert.Equal((5, 2, 5, 2), (ndis.Dpcs, ndis.Interrupts, ndis.OverHalfMs, ndis.OverOneMs));
        Assert.Equal((2.4, 1.001), (ndis.LongestDpcMs, ndis.LongestIsrMs));
    }

    [Theory(Timeout = 10_000)]
    [InlineData(480, DriverLatencyGrade.Fine,
        "No driver held up the processor for long: the longest was 0.48 ms, by Realtek Audio Driver (RTKVHD64.sys). Drivers are " +
        "unlikely to make sound crackle or games stutter on this PC.")]
    [InlineData(800, DriverLatencyGrade.Some,
        "Realtek Audio Driver (RTKVHD64.sys) held up the processor for up to 0.80 ms, and went over half a millisecond 2 times " +
        "in the minute. That is usually harmless, though sound set to a very small buffer can crackle.")]
    [InlineData(1_800, DriverLatencyGrade.High,
        "Realtek Audio Driver (RTKVHD64.sys) held up the processor for up to 1.80 ms, and went over 1 ms 2 times in the " +
        "minute. That is long enough to make sound crackle and games stutter.")]
    public async Task The_verdict_names_the_worst_driver_and_says_what_its_longest_time_means(double microseconds, DriverLatencyGrade grade, string verdict)
    {
        var result = await RunAsync(TestContext.Current.CancellationToken,
            Dpc("RTKVHD64.sys", microseconds, "Realtek Audio Driver"), Isr("RTKVHD64.sys", microseconds - 10, "Realtek Audio Driver"),
            Dpc("ndis.sys", 120));

        Assert.Equal((grade, verdict), (result.Grade, result.Verdict));
    }

    [Fact(Timeout = 10_000)]
    public async Task A_worst_driver_past_one_millisecond_gets_advice_to_update_or_switch_off_its_device()
    {
        var result = await RunAsync(TestContext.Current.CancellationToken, Dpc("Netwtw10.sys", 1_500, "Intel® Wireless WiFi Link Driver"));

        Assert.Equal(
            "Update that driver from the maker of its device, or from the PC's maker for a laptop. To be sure it is the cause, " +
            "switch the device off in Device Manager (or unplug it) and run the test again.",
            result.Advice);
    }

    [Fact(Timeout = 10_000)]
    public async Task Hard_page_faults_are_counted_beside_the_drivers()
    {
        var result = await RunAsync(TestContext.Current.CancellationToken, HardFault(), Dpc("ndis.sys", 120), HardFault(), HardFault(8_000));

        Assert.Equal(3, result.HardFaults);
        Assert.Equal(["ndis.sys"], result.Drivers.Select(d => d.Driver));
    }

    [Fact(Timeout = 10_000)]
    public async Task The_result_lists_the_five_worst_drivers()
    {
        var result = await RunAsync(TestContext.Current.CancellationToken,
            [.. Enumerable.Range(1, 7).Select(i => Dpc($"driver{i}.sys", 100 * i))]);

        Assert.Equal(["driver7.sys", "driver6.sys", "driver5.sys", "driver4.sys", "driver3.sys"], result.Drivers.Select(d => d.Driver));
    }

    [Fact(Timeout = 10_000)]
    public async Task The_test_counts_down_its_minute_as_it_goes()
    {
        var cancellation = TestContext.Current.CancellationToken;
        var progress = new List<TestProgress>();
        var running = NewEngine().RunDriverLatencyTestAsync(new Collector(progress), cancellation);

        for (var second = 0; second < 60; second++)
            _clock.Advance(TimeSpan.FromSeconds(1));
        await running.WaitAsync(cancellation);

        Assert.All(progress, p => Assert.Equal((TestIds.DriverLatency, false), (p.TestId, p.UserActs)));
        Assert.Equal(Enumerable.Range(1, 60).Reverse(), progress.Select(p => p.SecondsLeft));
        Assert.All(progress, p => Assert.Equal("Timing each driver. Use the PC as usual, but don't start a game", p.Step));
        Assert.Equal((0.0, 59 / 60.0), (progress[0].Fraction, progress[^1].Fraction));
        Assert.False(_kernel.Running);
    }

    [Fact(Timeout = 10_000)]
    public async Task A_finished_test_is_kept_for_every_account_on_the_PC()
    {
        Assert.Null(NewEngine().ListChecks(new FakeDisplays().Readings()).Tests.DriverLatency);

        var result = await RunAsync(TestContext.Current.CancellationToken, Dpc("ndis.sys", 120));

        var kept = NewEngine("S-1-5-21-another").ListChecks(new FakeDisplays().Readings()).Tests.DriverLatency;
        Assert.Equal(result.Verdict, kept?.Verdict);
        Assert.Equal(["ndis.sys"], kept?.Drivers.Select(d => d.Driver));
        Assert.Equal(_clock.GetUtcNow() - TimeSpan.FromSeconds(60), kept?.RanAt);
    }

    [Fact(Timeout = 10_000)]
    public async Task It_never_runs_while_any_account_plays_a_measured_game_and_keeps_the_last_result()
    {
        var earlier = await RunAsync(TestContext.Current.CancellationToken, Dpc("ndis.sys", 120));
        using var playing = _live.Begin("S-1-5-21-someone-else", new MeasuredGame(@"C:\Games\Valorant\VALORANT.exe", "VALORANT"));

        var result = await NewEngine().RunDriverLatencyTestAsync(null, TestContext.Current.CancellationToken);

        Assert.Equal(1, _kernel.Starts);
        Assert.False(result.Finished);
        Assert.Equal(
            "VALORANT is being measured now, and tracing every driver would cost it a little processor time. Run the test " +
            "once the game has closed. Nothing was traced or changed.",
            result.Verdict);
        Assert.Equal(earlier.Verdict, NewEngine().ListChecks(new FakeDisplays().Readings()).Tests.DriverLatency?.Verdict);
    }

    [Fact(Timeout = 10_000)]
    public async Task A_measured_game_starting_part_way_stops_the_trace_within_a_second_and_nothing_is_kept()
    {
        var cancellation = TestContext.Current.CancellationToken;
        var running = NewEngine().RunDriverLatencyTestAsync(null, cancellation);
        _kernel.Play(Dpc("ndis.sys", 120));
        _clock.Advance(TimeSpan.FromSeconds(20));

        using var playing = _live.Begin("S-1-5-21-test", new MeasuredGame(@"C:\Games\Fortnite\FortniteClient-Win64-Shipping.exe", "Fortnite"));
        _clock.Advance(TimeSpan.FromSeconds(1));
        var result = await running.WaitAsync(cancellation);

        Assert.False(_kernel.Running);
        Assert.False(result.Finished);
        Assert.Equal(
            "Fortnite started, so the test stopped part-way rather than slow the game. Run it again once the game has closed. " +
            "Nothing was changed.",
            result.Verdict);
        Assert.Null(NewEngine().ListChecks(new FakeDisplays().Readings()).Tests.DriverLatency);
    }

    [Fact(Timeout = 10_000)]
    public async Task A_trace_Windows_wont_start_says_why_and_nothing_is_kept()
    {
        _kernel.FailNext("Windows wouldn't start the kernel trace session ElyntLatency: Insufficient system resources exist to complete the requested service.");

        var result = await NewEngine().RunDriverLatencyTestAsync(null, TestContext.Current.CancellationToken);

        Assert.False(result.Finished);
        Assert.Equal(
            "The test couldn't start Windows' kernel trace: Windows wouldn't start the kernel trace session ElyntLatency: " +
            "Insufficient system resources exist to complete the requested service. Nothing was changed.",
            result.Verdict);
        Assert.Null(NewEngine().ListChecks(new FakeDisplays().Readings()).Tests.DriverLatency);
    }

    [Fact(Timeout = 10_000)]
    public async Task A_PC_whose_kernel_events_cant_be_read_from_here_says_so()
    {
        var engine = new Engine(Catalogue.Default, new SystemAdapters(new FakeRegistry(), new FakeSystemInfo()),
            new ChangeJournal(new InMemoryJournalStore()), "S-1-5-21-test", clock: _clock, testResults: _results);

        var result = await engine.RunDriverLatencyTestAsync(null, TestContext.Current.CancellationToken);

        Assert.Equal((false, "This PC's kernel events can't be read from here, so nothing was traced."), (result.Finished, result.Verdict));
    }

    [Fact(Timeout = 10_000)]
    public async Task A_test_cancelled_part_way_stops_its_trace()
    {
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var running = NewEngine().RunDriverLatencyTestAsync(null, cancel.Token);

        await cancel.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running);
        Assert.False(_kernel.Running);
    }

    [Fact(Timeout = 10_000)]
    public async Task A_trace_that_saw_no_driver_at_work_cant_tell()
    {
        var result = await RunAsync(TestContext.Current.CancellationToken);

        Assert.Equal((DriverLatencyGrade.CantTell, true), (result.Grade, result.Finished));
        Assert.Empty(result.Drivers);
        Assert.Equal("The trace saw no driver at work, so the test can't tell. Run it again.", result.Verdict);
    }

    private sealed class Collector(List<TestProgress> into) : IProgress<TestProgress>
    {
        public void Report(TestProgress value) => into.Add(value);
    }
}
