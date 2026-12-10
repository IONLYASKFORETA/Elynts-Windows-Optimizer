using System.Collections.ObjectModel;
using System.Globalization;
using Elynt.Core;
using Elynt.Core.Ipc;
using Elynt.Core.Measuring;
using Serilog;

namespace Elynt.App.ViewModels;

/// <summary>
/// The spot test in a game's report on Results: "Start a spot test…" and the change to try, then the test's runs, what
/// to do next and, once every run is done, its verdict. The hotkey listens while a test runs, whichever game the
/// report shows, and each press asks the service to time the next run, over its long-job connection, with a sound as
/// the run starts and ends. Nothing is drawn over the game.
/// </summary>
/// <param name="client">The current connection to the service, or null while disconnected.</param>
/// <param name="hotkey">The window's hotkey and sounds.</param>
/// <param name="clock">Today, for "Today" and "Yesterday".</param>
public sealed class SpotTestViewModel(Func<EnginePipeClient?> client, ISpotTestHotkey hotkey, TimeProvider clock) : ObservableObject
{
    private string? _gameId;
    private SpotTest? _shown;
    private SpotTestView? _test;
    private SpotTest? _running;
    private bool _listening;
    private bool _picking;
    private SpotChangeRow? _selectedChange;
    private string? _message;
    private string? _timing;
    private string? _hotkeyProblem;
    private Task _run = Task.CompletedTask;
    private CancellationTokenSource? _runStop;

    /// <summary>The hotkey, as the panel names it: "Ctrl+Shift+F9".</summary>
    public string Keys => hotkey.Keys;

    /// <summary>The shown game's spot test: the one running, or the last one whose runs were all done. Null with none.</summary>
    public SpotTestView? Test
    {
        get => _test;
        private set
        {
            if (!Set(ref _test, value))
                return;
            OnPropertyChanged(nameof(HasTest));
            OnPropertyChanged(nameof(TestRunning));
        }
    }

    public bool HasTest => Test is not null;

    /// <summary>The shown game's test is running, so the panel shows the hotkey and End.</summary>
    public bool TestRunning => Test?.Running == true;

    /// <summary>"Start a spot test…" shows: a game is shown, no test runs anywhere, and no change is being picked.</summary>
    public bool CanStart => _gameId is not null && _running is null && !Picking;

    /// <summary>
    /// "A spot test of 'Game Mode' in VALORANT is running. …", in another game's report while one runs, in place of
    /// "Start a spot test…"; null otherwise.
    /// </summary>
    public string? RunningElsewhere => _gameId is not null && !Picking && _running is { } running && !SameGame(running.GameId, _gameId)
        ? $"A spot test of '{running.Change}' in {running.Game} is running. End it there to start one here."
        : null;

    public bool HasRunningElsewhere => RunningElsewhere is not null;

    /// <summary>The changes are listed to pick one from, after "Start a spot test…".</summary>
    public bool Picking
    {
        get => _picking;
        private set
        {
            if (!Set(ref _picking, value))
                return;
            OnPropertyChanged(nameof(CanStart));
            OnPropertyChanged(nameof(RunningElsewhere));
            OnPropertyChanged(nameof(HasRunningElsewhere));
        }
    }

    /// <summary>The changes a spot test can try in the shown game: instant ones first, then those that need a restart.</summary>
    public ObservableCollection<SpotChangeRow> Changes { get; } = [];

    /// <summary>The change to try.</summary>
    public SpotChangeRow? SelectedChange
    {
        get => _selectedChange;
        set => Set(ref _selectedChange, value);
    }

    /// <summary>The service's answer to the last start, run, "Run again" or End.</summary>
    public string? Message
    {
        get => _message;
        private set => Set(ref _message, value);
    }

    /// <summary>"Run 3 of 7 is timing: …" while a run's minute counts; null otherwise.</summary>
    public string? Timing
    {
        get => _timing;
        private set
        {
            if (Set(ref _timing, value))
                OnPropertyChanged(nameof(IsTiming));
        }
    }

    public bool IsTiming => Timing is not null;

    /// <summary>Why the hotkey isn't listened for while a test runs, or null when it is.</summary>
    public string? HotkeyProblem
    {
        get => _hotkeyProblem;
        private set
        {
            if (Set(ref _hotkeyProblem, value))
                OnPropertyChanged(nameof(HasHotkeyProblem));
        }
    }

    public bool HasHotkeyProblem => HotkeyProblem is not null;

    /// <summary>The run a press started, until its answer has been shown.</summary>
    internal Task CurrentRun => _run;

    /// <summary>Shows a game's spot test, as its report read it, or no game.</summary>
    public void Show(string? gameId, SpotTest? test)
    {
        if (!SameGame(gameId, _gameId))
        {
            Picking = false;
            Changes.Clear();
            Message = null;
        }
        _gameId = gameId;
        _shown = gameId is null ? null : test;
        Changed();
    }

