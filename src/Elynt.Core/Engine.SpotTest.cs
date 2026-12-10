using System.Globalization;
using Elynt.Core.Games;
using Elynt.Core.Measuring;
using Elynt.Core.Tweaks;
using Microsoft.Extensions.Logging;

namespace Elynt.Core;

/// <summary>
/// The spot test, started from a game's report on Results: 60-second runs in one spot of the game, each started by the
/// hotkey, with one change off and then on.
/// </summary>
public partial interface IEngine
{
    /// <summary>
    /// The changes a spot test can try in a game: instant ones first (the app switches them between runs, and one the app
    /// made that is on now too), then those that need a restart and are off (the user makes them part-way). Changes that
    /// can't be undone, are set for one game at a time, sit in the game's per-game profile, would switch security by
    /// themselves or are on without the app's own change to undo are left out.
    /// </summary>
    IReadOnlyList<SpotTestChange> ListSpotTestChanges(string gameId);

    /// <summary>
    /// Starts a spot test of one change in one game, for this account. An instant change gets a warm-up run, then runs
    /// off and on in turn, three of each, the app switching it between runs; one the user has on is switched off now and
    /// back on once the test ends. A change that needs a restart must be off: it gets three runs, then the user's change
    /// and a restart, then three more. One test runs at a time.
    /// </summary>
    SpotTestResult StartSpotTest(string gameId, string tweakId);

    /// <summary>
    /// The hotkey was pressed: runs the running spot test's next run, 60 seconds of the game's frames as the session
    /// recorder captures them, with the change set the way the run has it. <paramref name="progress"/> is told as the
    /// run starts and ends. A run the game wasn't drawing for is not counted. A long job.
    /// </summary>
    Task<SpotTestResult> RunSpotTestAsync(IProgress<SpotRunProgress>? progress = null, CancellationToken cancellation = default);

    /// <summary>
    /// "Run again" on a flagged run of a game's spot test: the next press of the hotkey runs it again, and its new
    /// numbers take its place. An instant change is switched the way the run has it now. A test that had ended runs again.
    /// </summary>
    SpotTestResult RunSpotTestAgain(string gameId, int run);

    /// <summary>
    /// Ends the running spot test now. An instant change goes back as the user had it, off or on; a change that needs a
    /// restart stays as the user set it. A test whose runs were all done keeps its result; one ended part-way has none.
    /// </summary>
    SpotTestResult EndSpotTest();
}

/// <summary>The spot test's commands. Where a test is lives in the account's session book.</summary>
public sealed partial class Engine
{
    /// <summary>How long each run lasts.</summary>
    public static readonly TimeSpan SpotRunLength = TimeSpan.FromSeconds(60);

    public IReadOnlyList<SpotTestChange> ListSpotTestChanges(string gameId) => catalogue.Tweaks
        .Where(tweak => WhyNoSpotTest(tweak, gameId) is null)
        .Select(tweak => new SpotTestChange(tweak.Id, tweak.Name, WhereItLives(tweak.Id), tweak.Risks.HasFlag(RiskFlags.NeedsReboot))
        {
            OnNow = SafeDetect(tweak) == TweakState.On,
        })
        .OrderBy(change => change.NeedsRestart)
        .ToList();

