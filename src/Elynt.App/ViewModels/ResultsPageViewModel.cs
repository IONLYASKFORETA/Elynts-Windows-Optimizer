using System.Collections.ObjectModel;
using System.Globalization;
using Elynt.Core.Ipc;
using Elynt.Core.Measuring;
using Serilog;

namespace Elynt.App.ViewModels;

/// <summary>
/// The Results page: every game with play sessions, newest played first, the switch that measures every game, and the
/// selected game's report, which the detail pane shows: its last measured session's numbers, what limited it, its
/// frame times, its play sessions, its own switch and Clear.
/// </summary>
/// <param name="client">The current connection to the service, or null while disconnected.</param>
/// <param name="clock">Today, for "Today" and "Yesterday".</param>
public sealed class ResultsPageViewModel(Func<EnginePipeClient?> client, TimeProvider? clock = null) : ObservableObject
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private Task _loading = Task.CompletedTask;
    private bool _loaded;
    private bool _measureEveryGame = true;
    private ResultRow? _selectedGame;
    private GameReportView? _report;
    private string? _message;
    private string? _reportMessage;

    /// <summary>Every game with play sessions, newest played first.</summary>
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

    /// <summary>Reads the games with play sessions, keeping the selected game, and its report.</summary>
    public Task LoadAsync() => _loading.IsCompleted ? _loading = ReadAsync() : _loading;

    private async Task ReadAsync()
    {
        if (client() is not { } engine)
            return;
        try
        {
            var list = await engine.ListResultsAsync();
            var selected = SelectedGame?.GameId;
            Games.Clear();
            var today = Today();
            foreach (var game in list.Games)
                Games.Add(new ResultRow(game, today, _clock.LocalTimeZone));
            _measureEveryGame = list.MeasureEveryGame;
            _loaded = true;
            OnPropertyChanged(nameof(MeasureEveryGame));
            OnPropertyChanged(nameof(HasNoGames));
            OnPropertyChanged(nameof(HasGames));
            await SelectAsync(Games.FirstOrDefault(g => SameGame(g.GameId, selected)) ?? Games.FirstOrDefault());
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Loading the results failed");
            Message = $"Couldn't read the play sessions: {ex.Message}";
        }
    }

    /// <summary>Selects a game and reads its report for the detail pane.</summary>
    public async Task SelectAsync(ResultRow? row)
    {
        if (!Set(ref _selectedGame, row, nameof(SelectedGame)))
            return;
        OnPropertyChanged(nameof(HasGame));
        ReportMessage = null;
        await ShowReportAsync();
    }

    private async Task ShowReportAsync()
    {
        var row = SelectedGame;
        if (row is null || client() is not { } engine)
        {
            Report = null;
            OnPropertyChanged(nameof(MeasureThisGame));
            return;
        }
        try
        {
            var report = await engine.GetGameReportAsync(row.GameId);
            // Another game may have been selected meanwhile.
            if (SelectedGame != row)
                return;
            Report = GameReportView.Of(report, Today(), _clock.LocalTimeZone);
            OnPropertyChanged(nameof(MeasureThisGame));
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Loading the report of {Game} failed", row.Name);
            ReportMessage = $"Couldn't read {row.Name}'s play sessions: {ex.Message}";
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
            else if (Report is { } report && SameGame(report.GameId, gameId))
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
            Show($"Couldn't switch measuring: {ex.Message}");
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
            ReportMessage = $"Couldn't clear {row.Name}'s play sessions: {ex.Message}";
        }
    }

    private DateOnly Today() => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(_clock.GetUtcNow(), _clock.LocalTimeZone).DateTime);

    private static bool SameGame(string a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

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

    /// <summary>One game's row: its name, its last session's numbers or why it couldn't be measured, and when it was played.</summary>
    public sealed class ResultRow(GameResult game, DateOnly today, TimeZoneInfo zone)
    {
        public string GameId => game.GameId;

        public string Name => game.Name;

        public string Detail => game.Latest switch
        {
            { Failure: { } failure } => $"Couldn't measure the last session: {failure}",
            { Totals: { } totals } => $"{Fps(totals.AverageFps)} average · {Fps(totals.P1Fps)} 1% lows · {Length(TimeSpan.FromMinutes(totals.Minutes))} measured",
            _ => "The last session was too short to measure: the first 2 minutes are left out.",
        };

        /// <summary>When its last session started.</summary>
        public string When => ResultsPageViewModel.When(game.Latest.StartedAt, today, zone);

        public bool LastFailed => game.Latest.Failure is not null;

        public bool GpuBound => game.Latest.Totals?.GpuBound == true;
    }
}

/// <summary>
/// A game's report as the detail pane shows it: its last measured session's numbers, what limited it, its frame times
/// and its play sessions.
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

    public bool HasNumbers => Numbers.Count > 0;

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
        return new GameReportView(
            report.GameId,
            report.Name,
            report.Measured,
            report.MeasureEveryGame,
            Summary: count == 1 ? "1 play session" : $"{count} play sessions",
            LatestFailure: latest?.Failure,
            LastMeasuredWhen: measured is null
                ? null
                : $"{ResultsPageViewModel.When(measured.StartedAt, today, zone)} · {ResultsPageViewModel.Length(TimeSpan.FromMinutes(totals!.Minutes))} measured",
            Numbers: totals is null ? [] : NumbersOf(totals),
            Limit: totals is null ? null : LimitOf(totals),
            GpuBound: totals?.GpuBound == true,
            ChartPoints: points,
            ChartMedianY: medianY,
            ChartNote: chart is null
                ? "Frame times are kept for a game's last 10 play sessions."
                : $"Dashed line: {chart.MedianMs.ToString("0.0", CultureInfo.CurrentCulture)} ms ({ResultsPageViewModel.Fps(1000 / chart.MedianMs)}), the usual frame. Spikes are stutters.",
            Sessions: [.. report.Sessions.Select(s => SessionLine.Of(s, today, zone))]);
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
            { Totals: { } totals } => new(when, $"{length} · {ResultsPageViewModel.Fps(totals.AverageFps)} average, {ResultsPageViewModel.Fps(totals.P1Fps)} 1% lows", false),
            _ => new(when, $"{length} · Too short to measure", false),
        };
    }
}