    /// <summary>
    /// The account's running spot test, as the service last said, or null: the hotkey listens while there is one, from
    /// whichever page, and stops once it ends.
    /// </summary>
    public void Follow(SpotTest? running)
    {
        _running = running is { Running: true } ? running : null;
        if (_running is not null && !_listening)
        {
            _listening = hotkey.Listen(() => _ = PressAsync());
            HotkeyProblem = _listening ? null
                : $"Windows wouldn't give the app {Keys}, most likely because another program uses it, so the hotkey can't start the " +
                  "runs. Close that program and open this report again, or end the test.";
        }
        else if (_running is null)
        {
            if (_listening)
                hotkey.StopListening();
            _listening = false;
            HotkeyProblem = null;
        }
        Changed();
    }

    /// <summary>"Start a spot test…": lists the changes the shown game's test can try, to pick one.</summary>
    public async Task PickAsync()
    {
        if (_gameId is not { } gameId || client() is not { } engine)
            return;
        try
        {
            var changes = await engine.ListSpotTestChangesAsync(gameId);
            Changes.Clear();
            foreach (var change in changes)
                Changes.Add(new SpotChangeRow(change));
            SelectedChange = Changes.FirstOrDefault();
            if (Changes.Count == 0)
            {
                Message = "No change can be tried here: every one a spot test could try is in this game's profile, was set by Windows " +
                          "or another program, or needs a restart and is on already.";
                return;
            }
            Message = null;
            Picking = true;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Listing the spot test's changes for {Game} failed", gameId);
            Message = ServiceFailure.Read(ex, "Couldn't list the changes to try");
        }
    }

    /// <summary>Closes the list of changes without starting anything.</summary>
    public void CancelPick() => Picking = false;

    /// <summary>Starts a spot test of the picked change in the shown game, and listens for the hotkey.</summary>
    public async Task StartAsync()
    {
        if (_gameId is not { } gameId || SelectedChange is not { } change || client() is not { } engine)
            return;
        try
        {
            var result = await engine.StartSpotTestAsync(gameId, change.TweakId);
            Log.Information("Spot test of {Tweak} in {Game}: {Succeeded} {Message}", change.TweakId, gameId, result.Succeeded, result.Message);
            Message = result.Message;
            if (!result.Succeeded)
                return;
            Picking = false;
            Took(result.Test);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Starting a spot test of {Tweak} in {Game} failed", change.TweakId, gameId);
            // Only a change that is on now is switched before the test is saved: switched off for the runs with it off.
            Message = ServiceFailure.Words(ex, "Couldn't start the spot test", change.OnNow
                ? "The app can't tell whether the change was switched off for the test: its own page shows whether it's on now."
                : "Nothing was changed. Try again, and restart the PC if it keeps failing.");
        }
    }

    /// <summary>
    /// A press of the hotkey: asks the service to time the next run. A press while a run's minute counts changes nothing.
    /// </summary>
    public Task PressAsync() => _run.IsCompleted ? _run = RunAsync() : _run;

    private async Task RunAsync()
    {
        if (client() is not { } engine)
        {
            hotkey.Play(SpotSound.NotCounted);
            Message = "Not connected to the service, so the run wasn't timed. Nothing was measured.";
            return;
        }
        using var stop = new CancellationTokenSource();
        _runStop = stop;
        try
        {
            var result = await engine.RunSpotTestAsync(new Told(Heard), stop.Token);
            Log.Information("Spot test run: {Succeeded} {Message}", result.Succeeded, result.Message);
            if (!result.Succeeded)
                hotkey.Play(SpotSound.NotCounted);
            Message = result.Message;
            Took(result.Test);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            // Ended with End, which says so.
        }
        catch (Exception ex)
        {
            Log.Error(ex, "A spot test run failed");
            hotkey.Play(SpotSound.NotCounted);
            Message = ServiceFailure.Words(ex, "Couldn't time the run",
                "It wasn't counted, and the app can't tell whether the change was switched for it: its own page shows whether it's " +
                "on now. Press the hotkey in the game to try again.");
        }
        finally
        {
            _runStop = null;
            Timing = null;
        }
    }

    /// <summary>The service's word as a run starts and ends: the sounds the player hears in the game.</summary>
    private void Heard(SpotRunProgress run)
    {
        if (run.Ended)
        {
            hotkey.Play(SpotSound.RunEnded);
            Timing = null;
            return;
        }
        hotkey.Play(SpotSound.RunStarted);
        var which = run.WarmUp ? "The warm-up run" : $"Run {run.Run} of {run.Runs}";
        Timing = $"{which} is timing: stay in your spot until the sound at its end, in {Engine.SpotRunLength.TotalSeconds:0} seconds.";
    }

