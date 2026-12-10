using System.Globalization;
using Elynt.Core.Checks;
using Elynt.Core.Connection;
using Elynt.Core.Ipc;
using Elynt.Core.Tweaks;
using Polling = Elynt.App.MousePolling;

namespace Elynt.App.ViewModels;

/// <summary>
/// A test the user starts from PC checks: its card under TESTS YOU START (its name, its last result or "Not run yet",
/// and its button), its steps while it runs, and its last result in the detail pane. A new test is one more card in
/// <see cref="CheckTestCards.All"/>.
/// </summary>
/// <param name="id">The test's id, as its progress and stored result carry it (<see cref="TestIds"/>).</param>
/// <param name="summary">One line on what it shows, for Home while it hasn't been run.</param>
/// <param name="about">What it does and what the user does meanwhile, for the detail pane.</param>
/// <param name="button">The button that starts it: "Run", "Start".</param>
/// <param name="run">Runs the test through the service, reporting its steps, and words its result.</param>
/// <param name="last">Its last result from what the service keeps, worded; null while it hasn't been run.</param>
/// <param name="links">Pages the user opens during the test, such as free web speed tests.</param>
/// <param name="jobs">The window's long jobs, which show the running test as a dot on PC checks and on the taskbar button.</param>
public sealed class CheckTestCard(
    string id,
    string name,
    string summary,
    string about,
    string button,
    Func<EnginePipeClient, IProgress<TestProgress>, Task<TestOutcome>> run,
    Func<TestResults, TestOutcome?> last,
    IReadOnlyList<Source>? links = null,
    LongJobs? jobs = null) : ObservableObject
{
    private TestOutcome? _result;
    private bool _running;
    private TestProgress? _progress;
    private string? _message;

    public string Id => id;

    /// <summary>How Home's item and the sidebar search open it: PC checks with this card selected.</summary>
    public string Key => $"test:{id}";

    public string Name => name;

    public string Summary => summary;

    public string About => about;

    public string Button => button;

    public IReadOnlyList<Source> Links => links ?? [];

    public bool HasLinks => Links.Count > 0;

    /// <summary>The last result, worded; null while it hasn't been run.</summary>
    public TestOutcome? Result
    {
        get => _result;
        private set
        {
            if (Set(ref _result, value))
                Changed(nameof(HasResult), nameof(NotRun), nameof(Line));
        }
    }

    public bool HasResult => Result is not null;

    /// <summary>Never run on this PC, and not running now: Home lists it.</summary>
    public bool NotRun => Result is null && !IsRunning;

    public bool IsRunning
    {
        get => _running;
        private set
        {
            if (Set(ref _running, value))
                Changed(nameof(CanStart), nameof(NotRun), nameof(Line), nameof(ShowsLinks), nameof(Step));
        }
    }

    public bool CanStart => !IsRunning;

    /// <summary>What it is doing now, with the seconds left in that step: "Run a speed test now · 47 s left".</summary>
    public string Step => _progress is not { } progress ? "Starting…"
        : progress.SecondsLeft > 0 ? $"{progress.Step} · {progress.SecondsLeft} s left"
        : progress.Step;

    /// <summary>The test while it runs, for its bar on the card and in the detail pane: how far it has got, and its step.</summary>
    public LongJob Job { get; } = (jobs ?? new LongJobs()).For(PcChecksPageViewModel.Page);

    /// <summary>The user does something now (runs a speed test), so the card shows the links to do it with.</summary>
    public bool ShowsLinks => IsRunning && _progress?.UserActs == true && HasLinks;

    /// <summary>Why the last run didn't finish, until the next one starts.</summary>
    public string? Message
    {
        get => _message;
        private set
        {
            if (Set(ref _message, value))
                Changed(nameof(Line));
        }
    }

    /// <summary>The card's line: its step while it runs, else why it didn't finish, its last result or "Not run yet".</summary>
    public string Line => IsRunning ? Step : Message ?? Result?.Line ?? "Not run yet";

    internal Task<TestOutcome> RunAsync(EnginePipeClient engine, IProgress<TestProgress> progress) => run(engine, progress);

    /// <summary>The test has been sent to the service.</summary>
    public void Begin()
    {
        _progress = null;
        Message = null;
        IsRunning = true;
        Job.Start(JobText);
    }

    /// <summary>One step of the running test, as the service sends it. Ignored once the test has finished.</summary>
    public void Report(TestProgress progress)
    {
        if (!IsRunning)
            return;
        _progress = progress;
        Changed(nameof(Step), nameof(ShowsLinks), nameof(Line));
        Job.Report(progress.Fraction, JobText);
    }

    public void Finish(TestOutcome result)
    {
        Result = result;
        IsRunning = false;
        Job.End(succeeded: true);
    }

    public void Fail(string message)
    {
        Message = message;
        IsRunning = false;
        Job.End(succeeded: false);
    }

    // The sidebar dot's tooltip and the bar's name: "Bufferbloat test: Run a speed test now · 47 s left".
    private string JobText => $"{Name}: {Step}";

    /// <summary>Shows the last result the service keeps, unless the test is running now.</summary>
    public void Show(TestResults results)
    {
        if (!IsRunning)
            Result = last(results);
    }

    /// <summary>Forgets the last result when the connection drops, so nothing old shows as current.</summary>
    public void Forget()
    {
        Result = null;
        Message = null;
    }

    private void Changed(params string[] names)
    {
        foreach (var name in names)
            OnPropertyChanged(name);
    }
}

