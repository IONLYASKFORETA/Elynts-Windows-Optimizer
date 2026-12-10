using System.Collections.ObjectModel;
using System.Globalization;
using Elynt.Core.Checks;
using Elynt.Core.Ipc;
using Serilog;

namespace Elynt.App.ViewModels;

/// <summary>
/// The PC checks page: the tests the user starts, each a card with its last result, then every check's rows under
/// FOUND, CAN'T TELL, OK (folded) and DISMISSED, and the selected card or row in the detail pane: a test's whole result,
/// or a check's fix and "This is on purpose". The window reads the monitors itself and sends them with each run, because
/// the service can't see the desktop.
/// </summary>
/// <param name="client">The current connection to the service, or null while disconnected.</param>
/// <param name="displays">The monitors on this desktop.</param>
/// <param name="fix">Carries out a finding's fix: opens its tweak, starts a cleanup scan, or opens Windows' display settings.</param>
/// <param name="mice">Every mouse's reports, which the mouse polling test listens to in the window.</param>
/// <param name="clock">Counts down the mouse polling test's two seconds.</param>
/// <param name="jobs">The window's long jobs, which show a running test as a dot on PC checks and on the taskbar button.</param>
public sealed class PcChecksPageViewModel(
    Func<EnginePipeClient?> client, IDisplays displays, Func<FixView, Task>? fix = null, IMouseInput? mice = null, TimeProvider? clock = null,
    LongJobs? jobs = null)
    : ObservableObject
{
    /// <summary>The page's name in the sidebar.</summary>
    public const string Page = "PC checks";

    public const string FoundSection = "FOUND";
    public const string CantTellSection = "CAN'T TELL";
    public const string OkSection = "OK";
    public const string DismissedSection = "DISMISSED";

    private Task _running = Task.CompletedTask;
    private bool _runAgain;
    private bool _checked;
    private DateTimeOffset _checkedAt;
    private CheckRow? _selectedCheck;
    private CheckTestCard? _selectedTest;
    private IReadOnlyList<WorthALookItem>? _findings;
    private IReadOnlyList<WorthALookItem> _testsNotRun = [];
    private string? _message;
    private string? _checkMessage;

    /// <summary>Every check's rows, in the page's order: found, can't tell, OK, then dismissed. The page groups them by <see cref="CheckRow.Section"/>.</summary>
    public ObservableCollection<CheckRow> Checks { get; } = [];

    /// <summary>
    /// The tests the user starts (mouse polling, driver latency, Check my connection, the bufferbloat test), each a card
    /// under TESTS YOU START, in <see cref="CheckTestCards.All"/>'s order. The section shows while there is at least one.
    /// </summary>
    public ObservableCollection<CheckTestCard> Tests { get; } = [.. CheckTestCards.All(mice ?? NoMice.Instance, clock)];

    public bool HasTests => Tests.Count > 0;

    /// <summary>The checks have answered at least once since the window connected.</summary>
    public bool HasChecked => _checked;

    /// <summary>When the checks last ran, and when they run again by themselves.</summary>
    public string CheckedText => _checked
        ? $"Checked at {_checkedAt.ToLocalTime().ToString("t", CultureInfo.CurrentCulture)}. The checks run again when the app opens and when a monitor or driver changes."
        : "";

    /// <summary>The first run since connecting hasn't answered yet, and nothing went wrong: the page says it is checking.</summary>
    public bool IsWaiting => !_checked && Message is null;

    /// <summary>The OK fold's line: how many checks found nothing, so the folded list still says what it holds.</summary>
    public string OkSummary => Checks.Count(c => c.Section == OkSection) switch
    {
        1 => "1 check found nothing to fix.",
        var n => $"{n} checks found nothing to fix.",
    };

    /// <summary>The row the detail pane shows. Selecting one lets go of a selected test.</summary>
    public CheckRow? SelectedCheck
    {
        get => _selectedCheck;
        set
        {
            if (!Set(ref _selectedCheck, value))
                return;
            CheckMessage = null;
            OnPropertyChanged(nameof(HasCheck));
            if (value is not null)
                SelectedTest = null;
        }
    }

    public bool HasCheck => SelectedCheck is not null;

    /// <summary>The test whose card the detail pane shows, with its whole last result. Selecting one lets go of a row.</summary>
    public CheckTestCard? SelectedTest
    {
        get => _selectedTest;
        set
        {
            if (!Set(ref _selectedTest, value))
                return;
            OnPropertyChanged(nameof(HasTest));
            if (value is not null)
                SelectedCheck = null;
        }
    }

    public bool HasTest => SelectedTest is not null;

    /// <summary>
    /// Each test not run yet on this PC, as a Worth a look item for Home that opens its card here; none until the
    /// service has said which have run.
    /// </summary>
    public IReadOnlyList<WorthALookItem> TestsNotRun
    {
        get => _testsNotRun;
        private set => Set(ref _testsNotRun, value);
    }

    /// <summary>
    /// Starts a test from its card, over the long-job connection, so the rest of the window keeps working. Its card shows
    /// each step as it comes and then its result, which the service keeps; Home stops listing it as not run.
    /// </summary>
    public async Task StartAsync(CheckTestCard test)
    {
        if (test.IsRunning || client() is not { } engine)
            return;
        SelectedTest = test;
        test.Begin();
        var job = jobs?.For(Page);
        job?.Start($"{test.Name}: {test.Step}");
        try
        {
            test.Finish(await test.RunAsync(engine, new Progress<TestProgress>(progress =>
            {
                test.Report(progress);
                job?.Report(progress.Fraction, $"{test.Name}: {test.Step}");
            })));
            job?.End(succeeded: true);
        }
        catch (TestNotFinishedException ex)
        {
            Log.Information("{Test} didn't finish: {Why}", test.Name, ex.Message);
            test.Fail(ex.Message);
        }
        catch (ServiceConnectionLostException ex)
        {
            Log.Error(ex, "The connection was lost while {Test} ran", test.Name);
            test.Fail("The connection to the service was lost, so the test didn't finish. A test only measures, so nothing " +
                      "was changed. Close the app and open it again, then run it once more.");
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Running {Test} failed", test.Name);
            test.Fail($"The test didn't finish: {ex.Message} A test only measures, so nothing was changed.");
        }
        // Still running here only when it didn't finish.
        job?.End(succeeded: false);
        ListTestsNotRun();
    }

    private void ListTestsNotRun() => TestsNotRun = Tests
        .Where(test => test.NotRun)
        .Select(test => new WorthALookItem(WorthALookKind.NotRun, $"{test.Name} not run yet", test.Summary, $"Open in {Page}",
            new PageTarget(Page, test.Key)))
        .ToList();

    /// <summary>
    /// Each finding not marked as on purpose, as a Worth a look item for Home; null until the checks have run. A soft
    /// note (a second monitor on the motherboard) stays on this page only.
    /// </summary>
    public IReadOnlyList<WorthALookItem>? Findings
    {
        get => _findings;
        private set => Set(ref _findings, value);
    }

    /// <summary>Why the checks couldn't run, on the page.</summary>
    public string? Message
    {
        get => _message;
        private set
        {
            if (Set(ref _message, value))
                OnPropertyChanged(nameof(IsWaiting));
        }
    }

    /// <summary>The answer to "This is on purpose" or "Show again", in the detail pane.</summary>
    public string? CheckMessage
    {
        get => _checkMessage;
        private set => Set(ref _checkMessage, value);
    }

    /// <summary>
    /// Runs every check: when the window connects, after a monitor, graphics or driver change, and after a measured game
    /// closes, whose in-game findings it then lists. A run asked for while one is going runs once more after it, so the
    /// last change is always the one shown.
    /// </summary>
    public Task RunAsync()
    {
        if (!_running.IsCompleted)
        {
            _runAgain = true;
            return _running;
        }
        return _running = RunUntilCurrentAsync();
    }

    private async Task RunUntilCurrentAsync()
    {
        do
        {
            _runAgain = false;
            if (client() is not { } engine)
                return;
            try
            {
                var desktop = await Task.Run(ReadDesktop);
                Show(await engine.ListChecksAsync(desktop));
                Message = null;
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Running the PC checks failed");
                Message = ServiceFailure.Read(ex, "Couldn't run the PC checks");
            }
        }
        while (_runAgain);
    }

    private DesktopReadings ReadDesktop()
    {
        try
        {
            return new DesktopReadings(displays.Read());
        }
        catch (Exception ex)
        {
            // The display checks then say they can't tell, and why; the rest still run.
            Log.Warning(ex, "Couldn't read the monitors");
            return new DesktopReadings(null, ex.Message);
        }
    }

    /// <summary>
    /// Selects a row or a test's card by its key, e.g. a finding or a test not run opened from Home. A key the page
    /// doesn't list yet, such as a tray note's finding from the game that just closed, runs the checks again and is
    /// selected once they list it; one they still don't list leaves the selection.
    /// </summary>
    public async Task SelectAsync(string key)
    {
        if (TrySelect(key))
            return;
        await RunAsync();
        TrySelect(key);
    }

    private bool TrySelect(string key)
    {
        if (Checks.FirstOrDefault(c => c.Key == key) is { } row)
            SelectedCheck = row;
        else if (Tests.FirstOrDefault(t => t.Key == key) is { } test)
            SelectedTest = test;
        else
            return false;
        return true;
    }

    /// <summary>"This is on purpose": the finding moves under Dismissed until its reading changes.</summary>
    public Task DismissAsync(CheckRow row) => ChangeAsync(row, (engine, key) => engine.DismissCheckAsync(key), "Marking a finding as on purpose");

    /// <summary>"Show again": a dismissed finding goes back under Found.</summary>
    public Task ShowAgainAsync(CheckRow row) => ChangeAsync(row, (engine, key) => engine.ShowCheckAgainAsync(key), "Showing a finding again");

    private async Task ChangeAsync(CheckRow row, Func<EnginePipeClient, string, Task<CheckCommandResult>> change, string what)
    {
        if (client() is not { } engine)
            return;
        try
        {
            var result = await change(engine, row.Key);
            Show(result.Checks);
            CheckMessage = result.Message;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "{What} failed", what);
            CheckMessage = ServiceFailure.Words(ex, "Couldn't do this", "Nothing was changed. Try again, and restart the PC if it keeps failing.");
        }
    }

    /// <summary>The row's fix button: opens the tweak that fixes it, starts a cleanup scan, or opens Windows' display settings.</summary>
    public Task FixAsync(CheckRow row) => row.CanFix && fix is not null ? fix(row.View.Fix) : Task.CompletedTask;

    /// <summary>
    /// One of the row's other fix buttons in the detail pane, such as closing a big transfer's program in the game's
    /// profile.
    /// </summary>
    public Task FixAsync(CheckRow row, FixView other) =>
        row.MoreFixes.Contains(other) && fix is not null ? fix(other) : Task.CompletedTask;

    /// <summary>Shows a report, keeping the selected row when it is still listed, or the selected test.</summary>
    private void Show(PcChecksReport report)
    {
        var selected = SelectedCheck?.Key;
        var message = CheckMessage;
        var test = SelectedTest;
        Checks.Clear();
        foreach (var row in report.Checks.Select(view => new CheckRow(view)).OrderBy(row => row.Order))
            Checks.Add(row);
        _checked = true;
        _checkedAt = report.CheckedAt;
        if (test is null)
            SelectedCheck = Checks.FirstOrDefault(c => c.Key == selected) ?? Checks.FirstOrDefault();
        else
            SelectedTest = test;
        CheckMessage = message;
        foreach (var card in Tests)
            card.Show(report.Tests);
        ListTestsNotRun();
        Findings = Checks
            .Where(c => c.IsFound && !c.IsNote)
            .Select(c => new WorthALookItem(WorthALookKind.Finding, c.Title, c.Line, $"Open in {Page}", new PageTarget(Page, c.Key)))
            .ToList();
        OnPropertyChanged(nameof(HasChecked));
        OnPropertyChanged(nameof(IsWaiting));
        OnPropertyChanged(nameof(CheckedText));
        OnPropertyChanged(nameof(OkSummary));
    }

    /// <summary>Forgets the rows when the connection drops, so nothing old shows as current.</summary>
    public void Clear()
    {
        Checks.Clear();
        SelectedCheck = null;
        Findings = null;
        foreach (var card in Tests)
            card.Forget();
        TestsNotRun = [];
        _checked = false;
        Message = null;
        OnPropertyChanged(nameof(HasChecked));
        OnPropertyChanged(nameof(IsWaiting));
        OnPropertyChanged(nameof(CheckedText));
        OnPropertyChanged(nameof(OkSummary));
    }
}

