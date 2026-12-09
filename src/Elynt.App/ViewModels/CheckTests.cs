using System.Globalization;
using Elynt.Core.Checks;
using Elynt.Core.Connection;
using Elynt.Core.Ipc;
using Elynt.Core.Tweaks;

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
public sealed class CheckTestCard(
    string id,
    string name,
    string summary,
    string about,
    string button,
    Func<EnginePipeClient, IProgress<TestProgress>, Task<TestOutcome>> run,
    Func<TestResults, TestOutcome?> last,
    IReadOnlyList<Source>? links = null) : ObservableObject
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
                Changed(nameof(CanStart), nameof(NotRun), nameof(Line), nameof(ShowsLinks), nameof(Step), nameof(Fraction));
        }
    }

    public bool CanStart => !IsRunning;

    /// <summary>What it is doing now, with the seconds left in that step: "Run a speed test now · 47 s left".</summary>
    public string Step => _progress is not { } progress ? "Starting…"
        : progress.SecondsLeft > 0 ? $"{progress.Step} · {progress.SecondsLeft} s left"
        : progress.Step;

    /// <summary>How far the test has got, from 0 to 1, for its meter.</summary>
    public double Fraction => _progress?.Fraction ?? 0;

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
    }

    /// <summary>One step of the running test, as the service sends it. Ignored once the test has finished.</summary>
    public void Report(TestProgress progress)
    {
        if (!IsRunning)
            return;
        _progress = progress;
        Changed(nameof(Step), nameof(Fraction), nameof(ShowsLinks), nameof(Line));
    }

    public void Finish(TestOutcome result)
    {
        Result = result;
        IsRunning = false;
    }

    public void Fail(string message)
    {
        Message = message;
        IsRunning = false;
    }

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
    public static IReadOnlyList<CheckTestCard> All() => [Connection(), Bufferbloat()];

    public static CheckTestCard Connection() => new(
        TestIds.Connection,
        "Check my connection",
        "Ten seconds of pings to your router and your ISP show whether lag starts at home or on the line.",
        "Ten seconds of pings to your router and to your ISP's first router, with no game needed. Spikes at the router " +
        "mean the problem is at home (Wi-Fi, a cable or the router); spikes only past it mean a busy line. Only pings are " +
        "sent, and nothing is changed.",
        "Run",
        async (engine, progress) => Words(await engine.RunConnectionTestAsync(progress)),
        results => results.Connection is { } result ? Words(result) : null);

    public static CheckTestCard Bufferbloat() => new(
        TestIds.Bufferbloat,
        "Bufferbloat test",
        "Shows how much lag a busy line adds, while you run a free web speed test.",
        "Pings your ISP while your line is quiet for 10 seconds, then for a minute while you run a free web speed test in " +
        "your browser, and shows how much lag the busy line added. Pause downloads first, and start the speed test when " +
        "the card says so. The app never loads your line itself, and never changes your router.",
        "Start",
        async (engine, progress) => Words(await engine.RunBufferbloatTestAsync(progress)),
        results => results.Bufferbloat is { } result ? Words(result) : null,
        SpeedTests);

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