/// <summary>
/// A test that ended with nothing to keep: it couldn't start, nothing was measured, or it stopped part-way. Its message
/// says why in plain words, and that nothing was changed; the card shows it and keeps the last result.
/// </summary>
public sealed class TestNotFinishedException(string message) : Exception(message);

/// <summary>A test's last result as PC checks shows it: one line on its card, and the whole result in the detail pane.</summary>
/// <param name="Line">The card's line: "Last: router 1 ms, ISP 9 ms".</param>
/// <param name="Headline">The result in a few words: "Steady", "Bufferbloat".</param>
/// <param name="IsConcern">The result is worth acting on (spikes, a busy line, bufferbloat), so its headline is orange.</param>
/// <param name="Readings">What it measured, a row each.</param>
/// <param name="Verdict">What that means, in full sentences.</param>
/// <param name="Advice">What to do about it beyond this PC (the router's Smart Queue Management), or null.</param>
/// <param name="RanAt">When it ran.</param>
public sealed record TestOutcome(
    string Line, string Headline, bool IsConcern, IReadOnlyList<TestReading> Readings, string Verdict, string? Advice,
    DateTimeOffset RanAt)
{
    public bool HasAdvice => Advice is not null;

    public bool IsPlain => !IsConcern;

    /// <summary>When it ran, as the PC's clock shows it.</summary>
    public string RanText => $"Ran {RanAt.ToLocalTime().ToString("g", CultureInfo.CurrentCulture)}";
}

/// <summary>One thing a test measured: "Idle ping", "9 ms".</summary>
public sealed record TestReading(string Label, string Value);

/// <summary>The tests the user starts from PC checks, each a card, and the words for their results.</summary>
public static class CheckTestCards
{
    /// <summary>Free web speed tests that show latency under load, for the bufferbloat test's busy minute.</summary>
    public static IReadOnlyList<Source> SpeedTests { get; } =
    [
        new("Waveform Bufferbloat Test", "https://www.waveform.com/tools/bufferbloat"),
        new("Cloudflare Speed Test", "https://speed.cloudflare.com/"),
    ];

    /// <summary>Every test card, in the page's order. A new test is one more entry here.</summary>
    /// <param name="mice">Every mouse's reports, which the mouse polling test listens to.</param>
    /// <param name="clock">Counts down the mouse polling test's two seconds.</param>
    /// <param name="jobs">The window's long jobs, which show a running test as a dot on PC checks.</param>
    public static IReadOnlyList<CheckTestCard> All(IMouseInput mice, TimeProvider? clock = null, LongJobs? jobs = null) =>
        [MousePolling(mice, clock ?? TimeProvider.System, jobs), DriverLatency(jobs), Connection(jobs), Bufferbloat(jobs)];

