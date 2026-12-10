using System.Collections.ObjectModel;
using System.Globalization;
using Elynt.Core;
using Elynt.Core.Connection;
using Elynt.Core.Games;
using Elynt.Core.Ipc;
using Elynt.Core.Measuring;
using Serilog;

namespace Elynt.App.ViewModels;

/// <summary>
/// The Results page: every game with play sessions, newest played first, the switch that measures every game, and the
/// selected game's report, which the detail pane shows: its last measured session's numbers, what limited it, its
/// frame times, its last session's connection check, its play sessions, its own switch and Clear. While the page shows, it follows the game being played:
/// that game comes first, "Playing now", and its report leads with the live readout, for a second screen.
/// Above the games, This PC: boot time and the background load outside games, each with its before-and-after, whose
/// report the detail pane shows in place of a game's while it is selected.
/// Its By change tab lists each change and its verdict in each game, with the selected change in the detail pane and
/// "Undo this change". The same read gives each tweak its "On this PC" and Home its newest result.
/// </summary>
/// <param name="client">The current connection to the service, or null while disconnected.</param>
/// <param name="clock">Today, for "Today" and "Yesterday".</param>
/// <param name="undone">
/// Told when "Undo this change" undid a change, so the switches and the Undo history show it undone too.
/// </param>
/// <param name="testStarted">
/// Told when an on-off test started, which turns off a change the user had on, so the switches and the Undo history show it.
/// </param>
/// <param name="spotTest">The window's hotkey and sounds for the spot test; none for a page built without a window.</param>
public sealed class ResultsPageViewModel(
    Func<EnginePipeClient?> client, TimeProvider? clock = null, Func<CommandResult, Task>? undone = null, Func<Task>? testStarted = null,
    ISpotTestHotkey? spotTest = null)
    : ObservableObject
{
    /// <summary>The page's name in the sidebar.</summary>
    public const string Page = "Results";

    /// <summary>The tabs, by their place: By game first, as the page opens.</summary>
    public const int ByGameTab = 0;
    public const int ByChangeTab = 1;

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private int _selectedTab = ByGameTab;
    private ChangeRow? _selectedChange;
    private string? _changeMessage;
    private NewestResult? _newest;
    private string? _wanted;
    private Task _loading = Task.CompletedTask;
    private bool _loaded;
    private bool _measureEveryGame = true;
    private ResultRow? _selectedGame;
    private ThisPcRow? _selectedThisPc;
    private ThisPcReportView? _thisPcReport;
    private GameReportView? _report;
    private string? _message;
    private string? _reportMessage;
    private bool _active;
    private CancellationTokenSource? _following;
    private LiveView? _watched;
    private string? _shown;

    /// <summary>The selected game's spot test, in its report, and the hotkey while any game's test runs.</summary>
    public SpotTestViewModel Spot { get; } = new(client, spotTest ?? NoSpotTestHotkey.Instance, clock ?? TimeProvider.System);

    /// <summary>How often the page looks for a game starting, while it shows and no game is being played.</summary>
    public TimeSpan LookEvery { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Whether the page is showing. While it is, the page follows the game being played (its readout ends when the game
    /// closes, and the page reads its new play session then) and, with none, looks for one starting every few seconds.
    /// Nothing is read while the page is hidden.
    /// </summary>
    public bool Active
    {
        get => _active;
        set
        {
            if (!Set(ref _active, value))
                return;
            _following?.Cancel();
            _following = null;
            if (value)
            {
                _following = new CancellationTokenSource();
                _ = FollowAsync(_following.Token);
            }
            else
                Watched = null;
        }
    }

    /// <summary>The selected game's live readout, while it is the game being played; null otherwise.</summary>
    public LiveView? Live => _watched is { } live && SelectedGame is { } row && GameIds.Same(row.GameId, live.GameId) ? live : null;

    public bool HasLive => Live is not null;

    /// <summary>The newest live readout of the game being played, whichever game is selected.</summary>
    private LiveView? Watched
    {
        set
        {
            _watched = value;
            OnPropertyChanged(nameof(Live));
            OnPropertyChanged(nameof(HasLive));
        }
    }

    /// <summary>
    /// This PC, the first row: boot time and the background load outside games. A list of the one row, once the service
    /// has sent its report, so it draws as the games' rows do; selecting it shows its report in place of a game's.
    /// </summary>
    public ObservableCollection<ThisPcRow> ThisPcRows { get; } = [];

    /// <summary>This PC's row while it is selected, or null while a game is (or nothing is).</summary>
    public ThisPcRow? SelectedThisPc
    {
        get => _selectedThisPc;
        set
        {
            if (!Set(ref _selectedThisPc, value))
                return;
            OnPropertyChanged(nameof(HasThisPc));
            if (value is not null)
                _ = SelectAsync(null);
        }
    }

    /// <summary>This PC is selected, so the detail pane shows its report.</summary>
    public bool HasThisPc => SelectedThisPc is not null;

    /// <summary>This PC's report, as last read.</summary>
    public ThisPcReportView? ThisPcReport
    {
        get => _thisPcReport;
        private set => Set(ref _thisPcReport, value);
    }

    /// <summary>Every game with play sessions, the one being played first, then newest played first.</summary>
    public ObservableCollection<ResultRow> Games { get; } = [];

    /// <summary>No game has a play session yet, so the page says how one is made.</summary>
    public bool HasNoGames => _loaded && Games.Count == 0;

    public bool HasGames => Games.Count > 0;

    /// <summary>The game whose report the detail pane shows.</summary>
    public ResultRow? SelectedGame
    {
        get => _selectedGame;
        set => _ = SelectAsync(value);
    }

    public bool HasGame => SelectedGame is not null;

    /// <summary>The selected game's report, once the service has sent it.</summary>
    public GameReportView? Report
    {
        get => _report;
        private set => Set(ref _report, value);
    }

    /// <summary>"Measure every game I play": off, no game is measured, whatever its own switch says.</summary>
    public bool MeasureEveryGame
    {
        get => _measureEveryGame;
        set
        {
            if (Set(ref _measureEveryGame, value) && _loaded)
                _ = SetMeasuringAsync(null, value);
        }
    }

    /// <summary>The selected game's own switch.</summary>
    public bool MeasureThisGame
    {
        get => Report?.Measured ?? false;
        set
        {
            if (Report is { } report && report.Measured != value)
            {
                Report = report with { Measured = value };
                OnPropertyChanged();
                _ = SetMeasuringAsync(report.GameId, value);
            }
        }
    }

    /// <summary>The service's answer to the every-game switch, on the page.</summary>
    public string? Message
    {
        get => _message;
        private set => Set(ref _message, value);
    }

    /// <summary>The service's answer to the game's own switch or Clear, in the detail pane.</summary>
    public string? ReportMessage
    {
        get => _reportMessage;
        private set => Set(ref _reportMessage, value);
    }

    /// <summary>The tab showing: <see cref="ByGameTab"/> or <see cref="ByChangeTab"/>. It decides what the detail pane shows.</summary>
    public int SelectedTab
    {
        get => _selectedTab;
        set
        {
            if (Set(ref _selectedTab, value))
                OnPropertyChanged(nameof(ShowsByChange));
        }
    }

    /// <summary>The By change tab is showing, so the detail pane shows the selected change rather than a game's report.</summary>
    public bool ShowsByChange => SelectedTab == ByChangeTab;

    /// <summary>
    /// Every change a before-and-after compared, the newest made first, each with its verdict in each game. Raises a
    /// change of itself when it is read again, for the tweaks' "On this PC".
    /// </summary>
    public ObservableCollection<ChangeRow> Changes { get; } = [];

    public bool HasChanges => Changes.Count > 0;

    /// <summary>No change has a before-and-after yet, so the tab says how one comes about.</summary>
    public bool HasNoChanges => _loaded && Changes.Count == 0;

    /// <summary>The change the detail pane shows on the By change tab.</summary>
    public ChangeRow? SelectedChange
    {
        get => _selectedChange;
        set
        {
            if (!Set(ref _selectedChange, value))
                return;
            ChangeMessage = null;
            OnPropertyChanged(nameof(HasChange));
        }
    }

    public bool HasChange => SelectedChange is not null;

    /// <summary>The service's answer to "Undo this change", in the detail pane.</summary>
    public string? ChangeMessage
    {
        get => _changeMessage;
        private set => Set(ref _changeMessage, value);
    }

    /// <summary>The newest settled verdict for Home's card, or null while no game has one.</summary>
    public NewestResult? Newest
    {
        get => _newest;
        private set => Set(ref _newest, value);
    }

    /// <summary>
    /// Shows a game's report on the By game tab, e.g. one a tray note or Home's card opens. A game the page doesn't list
    /// yet is selected once it is read.
    /// </summary>
    public void Select(string gameId)
    {
        SelectedTab = ByGameTab;
        _wanted = gameId;
        if (Games.FirstOrDefault(g => GameIds.Same(g.GameId, gameId)) is { } row)
        {
            _wanted = null;
            SelectedGame = row;
        }
    }

    /// <summary>
    /// Reads the games with play sessions, keeping the selected game, and its report. A game that has started since the
    /// last read is selected instead, so a page left open shows it live.
    /// </summary>
    public Task LoadAsync() => _loading.IsCompleted ? _loading = ReadAsync(always: true) : _loading;

    /// <summary>Reads the games again, but shows them again only when a game has started, closed or gained a session.</summary>
    private Task LookAgainAsync() => _loading.IsCompleted ? _loading = ReadAsync(always: false) : _loading;

    private async Task ReadAsync(bool always)
    {
        if (client() is not { } engine)
            return;
        try
        {
            var list = await engine.ListResultsAsync();
            Spot.Follow(list.SpotTest);
            var shape = $"{list.MeasureEveryGame};{string.Join(";", list.Games.Select(g => $"{g.GameId}|{g.Sessions}|{g.Latest?.Id}|{g.Playing}"))}";
            if (!always && shape == _shown)
                return;
            _shown = shape;
            ShowChanges(await engine.ListResultsByChangeAsync());
            ShowThisPc(await engine.GetThisPcReportAsync());
            Newest = NewestResult.Of(list);
            var selected = SelectedGame?.GameId;
            var wasPlaying = Games.Where(g => g.Playing).Select(g => g.GameId).ToList();
            Games.Clear();
            var today = Today(_clock);
            foreach (var game in list.Games)
                Games.Add(new ResultRow(game, today, _clock.LocalTimeZone));
            _measureEveryGame = list.MeasureEveryGame;
            _loaded = true;
            OnPropertyChanged(nameof(MeasureEveryGame));
            OnPropertyChanged(nameof(HasNoGames));
            OnPropertyChanged(nameof(HasGames));
            var started = Games.FirstOrDefault(g => g.Playing && !wasPlaying.Any(id => GameIds.Same(g.GameId, id)));
            var wanted = _wanted is { } id ? Games.FirstOrDefault(g => GameIds.Same(g.GameId, id)) : null;
            _wanted = null;
            // This PC stays selected, unless a game was asked for or has started.
            if ((wanted ?? started) is { } asked)
                await SelectAsync(asked);
            else if (SelectedThisPc is null)
                await SelectAsync(Games.FirstOrDefault(g => GameIds.Same(g.GameId, selected)) ?? Games.FirstOrDefault());
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Loading the results failed");
            Message = ServiceFailure.Read(ex, "Couldn't read the play sessions");
        }
    }

    /// <summary>Shows This PC's report as read, in its row (added once, then kept, so a selection stays) and for the detail pane.</summary>
    private void ShowThisPc(ThisPcReport report)
    {
        var view = ThisPcReportView.Of(report, Today(_clock), _clock.LocalTimeZone);
        ThisPcReport = view;
        if (ThisPcRows.Count == 0)
            ThisPcRows.Add(new ThisPcRow());
        ThisPcRows[0].Show(view);
    }

    /// <summary>Shows the changes as read, keeping the selected one, or selecting the first.</summary>
    private void ShowChanges(IReadOnlyList<ChangeResult> changes)
    {
        var selected = SelectedChange?.ChangeId;
        var message = ChangeMessage;
        var today = Today(_clock);
        Changes.Clear();
        foreach (var change in changes)
            Changes.Add(new ChangeRow(change, today, _clock.LocalTimeZone));
        SelectedChange = Changes.FirstOrDefault(c => c.ChangeId == selected) ?? Changes.FirstOrDefault();
        if (SelectedChange?.ChangeId == selected)
            ChangeMessage = message;
        OnPropertyChanged(nameof(Changes));
        OnPropertyChanged(nameof(HasChanges));
        OnPropertyChanged(nameof(HasNoChanges));
    }

    /// <summary>
    /// "Undo this change": undoes the selected change from the Undo history, exactly as its Undo button there does, and
    /// reads the results again. Its verdict stays listed: it is what the change did while it was in place.
    /// </summary>
    public async Task UndoChangeAsync()
    {
        if (SelectedChange is not { CanUndo: true } row || client() is not { } engine)
            return;
        try
        {
            var result = await engine.UndoChangeAsync(row.ChangeId);
            Log.Information("Undo change {Change} ({Tweak}) from Results: {Succeeded} {Message}", row.ChangeId, row.TweakId, result.Succeeded, result.Message);
            if (result.Succeeded && undone is not null)
                await undone(result);
            // A read already running may have started before the undo.
            await _loading;
            await LoadAsync();
            ChangeMessage = result.Message;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Undoing {Change} from Results failed", row.Name);
            ChangeMessage = ServiceFailure.Words(ex, "Couldn't undo it", "The app can't tell whether it was undone: the Undo history shows where it stands.");
        }
    }

    /// <summary>
    /// "Run an on-off test…" on the By change tab, once the window has asked: starts one of the change in that game's
    /// profile, and says what was done under the change.
    /// </summary>
    public async Task RunOnOffTestAsync(ChangeVerdictView game)
    {
        if (await StartOnOffTestAsync(game) is { } message)
            ChangeMessage = message;
    }

    /// <summary>
    /// "Run an on-off test…" beside a change with no before-and-after in a game's report, once the window has asked:
    /// starts one of the change in that game's profile, and says what was done under the report.
    /// </summary>
    public async Task RunOnOffTestAsync(ChangeWithoutBeforeLine change)
    {
        if (change is { CanTestOnOff: true, ExePath: { } exe } && await StartOnOffTestAsync(exe, change.TweakId) is { } message)
            ReportMessage = message;
    }

    /// <summary>
    /// Starts an on-off test of the change in the game's profile, as the By change tab and a tweak's "On this PC" offer
    /// it, and reads the results again. Returns the service's answer, or null when there was nothing to ask.
    /// </summary>
    public Task<string?> StartOnOffTestAsync(ChangeVerdictView game) => game is { CanTestOnOff: true, ExePath: { } exe }
        ? StartOnOffTestAsync(exe, game.TweakId)
        : Task.FromResult<string?>(null);

    private async Task<string?> StartOnOffTestAsync(string exe, string tweakId)
    {
        if (client() is not { } engine)
            return null;
        try
        {
            var result = await engine.StartOnOffTestAsync(exe, tweakId);
            Log.Information("On-off test of {Tweak} in {Game}: {Succeeded} {Message}", tweakId, exe, result.Succeeded, result.Message);
            if (result.Succeeded && testStarted is not null)
                await testStarted();
            // A read already running may have started before the test.
            await _loading;
            await LoadAsync();
            return result.Message;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Starting an on-off test of {Tweak} in {Game} failed", tweakId, exe);
            return ServiceFailure.Words(ex, "Couldn't start the on-off test",
                "The app can't tell whether anything was changed: the game's profile and the Undo history show where things stand.");
        }
    }

    /// <summary>Selects a game, in place of This PC, and reads its report for the detail pane.</summary>
    public async Task SelectAsync(ResultRow? row)
    {
        if (row is not null)
            SelectedThisPc = null;
        if (!Set(ref _selectedGame, row, nameof(SelectedGame)))
            return;
        OnPropertyChanged(nameof(HasGame));
        OnPropertyChanged(nameof(Live));
        OnPropertyChanged(nameof(HasLive));
        ReportMessage = null;
        await ShowReportAsync();
    }

    /// <summary>
    /// Follows the game being played while the page shows: its live readout until it closes, then its new play session.
    /// With no game being played, it looks for one starting every <see cref="LookEvery"/>.
    /// </summary>
    private async Task FollowAsync(CancellationToken stop)
    {
        try
        {
            await LoadAsync();
            while (!stop.IsCancellationRequested)
            {
                if (Games.FirstOrDefault(g => g.Playing) is { } playing && client() is { } engine)
                {
                    var closed = await WatchAsync(engine, playing, stop);
                    // The game's new play session is kept by the time its readout ends.
                    await LoadAsync();
                    if (closed)
                        continue;
                }
                await Task.Delay(LookEvery, _clock, stop);
                await LookAgainAsync();
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Following the game being played failed");
        }
    }

    /// <summary>Shows the game's live readout until it closes. False when the readout stopped for another reason.</summary>
    private async Task<bool> WatchAsync(EnginePipeClient engine, ResultRow playing, CancellationToken stop)
    {
        Watched = LiveView.Waiting(playing.GameId);
        try
        {
            var end = await engine.WatchLiveAsync(playing.GameId, new Readouts(readout => Watched = LiveView.Of(readout)), stop);
            return end.Succeeded;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !stop.IsCancellationRequested)
        {
            Log.Warning(ex, "The live readout of {Game} stopped", playing.Name);
            return false;
        }
        finally
        {
            Watched = null;
        }
    }

    /// <summary>Shows each readout as it arrives, in order, on the thread reading them (the window's).</summary>
    private sealed class Readouts(Action<LiveReadout> show) : IProgress<LiveReadout>
    {
        public void Report(LiveReadout value) => show(value);
    }

    private async Task ShowReportAsync()
    {
        var row = SelectedGame;
        if (row is null || client() is not { } engine)
        {
            Report = null;
            Spot.Show(null, null);
            OnPropertyChanged(nameof(MeasureThisGame));
            return;
        }
        try
        {
            var report = await engine.GetGameReportAsync(row.GameId);
            // Another game may have been selected meanwhile.
            if (SelectedGame != row)
                return;
            Report = GameReportView.Of(report, Today(_clock), _clock.LocalTimeZone);
            Spot.Show(report.GameId, report.SpotTest);
            OnPropertyChanged(nameof(MeasureThisGame));
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Loading the report of {Game} failed", row.Name);
            ReportMessage = ServiceFailure.Read(ex, $"Couldn't read {row.Name}'s play sessions");
        }
    }

    private async Task SetMeasuringAsync(string? gameId, bool on)
    {
        void Show(string message)
        {
            if (gameId is null)
                Message = message;
            else
                ReportMessage = message;
        }

        // The switch goes back to what the service still has.
        void PutBack()
        {
            if (gameId is null)
            {
                _measureEveryGame = !on;
                OnPropertyChanged(nameof(MeasureEveryGame));
            }
            else if (Report is { } report && GameIds.Same(report.GameId, gameId))
            {
                Report = report with { Measured = !on };
                OnPropertyChanged(nameof(MeasureThisGame));
            }
        }

        if (client() is not { } engine)
        {
            Show("Not connected to the service, so measuring wasn't changed.");
            PutBack();
            return;
        }
        try
        {
            var result = await engine.SetMeasuringAsync(gameId, on);
            Show(result.Message);
            if (!result.Succeeded)
                PutBack();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Couldn't switch measuring");
            Show(ServiceFailure.Words(ex, "Couldn't switch measuring", "Measuring wasn't changed. Try again, and restart the PC if it keeps failing."));
            PutBack();
        }
        if (gameId is null && Report is not null)
            await ShowReportAsync();
    }

    /// <summary>Deletes every play session of the selected game. The window asks first: it can't be undone.</summary>
    public async Task ClearAsync()
    {
        if (SelectedGame is not { } row || client() is not { } engine)
            return;
        try
        {
            var result = await engine.ClearSessionsAsync(row.GameId);
            await LoadAsync();
            // The game leaves the list, so the answer shows on the page.
            Message = result.Message;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Clearing the play sessions of {Game} failed", row.Name);
            // The list as the service has it, however far the clear got. The game may have left it, so the words show on the page.
            await LoadAsync();
            Message = ServiceFailure.Words(ex, $"Couldn't clear {row.Name}'s play sessions",
                "The app can't tell whether any were cleared: the list shows the games whose play sessions are still kept.");
        }
    }

    /// <summary>Today in the clock's local time, which "Today" and "Yesterday" are worked out from.</summary>
    internal static DateOnly Today(TimeProvider clock) => DateOnly.FromDateTime(clock.GetLocalNow().DateTime);

    /// <summary>When a session started: "Today, 19:00", "Yesterday, 19:00" or "Fri 20 Nov, 19:00", in local time.</summary>
    internal static string When(DateTimeOffset at, DateOnly today, TimeZoneInfo zone)
    {
        var local = TimeZoneInfo.ConvertTime(at, zone).DateTime;
        var day = DateOnly.FromDateTime(local);
        var time = local.ToString("t", CultureInfo.CurrentCulture);
        return day == today ? $"Today, {time}"
            : day == today.AddDays(-1) ? $"Yesterday, {time}"
            : $"{local.ToString("ddd d MMM", CultureInfo.CurrentCulture)}, {time}";
    }

    /// <summary>How long a play lasted: "47 min" or "1 h 12 min".</summary>
    internal static string Length(TimeSpan length) =>
        length.TotalMinutes < 60 ? $"{Math.Max(1, (int)length.TotalMinutes)} min" : $"{(int)length.TotalHours} h {length.Minutes} min";

    internal static string Fps(double fps) => $"{fps.ToString("0", CultureInfo.CurrentCulture)} fps";

    /// <summary>"today", "yesterday" or "on 3 Nov", in local time.</summary>
    internal static string On(DateTimeOffset at, DateOnly today, TimeZoneInfo zone)
    {
        var day = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, zone).DateTime);
        return day == today ? "today"
            : day == today.AddDays(-1) ? "yesterday"
            : $"on {day.ToString("d MMM", CultureInfo.CurrentCulture)}";
    }

    /// <summary>"Game update to 2.31.0.0 on 3 Nov: earlier play sessions aren't compared".</summary>
    internal static string Restarted(StartedAgain update, DateOnly today, TimeZoneInfo zone) =>
        $"{update.What} {On(update.At, today, zone)}: earlier play sessions aren't compared";

    /// <summary>
    /// One game's row: its name, its newest verdict and why (or its last session's numbers, or why it couldn't be
    /// measured), and when it was played.
    /// </summary>
    public sealed class ResultRow(GameResult game, DateOnly today, TimeZoneInfo zone)
    {
        public string GameId => game.GameId;

        public string Name => game.Name;

        /// <summary>The newest verdict's pill, or "Started again after an update", or null with no before-and-after.</summary>
        public VerdictPill? Pill { get; } = game.Newest is { } newest ? VerdictPill.Of(newest.Verdict)
            : game.StartedAgain is not null ? VerdictPill.StartedAgain
            : null;

        public bool HasPill => Pill is not null;

        public string Detail => game switch
        {
            { Newest: { } newest } => newest.Reason,
            { StartedAgain: { } update } => Restarted(update, today, zone),
            _ => game.Latest switch
            {
                null => "Its first play session: the numbers show here once you close the game.",
                { Failure: { } failure } => $"Couldn't measure the last session: {failure}",
                { Totals: { } totals } => $"{Fps(totals.AverageFps)} average · {Fps(totals.P1Fps)} 1% lows · {Length(TimeSpan.FromMinutes(totals.Minutes))} measured",
                _ => "The last session was too short to measure: the first 2 minutes are left out.",
            },
        };

        /// <summary>The last session's pings, "Ping 1 ms router · 9 ms ISP · 28 ms server", or null without a connection check.</summary>
        public string? Ping { get; } = ConnectionView.PingLine(game.Latest?.Connection);

        public bool HasPing => Ping is not null;

        /// <summary>When its last session started, or nothing while its first is still being played.</summary>
        public string When => game.Latest is { } latest ? ResultsPageViewModel.When(latest.StartedAt, today, zone) : "";

        public bool LastFailed => game.Latest?.Failure is not null;

        /// <summary>The game is running and measured now: the row says "Playing now" in place of when it was last played.</summary>
        public bool Playing => game.Playing;

        public bool NotPlaying => !Playing;

        /// <summary>The last session was GPU-bound. Shown only on a row without a verdict, whose pill says enough.</summary>
        public bool GpuBound => !HasPill && game.Latest?.Totals?.GpuBound == true;
    }

    /// <summary>
    /// One change on the By change tab: its name, where it lives and its verdict in each game; selected, the detail pane
    /// shows each game's result and "Undo this change".
    /// </summary>
    public sealed class ChangeRow(ChangeResult change, DateOnly today, TimeZoneInfo zone)
    {
        public Guid ChangeId => change.ChangeId;

        /// <summary>What it changed: the tweak whose detail pane shows this result under "On this PC".</summary>
        public string TweakId => change.TweakId;

        public string Name => change.Name;

        /// <summary>Its page, and its group there: "Gaming · Graphics driver".</summary>
        public string Where => change.Where;

        /// <summary>Its verdict in each game, the newest played first, each offering an on-off test there when it can run one.</summary>
        public IReadOnlyList<ChangeVerdictView> Games { get; } = [.. change.Games.Select(g => ChangeVerdictView.Of(g, today, zone) with
        {
            TweakId = change.TweakId,
            ChangeName = change.Name,
            ExePath = g.ExePath,
            CanTestOnOff = change.CanTestOnOff && g.ExePath is not null,
        })];

        /// <summary>It is still in place, so "Undo this change" can undo it.</summary>
        public bool CanUndo => change.CanUndo;

        public bool CantUndo => !CanUndo;
    }
}

/// <summary>
/// A change's verdict in one game, as the By change detail and a tweak's "On this PC" show it: the game's verdict pill,
/// how many other changes share it, why, and the range bars for average FPS and 1% lows once it is settled.
/// </summary>
/// <param name="With">"with 1 other change", or empty for a change made on its own.</param>
/// <param name="Detail">Why, over how many play sessions, and that it can't say which change did it when others share it.</param>
public sealed record ChangeVerdictView(string GameId, string Game, VerdictPill Pill, string With, string Detail, IReadOnlyList<RangeBar> Ranges)
{
    /// <summary>The change, which an on-off test here would switch.</summary>
    public string TweakId { get; init; } = "";

    /// <summary>What the change is called, for the question asked before an on-off test.</summary>
    public string ChangeName { get; init; } = "";

    /// <summary>The .exe the game last ran as, whose profile would run an on-off test.</summary>
    public string? ExePath { get; init; }

    /// <summary>The change is instant, so the game's profile can switch it on and off in an on-off test.</summary>
    public bool CanTestOnOff { get; init; }

    /// <summary>The button under a tweak's "On this PC", which names the game.</summary>
    public string RunOnOffTestIn => $"Run an on-off test in {Game}…";

    public bool HasWith => With.Length > 0;

    public bool HasRanges => Ranges.Count > 0;

    public static ChangeVerdictView Of(ChangeInGame game, DateOnly today, TimeZoneInfo zone)
    {
        var comparison = game.Comparison;
        var others = game.OtherChanges == 1 ? "1 other change" : $"{game.OtherChanges} other changes";
        var with = game.OtherChanges == 0 ? "" : $"with {others}";
        var settled = comparison.Verdict != Verdict.NotEnoughPlay;
        var sessions = comparison.Before.Sessions + comparison.After.Sessions;
        var detail = settled ? $"{comparison.Reason}, over {sessions} play sessions." : $"{comparison.Reason}.";
        if (settled && game.OtherChanges > 0)
            detail += $" Made together with {others}, so this can't say which one did it.";
        if (game.StartedAgain is { } update)
        {
            // Play since the update isn't compared with play before it, so the verdict is history.
            var was = VerdictPill.Of(comparison.Verdict).Text.ToLower(CultureInfo.CurrentCulture);
            return new(game.GameId, game.Game, VerdictPill.StartedAgain, with,
                $"{ResultsPageViewModel.Restarted(update, today, zone)}. Before it, {was}: {char.ToLower(detail[0], CultureInfo.CurrentCulture)}{detail[1..]}", []);
        }
        return new(game.GameId, game.Game, VerdictPill.Of(comparison.Verdict), with, detail,
            settled ? [.. RangeBar.For(comparison).Where(bar => bar.Label is RangeBar.AverageFps or RangeBar.P1Fps)] : []);
    }
}

/// <summary>
/// A game's report as the detail pane shows it: its last measured session's numbers, what limited it, its frame times,
/// its last session's connection check and its play sessions.
/// </summary>
public sealed record GameReportView(
    string GameId,
    string Name,
    bool Measured,
    bool MeasureEveryGame,
    string Summary,
    string? LatestFailure,
    string? LastMeasuredWhen,
    IReadOnlyList<Readout> Numbers,
    string? Limit,
    bool GpuBound,
    string? ChartPoints,
    double ChartMedianY,
    string ChartNote,
    IReadOnlyList<SessionLine> Sessions)
{
    /// <summary>The chart's size in its own units; the pane stretches it to its width.</summary>
    public const double ChartWidth = 300;
    public const double ChartHeight = 80;

    /// <summary>The newest verdict's pill, or "Started again after an update", or null with nothing to compare yet.</summary>
    public VerdictPill? Pill { get; init; }

    /// <summary>Why: the verdict's reason, the update that started it again, or how a before-and-after comes about.</summary>
    public string? VerdictReason { get; init; }

    /// <summary>The changes the newest before-and-after compares, each named: "Game Mode, Low Latency Mode: On (undone)".</summary>
    public string? ChangesCompared { get; init; }

    /// <summary>Range bars for average FPS, 1% lows, stutters and input lag, once both sides have compared minutes.</summary>
    public IReadOnlyList<RangeBar> Ranges { get; init; } = [];

    /// <summary>What the bars show, which minutes are compared and the normal spread a difference must clear.</summary>
    public string? RangeNote { get; init; }

    /// <summary>"14 play sessions compared from before the change, 9 from after."</summary>
    public string? SessionsCompared { get; init; }

    /// <summary>The newest session's connection check, or null when it had none (an offline game).</summary>
    public ConnectionView? Connection { get; init; }

    public bool HasConnection => Connection is not null;

    /// <summary>
    /// What else used the connection in the newest session, the busiest first: "Microsoft OneDrive uploaded 1.2 GB during
    /// this match". Empty when nothing else moved 10 MB or more.
    /// </summary>
    public IReadOnlyList<string> Transfers { get; init; } = [];

    public bool HasTransfers => Transfers.Count > 0;

    /// <summary>
    /// Beside a "Worse" verdict: a clock that fell after the changes, and the temperature that rose with it, as a sign the
    /// PC was throttling. Null otherwise.
    /// </summary>
    public string? Throttling { get; init; }

    public bool HasThrottling => Throttling is not null;

    /// <summary>The last measured session's temperatures and clocks: "NVIDIA GeForce RTX 3080 temperature", "79 °C typical, 74 to 81 °C".</summary>
    public IReadOnlyList<Readout> Sensors { get; init; } = [];

    public bool HasSensors => Sensors.Count > 0;

    /// <summary>The game's on-off tests: the running one first, then those that ended, the newest first.</summary>
    public IReadOnlyList<OnOffTestLine> OnOffTests { get; init; } = [];

    /// <summary>
    /// Changes on in the newest play session with no before-and-after (on since before the game was first measured, or
    /// made with an update), each offering an on-off test when it is instant.
    /// </summary>
    public IReadOnlyList<ChangeWithoutBeforeLine> WithoutBefore { get; init; } = [];

    public bool HasWithoutBefore => WithoutBefore.Count > 0;

    /// <summary>The instant ones among <see cref="WithoutBefore"/>, each a row with "Run an on-off test…".</summary>
    public IReadOnlyList<ChangeWithoutBeforeLine> OnOffTestable => [.. WithoutBefore.Where(c => c.CanTestOnOff)];

    /// <summary>"Also on: Turn off Enhance pointer precision, …": the rest, which no on-off test can switch; null with none.</summary>
    public string? AlsoWithoutBefore => WithoutBefore.Where(c => !c.CanTestOnOff).Select(c => c.Name).ToList() is { Count: > 0 } names
        ? $"Also on: {string.Join(", ", names)}. A game's profile can't switch these on and off with each play session, so an on-off test can't check them."
        : null;

    public bool HasAlsoWithoutBefore => AlsoWithoutBefore is not null;

    public bool HasOnOffTests => OnOffTests.Count > 0;

    public bool HasPill => Pill is not null;

    public bool HasVerdictReason => VerdictReason is not null;

    public bool HasComparison => ChangesCompared is not null;

    public bool HasRanges => Ranges.Count > 0;

    public bool HasNumbers => Numbers.Count > 0;

    /// <summary>The last measured session's own numbers, shown while there are no range bars in their place.</summary>
    public bool ShowLastSession => HasNumbers && !HasRanges;

    public bool HasChart => ChartPoints is not null;

    public bool HasFailure => LatestFailure is not null;

    /// <summary>Measuring is off for every game, so the game's own switch has no effect until that is back on.</summary>
    public bool EveryGameOff => !MeasureEveryGame;

    public static GameReportView Of(GameReport report, DateOnly today, TimeZoneInfo zone)
    {
        var count = report.Sessions.Count;
        var latest = report.Sessions.FirstOrDefault();
        var measured = report.LastMeasured is { } detail ? report.Sessions.FirstOrDefault(s => s.Id == detail.SessionId) : null;
        var totals = measured?.Totals;
        var chart = report.LastMeasured?.FrameTimes;
        var (points, medianY) = chart is null ? (null, 0d) : Draw(chart);
        var newest = report.Newest;
        return new GameReportView(
            report.GameId,
            report.Name,
            report.Measured,
            report.MeasureEveryGame,
            Summary: count switch
            {
                0 => "Its first play session is being measured now.",
                1 => "1 play session",
                _ => $"{count} play sessions",
            },
            LatestFailure: latest?.Failure,
            LastMeasuredWhen: measured is null
                ? null
                : $"{ResultsPageViewModel.When(measured.StartedAt, today, zone)} · {ResultsPageViewModel.Length(TimeSpan.FromMinutes(totals!.Minutes))} measured",
            Numbers: totals is null ? [] : NumbersOf(totals),
            Limit: totals is null ? null : LimitOf(totals),
            GpuBound: totals?.GpuBound == true || newest?.GpuBound == true,
            ChartPoints: points,
            ChartMedianY: medianY,
            ChartNote: chart is null
                ? "Frame times are kept for a game's last 10 play sessions."
                : $"Dashed line: {chart.MedianMs.ToString("0.0", CultureInfo.CurrentCulture)} ms ({ResultsPageViewModel.Fps(1000 / chart.MedianMs)}), the usual frame. Spikes are stutters.",
            Sessions: [.. report.Sessions.Select(s => SessionLine.Of(s, today, zone))])
        {
            Pill = newest is not null ? VerdictPill.Of(newest.Verdict) : report.StartedAgain is not null ? VerdictPill.StartedAgain : null,
            VerdictReason = newest?.Reason
                ?? (report.StartedAgain is { } update ? ResultsPageViewModel.Restarted(update, today, zone) + "." : null)
                ?? (count == 0 ? null : "Nothing to compare yet: no change was made between this game's play sessions. Make a change, keep playing as usual, and its before-and-after shows here."),
            ChangesCompared = newest is null ? null : string.Join(", ", newest.Changes.Select(c => c.Undone ? $"{c.Name} (undone)" : c.Name)),
            Ranges = newest is null ? [] : RangeBar.For(newest),
            RangeNote = newest is null ? null : RangeNoteOf(newest),
            SessionsCompared = newest is null ? null
                : $"{newest.Before.Sessions} play session{(newest.Before.Sessions == 1 ? "" : "s")} compared from before {Subject(newest)}, {newest.After.Sessions} from after.",
            Connection = ConnectionView.Of(latest?.Connection),
            Transfers = [.. (latest?.Transfers ?? []).Select(t => $"{t.Moved} during this match")],
            Throttling = newest?.Throttling,
            Sensors = [.. (report.LastMeasured?.Sensors ?? []).Select(SensorOf)],
            OnOffTests = [.. report.OnOffTests.Select(OnOffTestLine.Of)],
            WithoutBefore = [.. report.WithoutBefore.Select(c => new ChangeWithoutBeforeLine(c.TweakId, c.Name, report.Name, report.ExePath,
                c.CanTestOnOff && report.ExePath is not null))],
        };
    }

    /// <summary>One temperature or clock over the last measured session: "79 °C", or "79 °C typical, 74 to 81 °C".</summary>
    private static Readout SensorOf(SensorRange sensor)
    {
        string Value(double value) => $"{value.ToString("#,0", CultureInfo.CurrentCulture)} {sensor.Unit}";
        return new(sensor.Name, sensor.Lowest == sensor.Highest
            ? Value(sensor.Typical)
            : $"{Value(sensor.Typical)} typical, {sensor.Lowest.ToString("#,0", CultureInfo.CurrentCulture)} to {Value(sensor.Highest)}");
    }

    private static string Subject(Comparison comparison) => comparison.Changes.Count == 1 ? "the change" : "the changes";

    /// <summary>What the bars show, which minutes are compared, and the spread a difference must clear to count.</summary>
    private static string? RangeNoteOf(Comparison comparison)
    {
        if (comparison is not { AverageFps.NoiseFloor: { } fps, P1Fps.NoiseFloor: { } lows })
            return null;
        string Spread(double floor) => $"{floor.ToString("0.#", CultureInfo.CurrentCulture)} fps";
        return "Bars show the likely range. Only minutes with the same game build, present mode, frame generation, frame cap and GPU-bound state are compared. " +
            (comparison.SpreadMeasured
                ? $"A difference counts once its whole range is past the normal spread on this PC: {Spread(fps)} for average FPS and {Spread(lows)} for 1% lows."
                : $"A difference counts once its whole range is past the normal spread: {Spread(fps)} for average FPS and {Spread(lows)} for 1% lows, the usual 3% and 5% until there's enough play before {Subject(comparison)} to measure it on this PC.");
    }

    private static IReadOnlyList<Readout> NumbersOf(SessionTotals totals) =>
    [
        new("Average FPS", ResultsPageViewModel.Fps(totals.AverageFps)),
        new("1% lows", ResultsPageViewModel.Fps(totals.P1Fps)),
        new("0.1% lows", ResultsPageViewModel.Fps(totals.P01Fps)),
        new("Stutters", $"{totals.StuttersPerMinute.ToString("0.#", CultureInfo.CurrentCulture)} a minute"),
        new("Input lag", totals.InputLagMs is { } lag ? $"{lag.ToString("0", CultureInfo.CurrentCulture)} ms (est.)" : "No clicks measured"),
    ];

    private static string LimitOf(SessionTotals totals) => totals.GpuBoundShare switch
    {
        null => "The capture couldn't tell how busy the graphics card was.",
        var share => $"The graphics card was the limit {(share.Value * 100).ToString("0", CultureInfo.CurrentCulture)}% of the time.",
    };

    /// <summary>The frame times as chart points, slowest frame at the top, and the height of the usual frame.</summary>
    private static (string Points, double MedianY) Draw(FrameTimeChart chart)
    {
        var top = Math.Max(chart.SlowestMs.DefaultIfEmpty(0).Max(), chart.MedianMs * 2);
        double Y(double ms) => ChartHeight - ms / top * (ChartHeight - 4);
        var step = chart.SlowestMs.Count > 1 ? ChartWidth / (chart.SlowestMs.Count - 1) : 0;
        var points = string.Join(" ", chart.SlowestMs.Select((ms, i) =>
            string.Create(CultureInfo.InvariantCulture, $"{i * step:0.##},{Y(ms):0.##}")));
        return (points, Math.Round(Y(chart.MedianMs), 2));
    }
}

/// <summary>
/// A change on in a game's newest play session with no before-and-after, as its report lists it: its name and, for an
/// instant change, "Run an on-off test…" in the game's profile.
/// </summary>
/// <param name="Game">The game's name, for the question asked before an on-off test.</param>
/// <param name="ExePath">The .exe the game last ran as, whose profile would run the test.</param>
/// <param name="CanTestOnOff">The change is instant, so the game's profile can switch it on and off by session.</param>
public sealed record ChangeWithoutBeforeLine(string TweakId, string Name, string Game, string? ExePath, bool CanTestOnOff)
{
    /// <summary>The button's name for a screen reader, which names the change.</summary>
    public string RunOnOffTestOf => $"Run an on-off test of {Name}…";
}

/// <summary>
/// An on-off test as the profile editor and a game's report show it: the change under test, how far along it is and,
/// once it has ended, its verdict, with the change off as "before" and on as "after".
/// </summary>
/// <param name="Progress">"5 of about 15 play sessions so far" while it runs; once it has ended, how many it took.</param>
/// <param name="Sides">"On in 2, off in 3": the play sessions that count on each side.</param>
/// <param name="Fraction">How far along it is, 0 to 1, for its meter.</param>
public sealed record OnOffTestLine(string Title, string Progress, string Sides, double Fraction, bool Running)
{
    /// <summary>An ended test's verdict pill; null while it runs.</summary>
    public VerdictPill? Pill { get; init; }

    /// <summary>Why, once it has ended.</summary>
    public string? Reason { get; init; }

    public bool HasPill => Pill is not null;

    public static OnOffTestLine Of(OnOffTestView test)
    {
        var sides = $"On in {test.On.Sessions}, off in {test.Off.Sessions}";
        if (test.Running || test.Result is not { } result)
        {
            var progress = test.Sessions == 0
                ? $"No play sessions yet: it needs about {test.AboutSessions}"
                : $"{test.Sessions} of about {test.AboutSessions} play sessions so far";
            return new($"Testing: {test.Name}", progress, sides,
                test.AboutSessions == 0 ? 0 : Math.Min(1, (double)test.Sessions / test.AboutSessions), Running: true);
        }
        var settled = result.Verdict != Verdict.NotEnoughPlay;
        return new($"Tested on and off: {test.Name}", $"Ended after {test.Sessions} play session{(test.Sessions == 1 ? "" : "s")}", sides, 1, Running: false)
        {
            Pill = settled ? VerdictPill.Of(result.Verdict) : new VerdictPill(PillLook.Dim, "No verdict", null),
            Reason = settled ? $"{result.Reason}, with it on compared with off." : $"{result.Reason}.",
        };
    }
}

/// <summary>
/// The live readout at the top of the report of the game being played: FPS and frame time over the last second, and
/// the connection check so far, from the service, for a second screen. Nothing is drawn over the game.
/// </summary>
/// <param name="Fps">"236", or null until the first second of play has passed.</param>
/// <param name="FrameTime">"4.2 ms", the average frame time over that second.</param>
/// <param name="Slowest">"Slowest frame in that second: 14 ms."</param>
public sealed record LiveView(string GameId, string? Fps, string? FrameTime, string? Slowest)
{
    public bool HasFrames => Fps is not null;

    public bool Waits => !HasFrames;

    /// <summary>The connection check so far, or null until the game's server is found (or in an offline game).</summary>
    public ConnectionView? Connection { get; init; }

    public bool HasConnection => Connection is not null;

    /// <summary>
    /// The other programs moving a lot over the connection now, the busiest first: "Steam: 12 MB/s down". Empty while
    /// none is.
    /// </summary>
    public IReadOnlyList<string> Transfers { get; init; } = [];

    public bool HasTransfers => Transfers.Count > 0;

    /// <summary>The game is being played, with no readout yet.</summary>
    public static LiveView Waiting(string gameId) => new(gameId, null, null, null);

    public static LiveView Of(LiveReadout readout) => (readout.Frames is { } frames
        ? new(readout.GameId,
            frames.Fps.ToString("0", CultureInfo.CurrentCulture),
            $"{frames.FrameTimeMs.ToString("0.0", CultureInfo.CurrentCulture)} ms",
            $"Slowest frame in that second: {frames.SlowestMs.ToString("0.#", CultureInfo.CurrentCulture)} ms.")
        : Waiting(readout.GameId)) with
        {
            Connection = ConnectionView.Of(readout.Connection),
            Transfers = [.. readout.Transfers.Select(Moving)],
        };

    /// <summary>"Steam: 12 MB/s down", or both ways, the faster first, when it moves a lot each way.</summary>
    private static string Moving(ProgramRate program)
    {
        var ways = new[] { (Rate: program.SentBytesPerSecond, Word: "up"), (Rate: program.ReceivedBytesPerSecond, Word: "down") }
            .Where(way => way.Rate >= ConnectionUse.LiveFrom)
            .OrderByDescending(way => way.Rate)
            .Select(way => $"{ConnectionUse.Rate(way.Rate)} {way.Word}");
        return $"{program.Name}: {string.Join(", ", ways)}";
    }
}

/// <summary>
/// A connection check as the window shows it: the median ping to the router, the ISP and the game's server (or Valve's
/// relay) side by side, then the far end's jitter and loss and where a problem is, in plain words. A server that
/// doesn't answer ping says so, never "100% loss", with the fall-back that stands in for it.
/// </summary>
/// <param name="Targets">Each place pinged and its median ping: "ROUTER", "1 ms".</param>
/// <param name="Summary">"Jitter 3 ms · loss 0%. Steady all the way to the server: nothing on this PC needs fixing."</param>
/// <param name="Footnote">What stands in for a server that doesn't answer ping, or that the server is Valve's relay; null otherwise.</param>
public sealed record ConnectionView(IReadOnlyList<Readout> Targets, string Summary, string? Footnote)
{
    public bool HasFootnote => Footnote is not null;

    /// <summary>How the numbers are measured, with jitter named in full, under the summary.</summary>
    public string Note => "Median ping over each one's last 100 pings, one a second. Jitter is the 95th-percentile ping minus the lowest. " +
        "The app only pings: it never sends anything to the game's own ports.";

    public static ConnectionView? Of(ConnectionCheck? check)
    {
        if (check is null)
            return null;
        var far = check.Server.Numbers ?? check.LastRouter?.Numbers;
        var numbers = check switch
        {
            { Downstream: { } timing } => $"Downstream jitter {Ms(timing.JitterMs)} · {timing.Stalls} stall{(timing.Stalls == 1 ? "" : "s")}. ",
            _ when far is not null => $"Jitter {Ms(far.JitterMs)} · loss {far.LossPercent.ToString("0.#", CultureInfo.CurrentCulture)}%. ",
            _ => "",
        };
        return new ConnectionView(
            [new("ROUTER", Value(check.Router)), new("ISP", Value(check.Isp)), new(check.Relay ? "VALVE RELAY" : "GAME SERVER", ServerValue(check))],
            numbers + check.Diagnosis,
            FootnoteOf(check));
    }

    /// <summary>"Ping 1 ms router · 9 ms ISP · 28 ms server", from the places that answered; null with none.</summary>
    public static string? PingLine(ConnectionCheck? check)
    {
        if (check is null)
            return null;
        var far = check.Relay ? "relay" : "server";
        var parts = new[] { (check.Router, "router"), (check.Isp, "ISP") }
            .Where(p => p.Item1.Numbers is not null)
            .Select(p => $"{Ms(p.Item1.Numbers!.MedianMs)} {p.Item2}")
            .Append(check switch
            {
                { Server.Numbers: { } numbers } => $"{Ms(numbers.MedianMs)} {far}",
                { LastRouter.Numbers: { } numbers } => $"{Ms(numbers.MedianMs)}* {far}",
                { Server.Silent: true } => $"{far} doesn't answer ping",
                _ => null,
            })
            .OfType<string>()
            .ToList();
        return parts.Count == 0 ? null : $"Ping {string.Join(" · ", parts)}";
    }

    private static string Value(PingTarget target) => target switch
    {
        { Numbers: { } numbers } => Ms(numbers.MedianMs),
        { Silent: true } => "Doesn't answer ping",
        { Address: null } => "Not found",
        _ => "Waiting",
    };

    /// <summary>The server's ping, or the last router's in its place with a star.</summary>
    private static string ServerValue(ConnectionCheck check) => check switch
    {
        { Server.Silent: true, LastRouter.Numbers: { } numbers } => $"{Ms(numbers.MedianMs)}*",
        _ => Value(check.Server),
    };

    private static string? FootnoteOf(ConnectionCheck check)
    {
        var who = check.Relay ? "Valve's relay" : "The server";
        return check switch
        {
            { Server.Silent: true, LastRouter.Numbers: not null } => $"*{who} doesn't answer ping, so this is the last router before it.",
            { Server.Silent: true, Downstream: not null } =>
                $"{who} doesn't answer ping, and nor does any router before it past your ISP, so jitter and stalls are timed from the gaps between the game's own incoming packets. A stall is a gap of a quarter of a second or more; loss can't be counted this way.",
            { Server.Silent: true } => $"{who} doesn't answer ping.",
            { Relay: true } => "This game plays through Valve's relays, which hide the game server, so this measures the nearest relay.",
            _ => null,
        };
    }

    /// <summary>"28 ms", or "&lt;1 ms" for a router on a cable.</summary>
    private static string Ms(double ms) => ms < 0.5 ? "<1 ms" : $"{ms.ToString("0", CultureInfo.CurrentCulture)} ms";
}

/// <summary>A number of the last measured session: "Average FPS", "221 fps".</summary>
public sealed record Readout(string Label, string Value);

/// <summary>One play session in the report: when, how long, and its average FPS or why it couldn't be measured.</summary>
public sealed record SessionLine(string When, string Text, bool Failed)
{
    public static SessionLine Of(SessionView session, DateOnly today, TimeZoneInfo zone)
    {
        var when = ResultsPageViewModel.When(session.StartedAt, today, zone);
        var length = ResultsPageViewModel.Length(session.EndedAt - session.StartedAt);
        return session switch
        {
            { Failure: { } failure } => new(when, $"{length} · Couldn't measure this session: {failure}", true),
            { Totals: { } totals, Marks.Count: > 0 } => new(when,
                $"{length} · {ResultsPageViewModel.Fps(totals.AverageFps)} average, {ResultsPageViewModel.Fps(totals.P1Fps)} 1% lows · " +
                $"Left out of before-and-after: {string.Join("; ", session.Marks)}", false),
            { Totals: { } totals } => new(when, $"{length} · {ResultsPageViewModel.Fps(totals.AverageFps)} average, {ResultsPageViewModel.Fps(totals.P1Fps)} 1% lows", false),
            _ => new(when, $"{length} · Too short to measure", false),
        };
    }
}

/// <summary>How a verdict pill looks: Theme.xaml's VerdictPill style reads it.</summary>
public enum PillLook
{
    /// <summary>The accent wave's outline.</summary>
    Better,

    /// <summary>Orange, as for a risk.</summary>
    Worse,

    Plain,

    /// <summary>A plain pill with dim text.</summary>
    Dim,
}

/// <summary>
/// A verdict as its pill shows it: "Better" in the accent wave's outline with an up arrow, "Worse" orange with a down
/// arrow, "No clear difference" plain and "Not enough play yet" dim. Green stays for the connection dot.
/// </summary>
/// <param name="Arrow">A Segoe Fluent Icons arrow, or null for none.</param>
public sealed record VerdictPill(PillLook Look, string Text, string? Arrow)
{
    private const string Up = "\uE74A";
    private const string Down = "\uE74B";

    /// <summary>A game whose comparison an update started again, before it has a new verdict.</summary>
    public static VerdictPill StartedAgain { get; } = new(PillLook.Dim, "Started again after an update", null);

    public bool HasArrow => Arrow is not null;

    public static VerdictPill Of(Verdict verdict) => verdict switch
    {
        Verdict.Better => new(PillLook.Better, VerdictWords.Of(verdict), Up),
        Verdict.Worse => new(PillLook.Worse, VerdictWords.Of(verdict), Down),
        Verdict.NoClearDifference => new(PillLook.Plain, VerdictWords.Of(verdict), null),
        _ => new(PillLook.Dim, VerdictWords.Of(verdict), null),
    };
}

/// <summary>
/// One measure's range bar: the likely range before (grey) and after (the accent wave) on one scale, in a track
/// <see cref="Track"/> units wide, and "218 → 221 fps" beside it.
/// </summary>
public sealed record RangeBar(string Label, string Values, double BeforeLeft, double BeforeWidth, double AfterLeft, double AfterWidth)
{
    /// <summary>The track's width.</summary>
    public const double Track = 80;

    /// <summary>A range narrower than this is drawn this wide, as a dot, so it still shows.</summary>
    public const double Smallest = 6;

    /// <summary>The labels of the two measures that decide a verdict.</summary>
    public const string AverageFps = "Average FPS";
    public const string P1Fps = "1% lows";

    public static IReadOnlyList<RangeBar> For(Comparison comparison)
    {
        static string Number(double value, string format) => value.ToString(format, CultureInfo.CurrentCulture);
        var bars = new List<RangeBar>();
        void Add(string label, MeasureRange? range, string format, string unit)
        {
            if (range is not null)
                bars.Add(Of(label, $"{Number(range.Before, format)} → {Number(range.After, format)} {unit}", range));
        }
        Add(AverageFps, comparison.AverageFps, "0", "fps");
        Add(P1Fps, comparison.P1Fps, "0", "fps");
        Add("Stutters", comparison.Stutters, "0.#", "a minute");
        Add("Input lag", comparison.InputLagMs, "0", "ms (est.)");
        return bars;
    }

    /// <summary>Both ranges on one scale, with a quarter of their span spare at each end.</summary>
    internal static RangeBar Of(string label, string values, MeasureRange range)
    {
        var low = Math.Min(range.BeforeLow, range.AfterLow);
        var high = Math.Max(range.BeforeHigh, range.AfterHigh);
        var spare = Math.Max(Math.Max((high - low) / 4, Math.Abs(high) / 50), 0.5);
        var (start, end) = (low - spare, high + spare);
        (double Left, double Width) Place(double from, double to)
        {
            var left = (from - start) / (end - start) * Track;
            var width = (to - from) / (end - start) * Track;
            if (width >= Smallest)
                return (left, width);
            var middle = Math.Clamp(left + width / 2, Smallest / 2, Track - Smallest / 2);
            return (middle - Smallest / 2, Smallest);
        }
        var before = Place(range.BeforeLow, range.BeforeHigh);
        var after = Place(range.AfterLow, range.AfterHigh);
        return new RangeBar(label, values, Math.Round(before.Left, 2), Math.Round(before.Width, 2), Math.Round(after.Left, 2), Math.Round(after.Width, 2));
    }
}