    /// <summary>"Run again" on a flagged run: its next press runs it again, and its new numbers take its place.</summary>
    public async Task RunAgainAsync(SpotRunLine run)
    {
        if (_gameId is not { } gameId || client() is not { } engine)
            return;
        try
        {
            var result = await engine.RunSpotTestAgainAsync(gameId, run.Number);
            Message = result.Message;
            if (result.Succeeded)
                Took(result.Test);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Running run {Run} of the spot test in {Game} again failed", run.Number, gameId);
            Message = ServiceFailure.Words(ex, $"Couldn't set run {run.Number} to run again",
                "The app can't tell whether the change was switched for it: its own page shows whether it's on now. Press Run again " +
                "to try once more.");
        }
    }

    /// <summary>Ends the running spot test now; an instant change goes back off. A run that is timing stops uncounted.</summary>
    public async Task EndAsync()
    {
        if (client() is not { } engine)
            return;
        try
        {
            if (_runStop is { } running)
                await running.CancelAsync();
            var result = await engine.EndSpotTestAsync();
            Log.Information("Ended the spot test: {Succeeded} {Message}", result.Succeeded, result.Message);
            Message = result.Message;
            if (result.Succeeded || result.Test is null)
                Took(result.Test);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Ending the spot test failed");
            Message = ServiceFailure.Words(ex, "Couldn't end the spot test",
                "The app can't tell whether the change went back as you had it: its own page shows whether it's on now. Press " +
                "\"End the spot test\" to try once more.");
        }
    }

    /// <summary>A test as a command's answer left it: shown if it is the shown game's, and followed for the hotkey.</summary>
    private void Took(SpotTest? test)
    {
        if (test is null)
        {
            Follow(null);
            return;
        }
        if (test.Running)
            Follow(test);
        else if (_running?.Id == test.Id)
            Follow(null);
        if (SameGame(test.GameId, _gameId))
            Show(_gameId, test.Running || test.Result is not null ? test : null);
    }

    /// <summary>Shows the shown game's test afresh, and what depends on the test running anywhere.</summary>
    private void Changed()
    {
        // A flagged run can run again while no other test runs.
        Test = _shown is { } test ? SpotTestView.Of(test, Today(), clock.LocalTimeZone, _running is null || _running.Id == test.Id) : null;
        OnPropertyChanged(nameof(CanStart));
        OnPropertyChanged(nameof(RunningElsewhere));
        OnPropertyChanged(nameof(HasRunningElsewhere));
    }