    public static CheckTestCard MousePolling(IMouseInput mice, TimeProvider clock, LongJobs? jobs = null) => new(
        TestIds.MousePolling,
        "Mouse polling rate",
        "Two seconds of moving your mouse in circles show how often it tells the PC where it is.",
        "Shows how many times a second each mouse reports its movement to the PC: the more often, the sooner a game sees " +
        "it. Press Start, then move the mouse in quick circles until the countdown ends. The app only listens to the " +
        "mouse and changes nothing. Windows can't change a mouse's rate: the mouse's own app or a button on it does.",
        "Start",
        async (engine, progress) => Words(await engine.SaveMousePollingAsync(await MeasureMiceAsync(mice, clock, progress))),
        results => results.MousePolling is { } result ? Words(result) : null,
        jobs: jobs);

    public static CheckTestCard DriverLatency(LongJobs? jobs = null) => new(
        TestIds.DriverLatency,
        "Driver latency test",
        "A one-minute trace names any driver that holds up the processor, a cause of sound crackle and stutter.",
        "Times every driver's work on the processor for a minute, from Windows' own kernel events, with nothing to " +
        "install. A driver that holds the processor too long makes sound crackle and games stutter, and this names it. " +
        "Use the PC as usual meanwhile (play music or a video if sound crackles), but don't start a game: the test never " +
        "runs while a game is measured, and stops if one starts. Nothing is changed.",
        "Run 60-second test",
        async (engine, progress) =>
        {
            // A run that didn't finish (a game was measured, the trace couldn't start) isn't kept: the card says why.
            var result = await engine.RunDriverLatencyTestAsync(progress);
            return result.Finished ? Words(result) : throw new TestNotFinishedException(result.Verdict);
        },
        results => results.DriverLatency is { } result ? Words(result) : null,
        jobs: jobs);

    public static CheckTestCard Connection(LongJobs? jobs = null) => new(
        TestIds.Connection,
        "Check my connection",
        "Ten seconds of pings to your router and your ISP show whether lag starts at home or on the line.",
        "Ten seconds of pings to your router and to your ISP's first router, with no game needed. Spikes at the router " +
        "mean the problem is at home (Wi-Fi, a cable or the router); spikes only past it mean a busy line. Only pings are " +
        "sent, and nothing is changed.",
        "Run",
        async (engine, progress) => Words(await engine.RunConnectionTestAsync(progress)),
        results => results.Connection is { } result ? Words(result) : null,
        jobs: jobs);

    public static CheckTestCard Bufferbloat(LongJobs? jobs = null) => new(
        TestIds.Bufferbloat,
        "Bufferbloat test",
        "Shows how much lag a busy line adds, while you run a free web speed test.",
        "Pings your ISP while your line is quiet for 10 seconds, then for a minute while you run a free web speed test in " +
        "your browser, and shows how much lag the busy line added. Pause downloads first, and start the speed test when " +
        "the card says so. The app never loads your line itself, and never changes your router.",
        "Start",
        async (engine, progress) => Words(await engine.RunBufferbloatTestAsync(progress)),
        results => results.Bufferbloat is { } result ? Words(result) : null,
        SpeedTests,
        jobs);

    /// <summary>
    /// Listens to every mouse for <see cref="Polling.Length"/> while the card counts down, then works out each
    /// mouse's rate. Throws <see cref="TestNotFinishedException"/> when the window can't listen or no mouse moved enough.
    /// </summary>
    private static async Task<MousePollingResult> MeasureMiceAsync(IMouseInput mice, TimeProvider clock, IProgress<TestProgress> progress)
    {
        var ranAt = clock.GetUtcNow();
        IMouseListening listening;
        try
        {
            listening = mice.Listen();
        }
        catch (Exception ex)
        {
            throw new TestNotFinishedException($"The app couldn't listen to the mouse: {ex.Message} Nothing was changed.");
        }
        MouseRecording recording;
        using (listening)
        {
            var seconds = (int)Polling.Length.TotalSeconds;
            for (var left = seconds; left > 0; left--)
            {
                progress.Report(new TestProgress(TestIds.MousePolling, "Move your mouse in circles", left, (double)(seconds - left) / seconds)
                {
                    UserActs = true,
                });
                await Task.Delay(TimeSpan.FromSeconds(1), clock);
            }
            recording = listening.Stop();
        }
        var result = Polling.Measure(recording, ranAt);
        if (result.Mice.Count == 0)
            throw new TestNotFinishedException(
                "No mouse moved during the two seconds, so nothing was measured. Press Start, then move your mouse in circles " +
                "until the countdown ends.");
        if (result.Mice.All(mouse => mouse.Hz is null))
            throw new TestNotFinishedException(
                "The mouse moved too little to tell its rate, so nothing was kept. Press Start, then move it in quick circles " +
                "until the countdown ends.");
        return result;
    }