    public SpotTestResult StartSpotTest(string gameId, string tweakId)
    {
        if (!catalogue.TryGet(tweakId, out var tweak))
            return new(false, $"There is no tweak called '{tweakId}'. Nothing was changed.", null);

        var book = _sessions.Load(user);
        if (RunningSpotTest(book) is { } running)
            return new(false, $"A spot test of '{running.Change}' in {running.Game} is running. End it before starting another. Nothing was changed.", View(running));
        if (WhyNoSpotTest(tweak, gameId) is { } whyNot)
            return new(false, whyNot, null);

        var game = NameOf(book, gameId);
        var needsRestart = tweak.Risks.HasFlag(RiskFlags.NeedsReboot);
        // The user's own change, on now: undone for the runs with it off, and made again once the test ends.
        var wasOn = SafeDetect(tweak) == TweakState.On;
        if (wasOn && SwitchOffUsersChange(tweak) is { } notOff)
            return new(false, notOff, null);
        var runs = needsRestart
            ? new[] { SpotSide.Off, SpotSide.Off, SpotSide.Off, SpotSide.On, SpotSide.On, SpotSide.On }.Select((side, i) => new SpotRun(i + 1, side))
            : new[] { SpotSide.Off, SpotSide.Off, SpotSide.On, SpotSide.Off, SpotSide.On, SpotSide.Off, SpotSide.On }
                .Select((side, i) => new SpotRun(i + 1, side) { WarmUp = i == 0 });
        var test = new SpotTest(Guid.NewGuid(), gameId, game, tweak.Id, tweak.Name, needsRestart, _clock.GetUtcNow(), [.. runs]) { WasOn = wasOn };
        SaveSpotTest(book, test);
        _log.LogInformation("Started a spot test of {Tweak} in {Game} for {User}", tweak.Id, gameId, user);
        var how = needsRestart
            ? "three runs as it is now, then you switch it on and restart the PC, then three more runs."
            : wasOn
                ? "a warm-up run that isn't counted, then three runs with it off and three with it on, in turn. The app switches it " +
                  "between runs. It's off now for the runs with it off, and comes back on after, as you have it."
                : "a warm-up run that isn't counted, then three runs with it off and three with it on, in turn. The app switches it " +
                  "between runs and puts it back off after.";
        return new(true, $"Started a spot test of '{tweak.Name}' in {game}: {how} Go to one spot in the game, or start its built-in " +
            "benchmark, and press the hotkey for each 60-second run.", View(test));
    }

    /// <summary>Why a spot test can't try this change in this game, in plain words, or null when it can.</summary>
    private string? WhyNoSpotTest(TweakDefinition tweak, string gameId)
    {
        var name = $"'{tweak.Name}'";
        if (tweak.PerGame)
            return $"{name} is set for one game at a time, so a spot test can't switch it between runs. Nothing was changed.";
        if (IsDestructive(tweak))
            return $"{name} can't be undone, so a spot test can't try it both ways. Nothing was changed.";
        if (WhyNotApplicable(tweak) is { } whyNot)
            return $"{name} doesn't apply to this PC. {whyNot} Nothing was changed.";
        if (!tweak.Risks.HasFlag(RiskFlags.NeedsReboot))
        {
            // The app switches an instant change by itself, so only one a per-game profile could switch may go in.
            if (tweak.Section == Sections.Security)
                return $"{name} is in Security, and a spot test never switches security on and off by itself. Nothing was changed.";
            if (WhyNotInProfile(tweak) is not null)
                return $"{name} doesn't take effect while the game runs, so a spot test can't switch it between runs. Nothing was changed.";
            if (tweak.ApplyWarning is not null)
                return $"{name} asks you to confirm a warning before it's switched on, so a spot test can't switch it by itself. Nothing was changed.";
            if (Refusal(tweak, ApplyOptions.Default) is { } refused)
                return refused.Message;
        }
        if (_profiles.Load(user).FirstOrDefault(p => p.TweakIds.Contains(tweak.Id) && (WinPath.Same(p.ExePath, gameId) || WinPath.IsInside(p.ExePath, gameId))) is not null)
            return $"{name} is in {NameOf(_sessions.Load(user), gameId)}'s per-game profile, which switches it on whenever the game runs, so a " +
                   "spot test can't switch it off. Take it out of the profile first. Nothing was changed.";
        if (SafeDetect(tweak) != TweakState.On)
            return null;
        // On now: an instant change the app made is switched off for the runs with it off; nothing else can be.
        if (tweak.Risks.HasFlag(RiskFlags.NeedsReboot))
            return $"{name} is on now. It needs a restart, so its spot test starts with it off, to compare runs before and after you " +
                   "switch it on. Undo it on its page and restart first, or pick another change. Nothing was changed.";
        return History.Newest(tweak.Id) switch
        {
            null => $"{name} is on, set by Windows or another program rather than by this app, so the app can't switch it off for the " +
                    "runs with it off. Nothing was changed.",
            { Temporary: true } => $"{name} is on for a running game's profile right now. Start the test once the game has closed. " +
                                   "Nothing was changed.",
            _ => null,
        };
    }

