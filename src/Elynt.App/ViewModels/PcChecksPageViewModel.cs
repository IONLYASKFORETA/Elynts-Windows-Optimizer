using System.Collections.ObjectModel;
using System.Globalization;
using Elynt.Core.Checks;
using Elynt.Core.Ipc;
using Serilog;

namespace Elynt.App.ViewModels;

/// <summary>
/// The PC checks page: the tests the user starts (once there are any), then every check's rows under FOUND, CAN'T
/// TELL, OK (folded) and DISMISSED, and the selected row in the detail pane with its fix and "This is on purpose".
/// The window reads the monitors itself and sends them with each run, because the service can't see the desktop.
/// </summary>
/// <param name="client">The current connection to the service, or null while disconnected.</param>
/// <param name="displays">The monitors on this desktop.</param>
/// <param name="fix">Carries out a finding's fix: opens its tweak, starts a cleanup scan, or opens Windows' display settings.</param>
public sealed class PcChecksPageViewModel(Func<EnginePipeClient?> client, IDisplays displays, Func<FixView, Task>? fix = null) : ObservableObject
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
    private IReadOnlyList<WorthALookItem>? _findings;
    private string? _message;
    private string? _checkMessage;

    /// <summary>Every check's rows, in the page's order: found, can't tell, OK, then dismissed. The page groups them by <see cref="CheckRow.Section"/>.</summary>
    public ObservableCollection<CheckRow> Checks { get; } = [];

    /// <summary>
    /// The tests the user starts (a stress test, a latency test). None yet: a later test adds its card here, and the
    /// section shows once there is one.
    /// </summary>
    public ObservableCollection<CheckTestCard> Tests { get; } = [];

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

    /// <summary>The row the detail pane shows.</summary>
    public CheckRow? SelectedCheck
    {
        get => _selectedCheck;
        set
        {
            if (!Set(ref _selectedCheck, value))
                return;
            CheckMessage = null;
            OnPropertyChanged(nameof(HasCheck));
        }
    }

    public bool HasCheck => SelectedCheck is not null;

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
    /// Runs every check: when the window connects, and after a monitor, graphics or driver change. A run asked for
    /// while one is going runs once more after it, so the last change is always the one shown.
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
                Message = $"Couldn't run the PC checks: {ex.Message}";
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

    /// <summary>Selects a row by its key, e.g. a finding opened from Home. A key the page doesn't list leaves the selection.</summary>
    public void Select(string key)
    {
        if (Checks.FirstOrDefault(c => c.Key == key) is { } row)
            SelectedCheck = row;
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
            CheckMessage = $"Couldn't do this, so nothing was changed: {ex.Message}";
        }
    }

    /// <summary>The row's fix button: opens the tweak that fixes it, starts a cleanup scan, or opens Windows' display settings.</summary>
    public Task FixAsync(CheckRow row) => row.CanFix && fix is not null ? fix(row.View.Fix) : Task.CompletedTask;

    /// <summary>Shows a report, keeping the selected row when it is still listed.</summary>
    private void Show(PcChecksReport report)
    {
        var selected = SelectedCheck?.Key;
        var message = CheckMessage;
        Checks.Clear();
        foreach (var row in report.Checks.Select(view => new CheckRow(view)).OrderBy(row => row.Order))
            Checks.Add(row);
        _checked = true;
        _checkedAt = report.CheckedAt;
        SelectedCheck = Checks.FirstOrDefault(c => c.Key == selected) ?? Checks.FirstOrDefault();
        CheckMessage = message;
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

    public string HowToFix => View.Fix.HowTo;

    /// <summary>The fix's button ("Display settings", "Clean up", "Open in Gaming"), shown on a finding's row and in the detail pane.</summary>
    public string FixButton => View.Fix.Button ?? "";

    public bool CanFix => (IsFound || IsDismissed) && View.Fix.Button is not null;

    /// <summary>The fix button on the row itself: only a finding's, so the rows under Dismissed stay quiet.</summary>
    public bool ShowsFixOnRow => IsFound && CanFix;

    public bool CanDismiss => IsFound;
}

/// <summary>
/// A test the user starts from PC checks (a later ticket's stress or latency test): its name, one line on what it
/// shows, and the button that starts it.
/// </summary>
public sealed record CheckTestCard(string Name, string Line, string Button, Func<Task> Start);