/// <summary>One row on PC checks: one thing a check judged (a monitor, a drive, the power plan) and its state.</summary>
public sealed class CheckRow(CheckView view)
{
    public CheckView View { get; } = view;

    public string Key => View.Key;

    public string Title => View.Title;

    public string Line => View.Line;

    /// <summary>The check's own name, e.g. "Refresh rate", for the detail pane.</summary>
    public string CheckName => View.Name;

    public string Area => View.Area;

    public bool IsFound => View.State == CheckState.Found;

    /// <summary>A finding worth knowing but not fixing first, such as a second monitor on the motherboard.</summary>
    public bool IsNote => IsFound && View.Note;

    /// <summary>A finding that isn't a soft note: its state pill is orange.</summary>
    public bool IsFinding => IsFound && !View.Note;

    /// <summary>Every other row's state pill is plain.</summary>
    public bool HasPlainPill => !IsFinding;

    public bool IsDismissed => View.State == CheckState.Dismissed;

    /// <summary>The section the row is listed under.</summary>
    public string Section => View.State switch
    {
        CheckState.Found => PcChecksPageViewModel.FoundSection,
        CheckState.CantTell => PcChecksPageViewModel.CantTellSection,
        CheckState.Ok => PcChecksPageViewModel.OkSection,
        _ => PcChecksPageViewModel.DismissedSection,
    };