    public async Task<SpotTestResult> RunSpotTestAsync(IProgress<SpotRunProgress>? progress = null, CancellationToken cancellation = default)
    {
        if (RunningSpotTest(_sessions.Load(user)) is not { } test || test.NextRun is not { } run)
            return new(false, "No spot test is running. Start one from a game's report on Results. Nothing was measured.", null);
        if (!catalogue.TryGet(test.TweakId, out var tweak))
            return new(false, $"This version no longer has '{test.Change}', so the test can't go on. End it. Nothing was measured.", View(test));

        if (SetSpotSide(test, run, tweak) is { } problem)
            return new(false, problem, View(test));

        var ranAt = _clock.GetUtcNow();
        var frames = new SpotRunFrames();
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using (var tap = _live.Tap(user, test.GameId, frames.Add, () =>
               {
                   frames.Closed();
                   done.TrySetResult();
               }))
        {
            if (tap is null)
                return new(false, $"{test.Game} isn't being measured right now, so run {run.Number} wasn't timed. Start the game, go to " +
                    "your spot, and press the hotkey in the game again.", View(test));
            using var stop = cancellation.Register(() => done.TrySetCanceled(cancellation));
            await using (_clock.CreateTimer(_ => done.TrySetResult(), null, SpotRunLength, Timeout.InfiniteTimeSpan))
            {
                // Told once the run's minute is counting, so whoever hears the start sound is timed from it.
                progress?.Report(new(run.Number, test.Runs.Count, run.Side, run.WarmUp, Ended: false));
                await done.Task;
            }
        }
        progress?.Report(new(run.Number, test.Runs.Count, run.Side, run.WarmUp, Ended: true));

        if (frames.WhyNotCounted(test.Game) is { } why)
            return new(false, $"Run {run.Number} wasn't counted: {why} Press the hotkey in the game to run it again.", View(test));
        return KeepRun(test.Id, run, ranAt, frames.AverageFps, frames.P1Fps, tweak);
    }

    public SpotTestResult RunSpotTestAgain(string gameId, int run)
    {
        var book = _sessions.Load(user);
        if (RunningSpotTest(book) is { } running && !SameGame(running.GameId, gameId))
            return new(false, $"A spot test is running in {running.Game}. End it before running a run again here. Nothing was changed.", View(running));
        if (book.SpotTests.FirstOrDefault(t => SameGame(t.GameId, gameId)) is not { } test || !(test.Running || test.Result is not null))
            return new(false, "This game has no spot test to run again.", null);
        if (test.Runs.FirstOrDefault(r => r.Number == run) is not { Flagged: true } flagged)
            return new(false, $"Run {run} isn't flagged, so there is nothing to run again.", View(test));
        if (!catalogue.TryGet(test.TweakId, out var tweak))
            return new(false, $"This version no longer has '{test.Change}', so the run can't go again.", View(test));

        var side = flagged.Side == SpotSide.On ? "on" : "off";
        if (test.NeedsRestart)
        {
            if ((SafeDetect(tweak) == TweakState.On) != (flagged.Side == SpotSide.On))
                return new(false, $"Run {run} was with the change {side}, and it isn't {side} now. It would take undoing it and another " +
                    "restart, so the run can't go again. Nothing was changed.", View(test));
        }
        else
        {
            // An ended test of a change the user had on put it back on: it goes off again until the test ends again.
            if (!test.Running && test.WasOn && SwitchOffUsersChange(tweak) is { } notOff)
                return new(false, notOff, View(test));
            if (SetSpotSide(test, flagged, tweak) is { } problem)
                return new(false, problem, View(test));
        }

        test = test with { Again = run, EndedAt = null };
        SaveSpotTest(book, test);
        return new(true, $"Run {run} goes again at the next press of the hotkey, with the change {side}" +
            (test.NeedsRestart ? "." : $", which is {side} now."), View(test));
    }

    public SpotTestResult EndSpotTest()
    {
        var book = _sessions.Load(user);
        if (RunningSpotTest(book) is not { } test)
            return new(false, "No spot test is running, so there is nothing to end.", null);

        var after = test.NeedsRestart
            ? $" '{test.Change}' stays as you set it: undo it on its page if you don't want it."
            : (catalogue.TryGet(test.TweakId, out var tweak) ? PutBackAfterSpotTest(test, tweak) : null) is { } problem
                ? $" {problem}"
                : $" {BackAsYouHadIt(test)}";
        test = test with { EndedAt = _clock.GetUtcNow(), Again = null };
        SaveSpotTest(book, test);
        _log.LogInformation("Ended the spot test of {Tweak} in {Game} for {User}", test.TweakId, test.GameId, user);
        return new(true, $"Ended the spot test of '{test.Change}' in {test.Game}.{after}", View(test));
    }