    private const string LowRateAdvice =
        "Set a higher rate, such as 1000 Hz, in the mouse's own app (Logitech G HUB, Razer Synapse and the like) or with " +
        "the button underneath it, if it has one: Windows can't change it. A wireless mouse saving power, or one on " +
        "Bluetooth, can report less often too: test it again on its cable or its own receiver.";

    /// <summary>The mouse polling test's result in words: each mouse's rate, and advice for one that is low.</summary>
    public static TestOutcome Words(MousePollingResult result)
    {
        var measured = result.Mice.Where(mouse => mouse.Hz is not null).ToList();
        var low = measured.Where(mouse => Polling.IsLow(mouse.Hz!.Value)).MinBy(mouse => mouse.Hz);
        var headline = low is not null ? "Low rate" : measured.Count > 0 ? "Fine" : "Can't tell";
        var readings = result.Mice.Select(mouse => new TestReading(mouse.Name, mouse.Hz switch
        {
            { } hz when Polling.IsLow(hz) => $"{Hz(hz)}, from {mouse.Reports} reports: low",
            { } hz => $"{Hz(hz)}, from {mouse.Reports} reports",
            null => $"Moved too little to tell ({mouse.Reports} reports)",
        })).ToList();
        var slowest = measured.MinBy(mouse => mouse.Hz);
        var verdict = (low, slowest) switch
        {
            ({ } l, _) => $"{l.Name} reports only {Number(l.Hz!.Value)} times a second, so a game can see its movement up to " +
                          $"{Gap(l.Hz.Value)} ms late. Gaming mice usually offer 1000 Hz.",
            (null, { } s) => $"A game sees {(measured.Count == 1 ? "this mouse's" : "each mouse's")} movement within {Gap(s.Hz!.Value)} ms " +
                             "of it happening, " + (s.Hz >= 1000 ? "which is as quick as mice usually get." : "which is quick. Many gaming mice offer 1000 Hz."),
            _ => "Every mouse moved too little to tell its rate. Run the test again and move the mouse in quick circles until the countdown ends.",
        };
        var line = "Last: " + string.Join(", ", result.Mice.Select(mouse => mouse.Hz is { } hz ? Hz(hz) : "can't tell"));
        return new(line, headline, low is not null, readings, verdict, low is not null ? LowRateAdvice : null, result.RanAt);
    }

    private static string Hz(double hz) => $"{Number(hz)} Hz";

    private static string Number(double value) => value.ToString("0", CultureInfo.CurrentCulture);

    /// <summary>The time between reports at a rate: 8 at 125 Hz, 0.13 at 8000 Hz.</summary>
    private static string Gap(double hz) => (1000 / hz).ToString("0.##", CultureInfo.CurrentCulture);

    /// <summary>The driver latency test's result in words: the worst driver, its longest times and counts, and hard faults.</summary>
    public static TestOutcome Words(DriverLatencyResult result)
    {
        var headline = result.Grade switch
        {
            DriverLatencyGrade.Fine => "Fine",
            DriverLatencyGrade.Some => "Some delay",
            DriverLatencyGrade.High => "Long delays",
            _ => "Can't tell",
        };
        var concern = result.Grade == DriverLatencyGrade.High;
        if (result.Drivers.Count == 0)
            return new("Last: no driver seen at work", headline, concern, [HardFaults(result.HardFaults)], result.Verdict, result.Advice, result.RanAt);
        var worst = result.Drivers[0];
        var rest = result.Drivers.Skip(1).ToList();
        List<TestReading> readings =
        [
            new("Worst driver", worst.Named),
            new("Its longest deferred call (DPC)", worst.Dpcs > 0 ? $"{Routine(worst.LongestDpcMs)} ms" : "None"),
            new("Its longest interrupt", worst.Interrupts > 0 ? $"{Routine(worst.LongestIsrMs)} ms" : "None"),
            new("Over 0.5 ms", $"{Times(worst.OverHalfMs)} in the minute"),
            new("Over 1 ms", $"{Times(worst.OverOneMs)} in the minute"),
        ];
        if (rest.Count > 0)
            readings.Add(new("Next worst", string.Join("; ", rest.Take(2).Select(driver => $"{driver.Named}, up to {Routine(driver.LongestMs)} ms"))));
        readings.Add(HardFaults(result.HardFaults));
        return new($"Last: {worst.Driver}, up to {Routine(worst.LongestMs)} ms", headline, concern, readings, result.Verdict, result.Advice, result.RanAt);
    }