    /// <summary>The sections' order on the page: found, can't tell, OK, dismissed; a soft note after the real findings.</summary>
    internal int Order => View.State switch
    {
        CheckState.Found => View.Note ? 1 : 0,
        CheckState.CantTell => 2,
        CheckState.Ok => 3,
        _ => 4,
    };

    /// <summary>The row's state in words, for its pill.</summary>
    public string StateText => View.State switch
    {
        CheckState.Found => View.Note ? "Note" : "Found",
        CheckState.CantTell => "Can't tell",
        CheckState.Ok => "OK",
        _ => "On purpose",
    };

    public string WhatItRead => View.WhatItRead;

    /// <summary>What the finding can cost in games: what it affects, then the measured range when one was measured.</summary>
    public string CostText => View.Cost.Affects;

    public bool HasMeasuredCost => View.Cost.MeasuredRange is not null;

    public string MeasuredCost => View.Cost.MeasuredRange is { } range ? $"Measured: {range}" : "";

    /// <summary>Where the measured range comes from, as a link; empty when there is none.</summary>
    public IReadOnlyList<Elynt.Core.Tweaks.Source> CostSources => View.Cost.Source is { } source ? [source] : [];

    public string Evidence => View.Evidence;

    public IReadOnlyList<Elynt.Core.Tweaks.Source> Sources => View.Sources;

    /// <summary>How to fix it: each fix's words, in the order of their buttons.</summary>
    public string HowToFix => string.Join("\n\n", View.MoreFixes.Prepend(View.Fix).Select(f => f.HowTo));

    /// <summary>The fix's button ("Display settings", "Clean up", "Open in Gaming"), shown on a finding's row and in the detail pane.</summary>
    public string FixButton => View.Fix.Button ?? "";

    public bool CanFix => (IsFound || IsDismissed) && View.Fix.Button is not null;

    /// <summary>The fix button on the row itself: only a finding's, so the rows under Dismissed stay quiet.</summary>
    public bool ShowsFixOnRow => IsFound && CanFix;

    /// <summary>
    /// The other fixes with a button, beside <see cref="FixButton"/> in the detail pane: "Cap its uploads in VALORANT's
    /// profile", "Open the OneDrive cap". None for most checks.
    /// </summary>
    public IReadOnlyList<FixView> MoreFixes => IsFound || IsDismissed ? [.. View.MoreFixes.Where(f => f.Button is not null)] : [];

    public bool CanDismiss => IsFound;
}