    /// <summary>Keeps a run's numbers, and readies the next run, or ends the test once every run is done.</summary>
    private SpotTestResult KeepRun(Guid testId, SpotRun run, DateTimeOffset ranAt, double averageFps, double p1Fps, TweakDefinition tweak)
    {
        var book = _sessions.Load(user);
        if (RunningSpotTest(book) is not { } test || test.Id != testId)
            return new(false, $"The spot test ended during run {run.Number}, so the run wasn't kept.", null);

        var wasFlagged = test.Runs.Where(r => r.Flagged && r.Number != run.Number).Select(r => r.Number).ToHashSet();
        var done = run with { RanAt = ranAt, AverageFps = averageFps, P1Fps = p1Fps };
        test = test with { Runs = SpotRuns.Flagged([.. test.Runs.Select(r => r.Number == run.Number ? done : r)]), Again = null };
        done = test.Runs.First(r => r.Number == run.Number);
        var farOff = string.Concat(test.Runs.Where(r => r.Flagged && !wasFlagged.Contains(r.Number)).Select(r =>
            $" Run {r.Number} is far off the other runs with the change {(r.Side == SpotSide.On ? "on" : "off")}, so it's left out of " +
            "the result. You can run it again."));
        var numbers = $"{Whole(averageFps)} fps on average, 1% lows of {Whole(p1Fps)} fps";
        string message;
        if (test.NextRun is { } next)
        {
            // Switched now rather than at the next press, so the change has settled by the next run.
            if (!test.NeedsRestart && SetSpotSide(test, next, tweak) is { } problem)
                _log.LogWarning("Couldn't ready run {Run} of the spot test of {Tweak}: {Problem}", next.Number, test.TweakId, problem);
            message = done.WarmUp ? "Warm-up done. It isn't counted." : $"Run {done.Number} of {test.Runs.Count} done: {numbers}.{farOff}";
        }
        else
        {
            test = test with { EndedAt = _clock.GetUtcNow(), Result = SpotRuns.Compare(test.Runs) };
            var putBack = test.NeedsRestart ? null : PutBackAfterSpotTest(test, tweak);
            message = $"Run {done.Number} of {test.Runs.Count} done: {numbers}.{farOff} The spot test is done." +
                (test.NeedsRestart ? "" : $" {putBack ?? BackAsYouHadIt(test)}");
        }
        SaveSpotTest(book, test);
        var view = View(test);
        return new(true, view.Next is { } then ? $"{message} {then}" : message, view);
    }

    /// <summary>
    /// Sets the change the way the run has it: for an instant change, switched on as a temporary change or put back off.
    /// A change that needs a restart is the user's to make, so it is only checked. Returns why the run can't go ahead.
    /// </summary>
    private string? SetSpotSide(SpotTest test, SpotRun run, TweakDefinition tweak)
    {
        var on = SafeDetect(tweak) == TweakState.On;
        if (test.NeedsRestart)
        {
            var name = $"'{test.Change}'";
            return run.Side == SpotSide.Off
                ? on ? $"Run {run.Number} is one of the runs before the change, but {name} is on now. Undo it on its page and restart " +
                       "the PC, or end the test. Nothing was measured." : null
                : !on ? $"Switch on {name} on its page and restart the PC first, then press the hotkey in the game for run {run.Number}. " +
                        "Nothing was measured."
                : WaitsForRestart(tweak) ? $"Restart the PC first: {name} takes effect after a restart. Then press the hotkey in the game " +
                                           $"for run {run.Number}. Nothing was measured."
                : null;
        }
        if (run.Side == SpotSide.On)
        {
            if (on)
                return null;
            var applied = ApplyTweak(tweak, ApplyOptions.Default, temporary: true);
            return applied.Succeeded ? null : $"Couldn't switch the change on for run {run.Number}: {applied.Message}";
        }

        if (PutBackSpotChange(tweak) is { } problem)
            return $"{problem} So run {run.Number} wasn't started.";
        return SafeDetect(tweak) == TweakState.On
            ? $"'{test.Change}' was switched on outside the test, so the test can't switch it off for run {run.Number}. Switch it off " +
              "on its page, or end the test. Nothing was measured."
            : null;
    }

