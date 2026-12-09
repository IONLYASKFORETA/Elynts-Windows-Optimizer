using System.IO.Pipes;
using Elynt.App.ViewModels;
using Elynt.Core;
using Elynt.Core.Checks;
using Elynt.Core.Connection;
using Elynt.Core.Ipc;
using Elynt.Core.Journal;
using Elynt.Core.Tests;
using Elynt.Core.Tests.Connection;
using Elynt.Core.Tweaks;
using Microsoft.Extensions.Time.Testing;

namespace Elynt.App.Tests;

/// <summary>
/// The tests the user starts on PC checks, as cards, against a PC where none has run yet, served over a real pipe on a
/// fake clock: Home's "not run yet" items, a test run from its card with its steps and then its result, and the
/// card's words while it runs.
/// </summary>
public sealed class TestCardTests : IAsyncLifetime
{
    private const string Router = "192.168.1.1";
    private const string Isp = "198.51.100.1";

    private readonly string _pipeName = $"elynt-test-{Guid.NewGuid():N}";
    private readonly CancellationTokenSource _stop = new();
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 9, 19, 0, 0, TimeSpan.Zero));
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
            },
            new ChangeJournal(new InMemoryJournalStore()),
            SamplePc.User,
            clock: _clock);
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
        var page = new PcChecksPageViewModel(() => _client, SamplePc.Displays(), _ => Task.CompletedTask);
        await page.RunAsync().WaitAsync(cancellation);
        return page;
    }

    [Fact(Timeout = 10_000)]
    public async Task Home_lists_each_test_not_run_yet_with_a_button_that_opens_its_card()
    {
        var page = await RunAsync(TestContext.Current.CancellationToken);

        Assert.Equal(["Check my connection not run yet", "Bufferbloat test not run yet"], page.TestsNotRun.Select(item => item.Title));
        Assert.All(page.TestsNotRun, item => Assert.Equal((WorthALookKind.NotRun, "Open in PC checks"), (item.Kind, item.Button)));
        Assert.All(page.Tests, test => Assert.Equal(("Not run yet", true), (test.Line, test.NotRun)));

        page.Select(page.TestsNotRun[1].Opens.RowId!);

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
        Assert.Equal(["Bufferbloat test not run yet"], page.TestsNotRun.Select(item => item.Title));

        // Kept by the service: a fresh page shows it too.
        var again = await RunAsync(cancellation);
        Assert.Equal("Last: router 1 ms, ISP 9 ms", again.Tests.Single(test => test.Id == TestIds.Connection).Line);
    }

    [Fact]
    public void A_running_card_counts_down_its_step_and_shows_the_speed_tests_only_when_the_user_runs_one()
    {
        var card = CheckTestCards.Bufferbloat();

        card.Begin();
        Assert.Equal(("Starting…", false, 0.0), (card.Line, card.ShowsLinks, card.Fraction));

        card.Report(new TestProgress(TestIds.Bufferbloat, "Measuring your line while it's quiet", 7, 0.05));
        Assert.Equal(("Measuring your line while it's quiet · 7 s left", false), (card.Line, card.ShowsLinks));

        card.Report(new TestProgress(TestIds.Bufferbloat, "Run a speed test now", 47, 0.3) { UserActs = true });
        Assert.Equal(("Run a speed test now · 47 s left", true, 0.3), (card.Line, card.ShowsLinks, card.Fraction));
        Assert.Equal(["Waveform Bufferbloat Test", "Cloudflare Speed Test"], card.Links.Select(link => link.Title));

        card.Fail("The test didn't finish.");
        card.Report(new TestProgress(TestIds.Bufferbloat, "Run a speed test now", 46, 0.31) { UserActs = true });
        Assert.Equal(("The test didn't finish.", false, true), (card.Line, card.ShowsLinks, card.CanStart));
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