    private DateOnly Today() => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(clock.GetUtcNow(), clock.LocalTimeZone).DateTime);

    private static bool SameGame(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>Hands each word from the service on as it arrives, on the thread reading them (the window's).</summary>
    private sealed class Told(Action<SpotRunProgress> heard) : IProgress<SpotRunProgress>
    {
        public void Report(SpotRunProgress value) => heard(value);
    }
}

/// <summary>A change a spot test can try, in the list to pick from: its name, where it lives and how the test goes.</summary>
public sealed class SpotChangeRow(SpotTestChange change)
{
    public string TweakId => change.TweakId;

    public string Name => change.Name;

    /// <summary>Its page, and its group there: "Gaming · Network".</summary>
    public string Where => change.Where;

    public bool NeedsRestart => change.NeedsRestart;

    /// <summary>On now, so the test switches it off for the runs with it off.</summary>
    public bool OnNow => change.OnNow;

    public string How => HowOf(NeedsRestart, change.OnNow);

    /// <summary>How a test of a change goes, by whether it needs a restart and, for an instant one, whether it is on now.</summary>
    public static string HowOf(bool needsRestart, bool onNow) => needsRestart
        ? "Needs a restart: three runs, then you switch it on and restart the PC, then three more."
        : onNow
            ? "Instant, and on now: the app switches it off for the runs with it off, and back on after."
            : "Instant: the app switches it between runs and puts it back off after.";
}

/// <summary>
/// A spot test as the report shows it: the change, its runs, what to do next while it runs, and once every run is done
/// its verdict pill, why, and range bars for average FPS and 1% lows with the change off and on.
/// </summary>
/// <param name="Status">"Started Today, 19:00 · 3 of 7 runs done", or "Finished Yesterday, 21:14".</param>
/// <param name="Next">What to do next, while it runs: "Next: run 4 of 7, with the change off. Press the hotkey…".</param>
/// <param name="MakeTheChange">Next is the user's change and a restart, so it shows as a warning to read first.</param>
public sealed record SpotTestView(string Change, string How, string Status, bool Running, IReadOnlyList<SpotRunLine> Runs, string? Next, bool MakeTheChange)
{
    /// <summary>The verdict, once every run is done; null before.</summary>
    public VerdictPill? Pill { get; init; }

    /// <summary>"Average FPS up, 1% lows up, over 3 runs with the change off and 3 with it on."</summary>
    public string? Reason { get; init; }

    public IReadOnlyList<RangeBar> Ranges { get; init; } = [];

    /// <summary>What the bars show, and the spread a difference must clear to count.</summary>
    public string? RangeNote { get; init; }

    public bool HasResult => Pill is not null;

    public bool HasRanges => Ranges.Count > 0;

    public bool HasNext => Next is not null;

    /// <summary>Next is an ordinary step: press the hotkey for the next run.</summary>
    public bool PlainNext => HasNext && !MakeTheChange;

    /// <param name="runAgain">No other test is running, so a flagged run can run again.</param>
    public static SpotTestView Of(SpotTest test, DateOnly today, TimeZoneInfo zone, bool runAgain)
    {
        var done = test.Runs.Count(r => r.Done);
        var status = test.Running || test.EndedAt is not { } ended
            ? $"Started {ResultsPageViewModel.When(test.StartedAt, today, zone)} · {done} of {test.Runs.Count} runs done"
            : $"Finished {ResultsPageViewModel.When(ended, today, zone)}";
        var view = new SpotTestView(test.Change, SpotChangeRow.HowOf(test.NeedsRestart, test.WasOn), status, test.Running,
            [.. test.Runs.Select(r => SpotRunLine.Of(r, test.Again, runAgain))], test.Next, test.MakeTheChange);
        if (test.Result is not { } result)
            return view;
        var settled = result.Verdict != Verdict.NotEnoughPlay;
        return view with
        {
            Pill = VerdictPill.Of(result.Verdict),
            Reason = settled
                ? $"{result.Reason}, over {result.OffRuns} runs with the change off and {result.OnRuns} with it on."
                : $"{result.Reason}.",
            Ranges = RangesOf(result),
            RangeNote = RangeNoteOf(result),
        };
    }

    private static IReadOnlyList<RangeBar> RangesOf(SpotComparison result)
    {
        var bars = new List<RangeBar>();
        void Add(string label, MeasureRange? range)
        {
            if (range is not null)
                bars.Add(RangeBar.Of(label, $"{Whole(range.Before)} → {Whole(range.After)} fps", range));
        }
        Add(RangeBar.AverageFps, result.AverageFps);
        Add(RangeBar.P1Fps, result.P1Fps);
        return bars;
    }

    private static string? RangeNoteOf(SpotComparison result)
    {
        if (result is not { AverageFps.NoiseFloor: { } fps, P1Fps.NoiseFloor: { } lows })
            return null;
        string Spread(double floor) => $"{floor.ToString("0.#", CultureInfo.CurrentCulture)} fps";
        return "Bars show each way's slowest to fastest run, and the numbers its middle one. A difference counts once even the " +
               $"closest runs each way are further apart than the usual spread between runs: {Spread(fps)} for average FPS and " +
               $"{Spread(lows)} for 1% lows, 3% and 5% of the runs with it off. Flagged runs are left out.";
    }

    internal static string Whole(double value) => value.ToString("0", CultureInfo.CurrentCulture);
}

/// <summary>
/// One run of a spot test: "Run 2", with the change off or on, and its numbers, or that it isn't run yet. A run far off
/// the others with the change the same way is flagged, left out of the result, and can run again.
/// </summary>
/// <param name="Name">"Warm-up" or "Run 2".</param>
/// <param name="Side">"Off" or "On": the change, for this run.</param>
/// <param name="Text">"100 fps average, 68 fps 1% lows", or "Not run yet".</param>
/// <param name="CanRunAgain">"Run again" shows: it is flagged, not already set to run again, and no other test runs.</param>
public sealed record SpotRunLine(int Number, string Name, string Side, string Text, bool Flagged, bool CanRunAgain)
{
    public static SpotRunLine Of(SpotRun run, int? again, bool runAgain)
    {
        var side = run.Side == SpotSide.On ? "on" : "off";
        var numbers = run is { AverageFps: { } fps, P1Fps: { } lows }
            ? run.WarmUp
                ? $"{ResultsPageViewModel.Fps(fps)} average · warm-up, not counted"
                : $"{ResultsPageViewModel.Fps(fps)} average, {ResultsPageViewModel.Fps(lows)} 1% lows"
            : null;
        var text = (numbers, again == run.Number, run.Flagged) switch
        {
            (null, true, _) => "Runs again at the next press",
            (null, false, _) => "Not run yet",
            (_, true, _) => $"{numbers} · runs again at the next press",
            (_, false, true) => $"{numbers} · far off the other runs with the change {side}, so left out",
            _ => numbers,
        };
        return new(run.Number, run.WarmUp ? "Warm-up" : $"Run {run.Number}", run.Side == SpotSide.On ? "On" : "Off", text,
            run.Flagged, run.Flagged && again != run.Number && runAgain);
    }
}