    /// <summary>
    /// As the test ends: an instant change back the way the user had it, off, or on again as their own change (the run's
    /// temporary change becomes theirs, or theirs is made again). Returns why it couldn't be.
    /// </summary>
    private string? PutBackAfterSpotTest(SpotTest test, TweakDefinition tweak)
    {
        if (!test.WasOn)
            return PutBackSpotChange(tweak);
        var made = ApplyTweak(tweak, ApplyOptions.Default);
        return made.Succeeded ? null : $"Couldn't switch '{tweak.Name}' back on: {made.Message} Switch it on from its page.";
    }

    private static string BackAsYouHadIt(SpotTest test) => $"The change is back {(test.WasOn ? "on" : "off")}, as you had it.";

    /// <summary>Undoes the user's own change for a test's runs with it off. Returns why it couldn't, in plain words.</summary>
    private string? SwitchOffUsersChange(TweakDefinition tweak)
    {
        if (History.Newest(tweak.Id) is not { Temporary: false } change)
            return null;
        var undone = History.Undo(change);
        return undone.Succeeded ? null : $"Couldn't switch '{tweak.Name}' off for the test: {undone.Message}";
    }

    /// <summary>The change was made or undone since Windows last started, so it hasn't taken effect yet.</summary>
    private bool WaitsForRestart(TweakDefinition tweak) => History.LastChangedAt(tweak.Id) > system.System.BootTime;

    /// <summary>Undoes the spot test's temporary change, so the user's own setting is back. Returns why it couldn't.</summary>
    private string? PutBackSpotChange(TweakDefinition tweak)
    {
        if (History.Newest(tweak.Id) is not { Temporary: true } change)
            return null;
        var undone = History.Undo(change);
        return undone.Succeeded ? null : $"Couldn't switch '{tweak.Name}' back off: {undone.Message}";
    }

    /// <summary>
    /// A running spot test's change, switched on for its runs since Windows last started: it stays between runs, when the
    /// game closes and as the window connects again, until the test puts it back. One from before a restart was left
    /// behind, so it goes back like any other, and the next run switches it on again.
    /// </summary>
    private bool HeldBySpotTest(Journal.JournalEntry entry) =>
        RunningSpotTest(_sessions.Load(user)) is { NeedsRestart: false } test && test.TweakId == entry.TweakId &&
        entry.AppliedAt > system.System.BootTime;

    /// <summary>The account's spot test that is running, or null.</summary>
    private static SpotTest? RunningSpotTest(SessionBook book) => book.SpotTests.FirstOrDefault(t => t.Running);

    /// <summary>A game's spot test for its report: the running one, else the last one whose runs were all done.</summary>
    private SpotTest? SpotTestOf(SessionBook book, string gameId) =>
        book.SpotTests.FirstOrDefault(t => SameGame(t.GameId, gameId) && (t.Running || t.Result is not null)) is { } test ? View(test) : null;

    /// <summary>Keeps the test as the game's newest, in place of any earlier one.</summary>
    private void SaveSpotTest(SessionBook book, SpotTest test) =>
        _sessions.Save(user, book with { SpotTests = [.. book.SpotTests.Where(t => t.Id != test.Id && !SameGame(t.GameId, test.GameId)), test] });

    /// <summary>The test with what happens next, read now.</summary>
    private SpotTest View(SpotTest test)
    {
        if (!test.Running || test.NextRun is not { } run)
            return test with { Next = null, MakeTheChange = false };
        var which = run.WarmUp ? "the warm-up run, which isn't counted"
            : test.Again == run.Number ? $"run {run.Number} again"
            : $"run {run.Number} of {test.Runs.Count}";
        if (test.NeedsRestart && run.Side == SpotSide.On && catalogue.TryGet(test.TweakId, out var tweak))
        {
            var then = $"Then press the hotkey in the game for {which}.";
            if (SafeDetect(tweak) != TweakState.On)
                return test with { Next = $"Next: switch on '{test.Change}' on its page and restart the PC. {then}", MakeTheChange = true };
            if (WaitsForRestart(tweak))
                return test with { Next = $"Next: restart the PC so '{test.Change}' takes effect. {then}", MakeTheChange = true };
        }
        return test with
        {
            Next = $"Next: {which}, with the change {(run.Side == SpotSide.On ? "on" : "off")}. Press the hotkey in the game to start it.",
            MakeTheChange = false,
        };
    }

    private static string Whole(double value) => Math.Round(value).ToString("#,0", CultureInfo.InvariantCulture);
}