    private static TestReading HardFaults(int count) => new("Hard page faults",
        count == 0 ? "None" : $"{count}: times a program waited while Windows read its memory back from the disk");

    private static string Times(int count) => count switch
    {
        0 => "None",
        1 => "Once",
        _ => $"{count} times",
    };

    /// <summary>A driver's routine time as the cards show it, to a hundredth of a millisecond: "0.31".</summary>
    private static string Routine(double ms) => ms.ToString("0.00", CultureInfo.CurrentCulture);

    /// <summary>Check my connection's result in words.</summary>
    public static TestOutcome Words(ConnectionTestResult result)
    {
        var line = (result.Router.Numbers, result.Isp.Numbers) switch
        {
            ({ } router, { } isp) => $"Last: router {Ms(router.MedianMs)}, ISP {Ms(isp.MedianMs)}",
            ({ } router, null) => $"Last: router {Ms(router.MedianMs)}, ISP not measured",
            _ => "Last: couldn't measure",
        };
        var headline = result.Problem switch
        {
            ConnectionProblem.None => "Steady",
            ConnectionProblem.Home => "Spikes at home",
            ConnectionProblem.BusyLine => "A busy line",
            _ => "Can't tell",
        };
        var concern = result.Problem is ConnectionProblem.Home or ConnectionProblem.BusyLine;
        return new(line, headline, concern, [new("Your router", Numbers(result.Router)), new("Your ISP", Numbers(result.Isp))],
            result.Diagnosis, null, result.RanAt);
    }

    /// <summary>The bufferbloat test's result in words.</summary>
    public static TestOutcome Words(BufferbloatResult result)
    {
        var grade = result.Grade switch
        {
            BufferbloatGrade.Fine => "Fine",
            BufferbloatGrade.Some => "Some bufferbloat",
            BufferbloatGrade.Bufferbloat => "Bufferbloat",
            _ => "Can't tell",
        };
        var concern = result.Grade is BufferbloatGrade.Some or BufferbloatGrade.Bufferbloat;
        if (result is not { IdleMs: { } idle, BusyMs: { } busy, IncreaseMs: { } increase })
            return new("Last: couldn't measure your line", grade, concern, [], result.Verdict, result.SmartQueue, result.RanAt);
        List<TestReading> readings =
        [
            new("Idle ping", $"{Ms(idle)}, while the line was quiet"),
            new("Busy ping", $"{Ms(busy)}, the busiest tenth of the speed test's minute"),
            new("Increase", $"+{Ms(increase)}"),
        ];
        if (result is { RouterIdleMs: { } routerIdle, RouterBusyMs: { } routerBusy })
            readings.Add(new("Your router", $"{Ms(routerIdle)} quiet, {Ms(routerBusy)} busy"));
        return new($"Last: +{Ms(increase)} when busy, {grade.ToLowerInvariant()}", grade, concern, readings, result.Verdict,
            result.SmartQueue, result.RanAt);
    }

    private static string Numbers(PingTarget target) => target.Numbers switch
    {
        { } numbers => $"{Ms(numbers.MedianMs)}, jitter {Ms(numbers.JitterMs)}, " +
                       (numbers.LossPercent > 0 ? $"{numbers.LossPercent.ToString("0", CultureInfo.CurrentCulture)}% lost" : "no loss"),
        null when target.Silent => "Doesn't answer ping",
        null when target.Address is null => "Not found",
        _ => "No answer",
    };

    /// <summary>A round trip as the cards show it: whole milliseconds, and "under 1 ms" for a router on a cable.</summary>
    private static string Ms(double ms) =>
        ms < 0.5 ? "under 1 ms" : $"{Math.Round(ms).ToString("0", CultureInfo.CurrentCulture)} ms";
}
