using System.IO.Pipes;
using Elynt.App.ViewModels;
using Elynt.Core;
using Elynt.Core.Checks;
using Elynt.Core.Connection;
using Elynt.Core.Ipc;
using Elynt.Core.Journal;
using Elynt.Core.Measuring;
using Elynt.Core.Tests;
using Elynt.Core.Tests.Checks;
using Elynt.Core.Tests.Connection;
using Elynt.Core.Tweaks;
using Microsoft.Extensions.Time.Testing;

namespace Elynt.App.Tests;

/// <summary>
/// The tests the user starts on PC checks, as cards, against a PC where none has run yet, served over a real pipe on a
/// fake clock: Home's "not run yet" items, a test run from its card with its steps and then its result, and the
/// card's words while it runs. The mouse polling test listens to scripted mice in the window; the driver latency test
/// traces scripted kernel events in the service.
/// </summary>
public sealed class TestCardTests : IAsyncLifetime
{
    private const string Router = "192.168.1.1";
    private const string Isp = "198.51.100.1";

    private readonly string _pipeName = $"elynt-test-{Guid.NewGuid():N}";
    private readonly CancellationTokenSource _stop = new();
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 9, 19, 0, 0, TimeSpan.Zero));
    private readonly FakeMouseInput _mice = new();
    private readonly FakeKernelLatencyEvents _kernel = new();
    // The game measured now, which the driver latency test never runs beside.
    private readonly LiveFeed _live = new();
    private Task _server = Task.CompletedTask;
    private EnginePipeClient _client = null!;

    public async ValueTask InitializeAsync()
    {
        var pinger = new FakePinger().Route("8.8.8.8", Router, Isp, "198.51.100.9").Answers(Router, 1).Answers(Isp, 9);
        var engine = new Engine(
            Catalogue.Default,
            new SystemAdapters(new FakeRegistry(), new FakeSystemInfo())
            {
                Network = new NetworkAdapters(new FakeNetworkEvents(), pinger, new FakeNetworkInterfaces(Router)),
                KernelLatency = _kernel,
            },
            new ChangeJournal(new InMemoryJournalStore()),
            SamplePc.User,
            clock: _clock,
            live: _live);
        var server = new EnginePipeServer(
            () => new NamedPipeServerStream(_pipeName, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte, PipeOptions.Asynchronous),
            _ => engine,
            new FakeAdministratorCheck());
        _server = server.RunAsync(_stop.Token);
        _client = await EnginePipeClient.ConnectAsync(_pipeName, cancellation: TestContext.Current.CancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        await _client.DisposeAsync();
        await _stop.CancelAsync();
        await _server;
    }

    private async Task<PcChecksPageViewModel> RunAsync(CancellationToken cancellation)
    {
        var page = new PcChecksPageViewModel(() => _client, SamplePc.Displays(), _ => Task.CompletedTask, _mice, _clock);
        await page.RunAsync().WaitAsync(cancellation);
        return page;
    }

    [Fact(Timeout = 10_000)]
    public async Task Home_lists_each_test_not_run_yet_with_a_button_that_opens_its_card()
    {
        var page = await RunAsync(TestContext.Current.CancellationToken);

        Assert.Equal(
            ["Mouse polling rate not run yet", "Driver latency test not run yet", "Check my connection not run yet", "Bufferbloat test not run yet"],
            page.TestsNotRun.Select(item => item.Title));
        Assert.All(page.TestsNotRun, item => Assert.Equal((WorthALookKind.NotRun, "Open in PC checks"), (item.Kind, item.Button)));
        Assert.All(page.Tests, test => Assert.Equal(("Not run yet", true), (test.Line, test.NotRun)));

        await page.SelectAsync(page.TestsNotRun[1].Opens.RowId!).WaitAsync(TestContext.Current.CancellationToken);

        Assert.Same(page.Tests[1], page.SelectedTest);
        Assert.Null(page.SelectedCheck);
    }

    [Fact(Timeout = 10_000)]
    public async Task Check_my_connection_runs_from_its_card_showing_its_steps_then_its_result_and_leaves_Homes_list()
    {
        var cancellation = TestContext.Current.CancellationToken;
        var page = await RunAsync(cancellation);
        var card = page.Tests.Single(test => test.Id == TestIds.Connection);
        var lines = new List<string>();
        card.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(CheckTestCard.Line))
                lock (lines)
                    lines.Add(card.Line);
        };

        var running = page.StartAsync(card);
        Assert.True(card.IsRunning && !card.CanStart && !card.NotRun);
        Assert.Same(card, page.SelectedTest);
        // The service's clock moves a second at a time until the test's ten seconds are up.
        while (!running.IsCompleted)
        {
            _clock.Advance(TimeSpan.FromSeconds(1));
            await Task.Delay(20, cancellation);
        }
        await running;

        lock (lines)
            Assert.Contains(lines, line => line.StartsWith("Pinging your router and your ISP · ", StringComparison.Ordinal) && line.EndsWith(" s left", StringComparison.Ordinal));
        Assert.False(card.IsRunning);
        Assert.Equal("Last: router 1 ms, ISP 9 ms", card.Line);
        var result = Assert.IsType<TestOutcome>(card.Result);
        Assert.Equal(("Steady", false), (result.Headline, result.IsConcern));
        Assert.Equal([("Your router", "1 ms, jitter under 1 ms, no loss"), ("Your ISP", "9 ms, jitter under 1 ms, no loss")],
            result.Readings.Select(r => (r.Label, r.Value)));
        Assert.Equal(["Mouse polling rate not run yet", "Driver latency test not run yet", "Bufferbloat test not run yet"],
            page.TestsNotRun.Select(item => item.Title));

        // Kept by the service: a fresh page shows it too.
        var again = await RunAsync(cancellation);
        Assert.Equal("Last: router 1 ms, ISP 9 ms", again.Tests.Single(test => test.Id == TestIds.Connection).Line);
    }

    /// <summary>Starts a test from its card and moves the clock a second at a time until it finishes.</summary>
    private async Task<List<string>> RunFromCardAsync(PcChecksPageViewModel page, CheckTestCard card, CancellationToken cancellation)
    {
        var lines = new List<string>();
        card.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(CheckTestCard.Line))
                lock (lines)
                    lines.Add(card.Line);
        };
        var running = page.StartAsync(card);
        while (!running.IsCompleted)
        {
            _clock.Advance(TimeSpan.FromSeconds(1));
            await Task.Delay(20, cancellation);
        }
        await running;
        lock (lines)
            return [.. lines];
    }

    [Fact(Timeout = 10_000)]
    public async Task The_mouse_polling_test_counts_down_two_seconds_of_circles_then_shows_each_mouse_and_the_service_keeps_it()
    {
        var cancellation = TestContext.Current.CancellationToken;
        _mice.Moves(0x1001, "Logitech G502 HERO Gaming Mouse", 1000, 2000);
        var page = await RunAsync(cancellation);
        var card = page.Tests.Single(test => test.Id == TestIds.MousePolling);

        var lines = await RunFromCardAsync(page, card, cancellation);

        Assert.Contains("Move your mouse in circles · 2 s left", lines);
        Assert.Contains("Move your mouse in circles · 1 s left", lines);
        Assert.False(_mice.Listening);
        Assert.Equal("Last: 1000 Hz", card.Line);
        var result = Assert.IsType<TestOutcome>(card.Result);
        Assert.Equal(("Fine", false, false), (result.Headline, result.IsConcern, result.HasAdvice));
        Assert.Equal([("Logitech G502 HERO Gaming Mouse", "1000 Hz, from 2000 reports")], result.Readings.Select(r => (r.Label, r.Value)));
        Assert.Equal("A game sees this mouse's movement within 1 ms of it happening, which is as quick as mice usually get.", result.Verdict);
        Assert.DoesNotContain(page.TestsNotRun, item => item.Title.StartsWith("Mouse polling rate", StringComparison.Ordinal));

        // Kept by the service: a fresh page shows it too.
        var again = await RunAsync(cancellation);
        Assert.Equal("Last: 1000 Hz", again.Tests.Single(test => test.Id == TestIds.MousePolling).Line);
    }

    [Fact(Timeout = 10_000)]
    public async Task A_mouse_test_with_no_mouse_moved_says_so_and_keeps_nothing()
    {
        var cancellation = TestContext.Current.CancellationToken;
        var page = await RunAsync(cancellation);
        var card = page.Tests.Single(test => test.Id == TestIds.MousePolling);

        await RunFromCardAsync(page, card, cancellation);

        Assert.Equal(
            "No mouse moved during the two seconds, so nothing was measured. Press Start, then move your mouse in circles " +
            "until the countdown ends.",
            card.Message);
        Assert.Equal((card.Message, true), (card.Line, card.NotRun));
        // Nothing was sent to the service: a fresh page has it not run yet.
        Assert.Equal("Not run yet", (await RunAsync(cancellation)).Tests.Single(test => test.Id == TestIds.MousePolling).Line);
    }

    [Fact(Timeout = 10_000)]
    public async Task A_window_that_cant_listen_to_the_mouse_says_why()
    {
        var cancellation = TestContext.Current.CancellationToken;
        _mice.Refuses = "Windows wouldn't register the window for mouse input.";
        var page = await RunAsync(cancellation);
        var card = page.Tests.Single(test => test.Id == TestIds.MousePolling);

        await RunFromCardAsync(page, card, cancellation);

        Assert.Equal(
            "The app couldn't listen to the mouse: Windows wouldn't register the window for mouse input. Nothing was changed.",
            card.Message);
    }

    [Fact]
    public void A_low_rate_gets_advice_to_set_it_in_the_mouses_own_app()
    {
        var words = CheckTestCards.Words(new MousePollingResult(_clock.GetUtcNow(),
            [new MouseRate("Logitech G502 HERO Gaming Mouse", 1000, 1990), new MouseRate("Microsoft Basic Optical Mouse", 125, 250), new MouseRate("Touchpad", null, 6)]));

        Assert.Equal(("Last: 1000 Hz, 125 Hz, can't tell", "Low rate", true), (words.Line, words.Headline, words.IsConcern));
        Assert.Equal(
            [
                ("Logitech G502 HERO Gaming Mouse", "1000 Hz, from 1990 reports"),
                ("Microsoft Basic Optical Mouse", "125 Hz, from 250 reports: low"),
                ("Touchpad", "Moved too little to tell (6 reports)"),
            ],
            words.Readings.Select(r => (r.Label, r.Value)));
        Assert.Equal(
            "Microsoft Basic Optical Mouse reports only 125 times a second, so a game can see its movement up to 8 ms late. " +
            "Gaming mice usually offer 1000 Hz.",
            words.Verdict);
        Assert.Equal(
            "Set a higher rate, such as 1000 Hz, in the mouse's own app (Logitech G HUB, Razer Synapse and the like) or with " +
            "the button underneath it, if it has one: Windows can't change it. A wireless mouse saving power, or one on " +
            "Bluetooth, can report less often too: test it again on its cable or its own receiver.",
            words.Advice);
    }

    [Fact(Timeout = 10_000)]
    public async Task The_driver_latency_test_counts_down_its_minute_then_names_the_worst_driver()
    {
        var cancellation = TestContext.Current.CancellationToken;
        var page = await RunAsync(cancellation);
        var card = page.Tests.Single(test => test.Id == TestIds.DriverLatency);
        var lines = new List<string>();
        card.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(CheckTestCard.Line))
                lock (lines)
                    lines.Add(card.Line);
        };

        var running = page.StartAsync(card);
        while (!_kernel.Running)
            await Task.Delay(10, cancellation);
        _kernel.Play(
            FakeKernelLatencyEvents.Dpc("nvlddmkm.sys", 1_250, "NVIDIA Windows Kernel Mode Driver"),
            FakeKernelLatencyEvents.Isr("nvlddmkm.sys", 90, "NVIDIA Windows Kernel Mode Driver"),
            FakeKernelLatencyEvents.Dpc("nvlddmkm.sys", 620, "NVIDIA Windows Kernel Mode Driver"),
            FakeKernelLatencyEvents.Dpc("ndis.sys", 310, "NDIS 6.30 driver"),
            FakeKernelLatencyEvents.HardFault());
        while (!running.IsCompleted)
        {
            _clock.Advance(TimeSpan.FromSeconds(1));
            await Task.Delay(20, cancellation);
        }
        await running;

        lock (lines)
            Assert.Contains(lines, line => line.StartsWith("Timing each driver. Use the PC as usual, but don't start a game · ", StringComparison.Ordinal));
        Assert.Equal("Last: nvlddmkm.sys, up to 1.25 ms", card.Line);
        var result = Assert.IsType<TestOutcome>(card.Result);
        Assert.Equal(("Long delays", true, true), (result.Headline, result.IsConcern, result.HasAdvice));
        Assert.Equal(
            [
                ("Worst driver", "NVIDIA Windows Kernel Mode Driver (nvlddmkm.sys)"),
                ("Its longest deferred call (DPC)", "1.25 ms"),
                ("Its longest interrupt", "0.09 ms"),
                ("Over 0.5 ms", "2 times in the minute"),
                ("Over 1 ms", "Once in the minute"),
                ("Next worst", "NDIS 6.30 driver (ndis.sys), up to 0.31 ms"),
                ("Hard page faults", "1: times a program waited while Windows read its memory back from the disk"),
            ],
            result.Readings.Select(r => (r.Label, r.Value)));
    }

    [Fact(Timeout = 10_000)]
    public async Task A_driver_latency_test_refused_while_a_game_is_measured_says_why_and_stays_not_run()
    {
        var cancellation = TestContext.Current.CancellationToken;
        using var playing = _live.Begin(SamplePc.User, new MeasuredGame(@"C:\Games\Valorant\VALORANT.exe", "VALORANT"));
        var page = await RunAsync(cancellation);
        var card = page.Tests.Single(test => test.Id == TestIds.DriverLatency);

        await page.StartAsync(card).WaitAsync(cancellation);

        Assert.StartsWith("VALORANT is being measured now", card.Message);
        Assert.Equal((card.Message, true, 0), (card.Line, card.NotRun, _kernel.Starts));
        Assert.Contains(page.TestsNotRun, item => item.Title == "Driver latency test not run yet");
    }

    [Fact(Timeout = 10_000)]
    public async Task A_test_puts_a_dot_on_PC_checks_while_it_runs_and_one_that_did_not_finish_turns_the_taskbar_button_red()
    {
        var cancellation = TestContext.Current.CancellationToken;
        using var playing = _live.Begin(SamplePc.User, new MeasuredGame(@"C:\Games\Valorant\VALORANT.exe", "VALORANT"));
        var jobs = new LongJobs();
        var page = new PcChecksPageViewModel(() => _client, SamplePc.Displays(), _ => Task.CompletedTask, _mice, _clock, jobs);
        await page.RunAsync().WaitAsync(cancellation);
        var dotted = false;
        jobs.PropertyChanged += (_, _) => dotted |= jobs.Running.ContainsKey(PcChecksPageViewModel.Page);

        await page.StartAsync(page.Tests.Single(test => test.Id == TestIds.DriverLatency)).WaitAsync(cancellation);

        Assert.True(dotted);
        Assert.Equal((0, TaskbarState.Error), (jobs.Running.Count, jobs.TaskbarState));
    }

    [Fact]
    public void A_driver_latency_result_with_no_long_delays_is_plain()
    {
        var words = CheckTestCards.Words(new DriverLatencyResult(_clock.GetUtcNow(), DriverLatencyGrade.Fine, "No driver held up the processor for long.")
        {
            Drivers = [new("storport.sys", null, 0.21, 0.04, 812, 95, 0, 0)],
            HardFaults = 0,
        });

        Assert.Equal(("Last: storport.sys, up to 0.21 ms", "Fine", false, false), (words.Line, words.Headline, words.IsConcern, words.HasAdvice));
        Assert.Equal(
            [
                ("Worst driver", "storport.sys"),
                ("Its longest deferred call (DPC)", "0.21 ms"),
                ("Its longest interrupt", "0.04 ms"),
                ("Over 0.5 ms", "None in the minute"),
                ("Over 1 ms", "None in the minute"),
                ("Hard page faults", "None"),
            ],
            words.Readings.Select(r => (r.Label, r.Value)));
    }

    [Fact]
    public void A_running_card_counts_down_its_step_and_shows_the_speed_tests_only_when_the_user_runs_one()
    {
        var card = CheckTestCards.Bufferbloat();

        card.Begin();
        Assert.Equal(("Starting…", false, 0.0), (card.Line, card.ShowsLinks, card.Job.Value));

        card.Report(new TestProgress(TestIds.Bufferbloat, "Measuring your line while it's quiet", 7, 0.05));
        Assert.Equal(("Measuring your line while it's quiet · 7 s left", false), (card.Line, card.ShowsLinks));

        card.Report(new TestProgress(TestIds.Bufferbloat, "Run a speed test now", 47, 0.3) { UserActs = true });
        Assert.Equal(("Run a speed test now · 47 s left", true, 0.3), (card.Line, card.ShowsLinks, card.Job.Value));
        Assert.Equal(["Waveform Bufferbloat Test", "Cloudflare Speed Test"], card.Links.Select(link => link.Title));

        card.Fail("The test didn't finish.");
        card.Report(new TestProgress(TestIds.Bufferbloat, "Run a speed test now", 46, 0.31) { UserActs = true });
        Assert.Equal(("The test didn't finish.", false, true), (card.Line, card.ShowsLinks, card.CanStart));
    }

    [Fact]
    public void A_running_card_draws_its_steps_as_a_job_bar_with_a_dot_on_PC_checks_until_it_finishes()
    {
        var jobs = new LongJobs();
        var card = CheckTestCards.Bufferbloat(jobs);

        card.Begin();
        var starting = (card.Job.IsRunning, card.Job.IsIndeterminate, jobs.Running[PcChecksPageViewModel.Page]);
        card.Report(new TestProgress(TestIds.Bufferbloat, "Run a speed test now", 47, 0.3) { UserActs = true });
        var reported = (card.Job.Value, card.Job.IsIndeterminate, jobs.Running[PcChecksPageViewModel.Page]);
        card.Finish(new TestOutcome("Last: 12 ms more when busy", "Some bufferbloat", true, [], "A busy line adds lag.", null, _clock.GetUtcNow()));

        Assert.Equal((true, true, "Bufferbloat test: Starting…"), starting);
        Assert.Equal((0.3, false, "Bufferbloat test: Run a speed test now · 47 s left"), reported);
        Assert.Equal((false, TaskbarState.None), (card.Job.IsRunning, jobs.TaskbarState));
        Assert.Empty(jobs.Running);
    }

    [Fact]
    public void A_bufferbloat_result_is_worded_with_its_readings_and_the_router_advice()
    {
        var result = new BufferbloatResult(_clock.GetUtcNow(), BufferbloatGrade.Some, "Your ping rose 31 ms.")
        {
            Isp = Isp, IdleMs = 9, BusyMs = 40, IncreaseMs = 31, RouterIdleMs = 0.4, RouterBusyMs = 1.2, SmartQueue = "Turn on SQM.",
        };

        var words = CheckTestCards.Words(result);

        Assert.Equal(("Last: +31 ms when busy, some bufferbloat", "Some bufferbloat", true), (words.Line, words.Headline, words.IsConcern));
        Assert.Equal(
            [
                ("Idle ping", "9 ms, while the line was quiet"),
                ("Busy ping", "40 ms, the busiest tenth of the speed test's minute"),
                ("Increase", "+31 ms"),
                ("Your router", "under 1 ms quiet, 1 ms busy"),
            ],
            words.Readings.Select(r => (r.Label, r.Value)));
        Assert.Equal(("Turn on SQM.", true), (words.Advice, words.HasAdvice));
    }
}
