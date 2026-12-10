using Elynt.Core.Measuring;
using Elynt.Core.Profiles;
using Elynt.Core.Tweaks;
using Microsoft.Extensions.Logging;

namespace Elynt.Core;

public partial interface IEngine
{
    /// <summary>
    /// Starts an on-off test of one instant change in one game: from the game's next play, its per-game profile
    /// switches the change on in a random half of the play sessions, as a temporary change, and leaves it off in the
    /// rest, until both sides have enough play for a verdict. Makes the game's profile when it has none. One test runs
    /// in a game at a time. When the user has the change on, it is switched off now and back on when the test ends.
    /// </summary>
    ProfileResult StartOnOffTest(string exePath, string tweakId);

    /// <summary>Ends the game's on-off test now, mid-game too, and puts the change back to the user's own setting.</summary>
    ProfileResult StopOnOffTest(string exePath);

    /// <summary>The on-off tests running in this account's per-game profiles, with how far along each is.</summary>
    IReadOnlyList<OnOffTestView> ListOnOffTests();
}

/// <summary>
/// On-off tests: a per-game profile switching one instant change on in random play sessions and off in the rest, to
/// measure that change alone. The profile runner draws each session's side as the profile starts; the session
/// recorder's play session is tagged with it as it is kept, and the test ends once both sides have the minimum play.
/// </summary>
public sealed partial class Engine
{
    /// <summary>Draws each session's side of an on-off test: swapped for a seeded one in tests.</summary>
    private readonly Random _draws = random ?? Random.Shared;

    public ProfileResult StartOnOffTest(string exePath, string tweakId)
    {
        if (!catalogue.TryGet(tweakId, out var tweak))
            return ProfileResult.Failed($"There is no tweak called '{tweakId}'. No test was started.");
        var game = GameName(exePath);
        var saved = ProfileFor(exePath);
        if (saved?.OnOffTest is { } running)
            return ProfileResult.Failed($"{game} is already testing {NameOfTweak(running.TweakId)}, and a game runs one on-off test at a time. " +
                "Stop that test first. No test was started.");
        if (saved is not null && saved.TweakIds.Contains(tweakId))
            return ProfileResult.Failed($"'{tweak.Name}' is part of {game}'s profile, so it's on in every session. Take it out of the profile " +
                "to test it. No test was started.");
        if (tweak.Reversibility == Reversibility.Destructive)
            return ProfileResult.Failed($"'{tweak.Name}' can't be undone, so the test couldn't switch it off. No test was started.");

        var profile = saved ?? new GameProfile(exePath);
        if (WhyNotInProfile(profile with { TweakIds = [.. profile.TweakIds, tweakId] }) is { } problem)
            return ProfileResult.Failed($"{problem} No test was started.");

        var wasOn = SafeDetect(tweak) == TweakState.On;
        if (wasOn)
        {
            // Off sessions need it off: the user's own change is undone now and made again when the test ends.
            if (History.Newest(tweak.Id) is not { } change)
                return ProfileResult.Failed($"'{tweak.Name}' is already on, set by Windows or another program rather than by this app, so the " +
                    "app can't switch it off for the test's off sessions. No test was started.");
            if (change.Temporary)
                return ProfileResult.Failed($"'{tweak.Name}' is on for a running game's profile right now. Start the test once the game has " +
                    "closed. No test was started.");
            var undone = History.Undo(change);
            if (!undone.Succeeded)
                return ProfileResult.Failed($"Couldn't switch '{tweak.Name}' off for the test: {undone.Message}");
        }

        var test = new OnOffTest(Guid.NewGuid(), tweak.Id, _clock.GetUtcNow(), wasOn);
        profile = Keep(profile with { OnOffTest = test });
        _log.LogInformation("Started an on-off test of {Tweak} in {Game} for {User}", tweak.Id, exePath, user);
        return new(true,
            $"Started an on-off test of {tweak.Name} in {game}. From its next play, its profile switches the change on in a random half " +
            "of the play sessions and leaves it off in the rest, until both sides have enough play for a verdict." +
            (wasOn ? " It's off for now, apart from those sessions, and comes back on when the test ends." : "") +
            (saved is null ? $" {game} had no per-game profile, so one was made for the test." : ""),
            profile, []);
    }

    public ProfileResult StopOnOffTest(string exePath)
    {
        if (ProfileFor(exePath) is not { OnOffTest: { } test } profile)
            return ProfileResult.Failed($"There is no on-off test running in {GameName(exePath)}.");
        profile = Keep(profile with { OnOffTest = null });
        var problems = PutBack(test);
        var name = NameOfTweak(test.TweakId);
        var stopped = $"Stopped the on-off test of {name} in {GameName(exePath)}.";
        _log.LogInformation("Stopped the on-off test of {Tweak} in {Game} for {User}: {Problems} problems", test.TweakId, exePath, user, problems.Count);
        return problems.Count == 0
            ? new(true, $"{stopped} {AsYouHadIt(test)}", profile, [])
            : new(false, $"{stopped} {string.Join(" ", problems)}", profile, []);
    }

    public IReadOnlyList<OnOffTestView> ListOnOffTests()
    {
        var book = _sessions.Load(user);
        return [.. _profiles.Load(user).Where(p => p.OnOffTest is not null).Select(p => RunningView(p.ExePath, p.OnOffTest!, book))];
    }

    /// <summary>
    /// Puts the change under test back to the user's own setting: on again as their own change, or off. Mid-game in a
    /// session with it on, only the test's change is undone; the rest of the profile stays until the game closes.
    /// Returns what couldn't be put back.
    /// </summary>
    private List<string> PutBack(OnOffTest test)
    {
        if (!catalogue.TryGet(test.TweakId, out var tweak))
            return [$"This version no longer has '{test.TweakId}', so it couldn't be put back."];
        if (test.WasOn)
        {
            // Made again as the user's own change; one a running profile has on already becomes theirs.
            var made = ApplyTweak(tweak, ApplyOptions.Default);
            return made.Succeeded ? [] : [$"{tweak.Name} couldn't be switched back on: {made.Message} Switch it on from its page."];
        }
        if (test.Draw is { On: true, EndedAt: null } && History.Newest(tweak.Id) is { Temporary: true } change)
        {
            var undone = History.Undo(change);
            if (!undone.Succeeded)
                return [$"{tweak.Name} couldn't be switched off: {undone.Message}"];
        }
        return [];
    }

    /// <summary>
    /// As the profile starts: draws whether the change is on for this run and makes it as a temporary change when it
    /// is. The draw is kept before the game plays, so the session is tagged with it; a session played other than as
    /// drawn doesn't count.
    /// </summary>
    private void DrawOnOff(GameProfile profile, OnOffTest test, List<string> problems)
    {
        OnOffDraw? draw = null;
        try
        {
            if (!catalogue.TryGet(test.TweakId, out var tweak))
            {
                problems.Add($"The on-off test's change '{test.TweakId}' isn't in this version, so this session doesn't count for it.");
                return;
            }
            var on = _draws.Next(2) == 1;
            if (on)
            {
                // Checked again here, as the profile's own tweaks are: a tweak may no longer be instant.
                if (WhyNotInProfile(tweak) is { } problem)
                {
                    problems.Add(problem);
                    return;
                }
                var made = ApplyTweak(tweak, ApplyOptions.Default, temporary: true);
                Note(made, problems);
                if (!made.Succeeded)
                    return;
            }
            if (SafeDetect(tweak) != (on ? TweakState.On : TweakState.Off))
            {
                problems.Add($"{tweak.Name} was {(on ? "off" : "on")} as the game started, so this session doesn't count for the on-off test.");
                return;
            }
            draw = new OnOffDraw(on, _clock.GetUtcNow());
        }
        finally
        {
            Keep(profile with { OnOffTest = test with { Draw = draw } });
        }
    }

    /// <summary>As the profile is undone: the draw's run has ended, so no later session counts for it.</summary>
    private void EndOnOffDraw(string exePath)
    {
        if (ProfileFor(exePath) is { OnOffTest: { Draw: { EndedAt: null } draw } test } profile)
            Keep(profile with { OnOffTest = test with { Draw = draw with { EndedAt = _clock.GetUtcNow() } } });
    }

    /// <summary>
    /// A session's on-off tag: the test running in its game, and whether the change was on, when the test's profile was
    /// in charge of the session. Null when no test runs.
    /// </summary>
    private static OnOffTag? OnOffTagFor(PlaySession session, GameProfile? profile) => profile?.OnOffTest is not { } test
        ? null
        : new OnOffTag(test.Id, test.TweakId,
            test.Draw is { } draw && draw.Covers(session.StartedAt, session.EndedAt) ? draw.On : null);

    /// <summary>
    /// After a session that counts for an on-off test is kept: once both sides have the minimum play, the test ends with
    /// its verdict, the change goes back to the user's own setting, and a tray note says so.
    /// </summary>
    private void FinishOnOffTest(PlaySession session)
    {
        if (session.Tags?.OnOff is not { On: not null } tag || ProfileFor(session.ExePath) is not { OnOffTest: { } test } profile || test.Id != tag.TestId)
            return;
        var name = NameOfTweak(test.TweakId);
        var compared = BeforeAndAfter.OnOff(TestSessions(_sessions.Load(user), test.Id), new ComparedChange(test.TweakId, name), test.StartedAt, _resampleSeed);
        if (!BeforeAndAfter.Enough(compared))
            return;

        Keep(profile with { OnOffTest = null });
        var problems = PutBack(test);
        var result = Ended(compared);
        _log.LogInformation("The on-off test of {Tweak} in {Game} for {User} ended: {Verdict}", test.TweakId, session.ExePath, user, result.Verdict);
        var putBack = problems.Count == 0 ? AsYouHadIt(test) : string.Join(" ", problems);
        profileNotes?.Post(new ProfileNote(user, ProfileNoteKind.Verdict, $"On-off test finished in {session.Game}",
            $"{name}: {OnOffVerdictWords(result)} {putBack} Click here to see it on Results.")
        {
            GameId = session.GameId,
        });
    }

    /// <summary>"better with it on (1% lows up, average FPS about the same).": an ended test's verdict in a sentence.</summary>
    private static string OnOffVerdictWords(Comparison result)
    {
        var reason = char.ToLowerInvariant(result.Reason[0]) + result.Reason[1..];
        var verdict = VerdictWords.Of(result.Verdict).ToLowerInvariant();
        return result.Verdict switch
        {
            Verdict.Better or Verdict.Worse => $"{verdict} with it on ({reason}).",
            Verdict.NoClearDifference => $"{verdict} between on and off.",
            _ => $"{reason}.",
        };
    }

    private static string AsYouHadIt(OnOffTest test) => $"It's {(test.WasOn ? "on" : "off")} again, as you had it.";

    /// <summary>A running test as the editor and Results show it: how much play each side has, and about how much it needs.</summary>
    private OnOffTestView RunningView(string exePath, OnOffTest test, SessionBook book)
    {
        var sessions = TestSessions(book, test.Id);
        var name = NameOfTweak(test.TweakId);
        var compared = BeforeAndAfter.OnOff(sessions, new ComparedChange(test.TweakId, name), test.StartedAt, _resampleSeed);
        var game = sessions.MaxBy(s => s.StartedAt)?.Game ?? GameName(exePath);
        return new OnOffTestView(test.Id, exePath, game, test.TweakId, name, test.StartedAt, compared.Before, compared.After)
        {
            Running = true,
            AboutSessions = BeforeAndAfter.AboutSessions(compared.Before, compared.After),
        };
    }

    /// <summary>A game's on-off tests for its report: the running one first, then those that have ended, the newest first.</summary>
    private IReadOnlyList<OnOffTestView> OnOffTestsOf(SessionBook book, string gameId)
    {
        var running = _profiles.Load(user)
            .Where(p => p.OnOffTest is not null && SameGame(GameIdOf(p.ExePath), gameId))
            .Select(p => RunningView(p.ExePath, p.OnOffTest!, book))
            .ToList();
        var ended = book.Sessions
            .Where(s => SameGame(s.GameId, gameId) && s.Tags?.OnOff is { } tag && !running.Any(r => r.Id == tag.TestId))
            .GroupBy(s => s.Tags!.OnOff!.TestId)
            .Select(g =>
            {
                var first = g.MinBy(s => s.StartedAt)!;
                var newest = g.MaxBy(s => s.StartedAt)!;
                var tweakId = first.Tags!.OnOff!.TweakId;
                var name = NameOfTweak(tweakId);
                var compared = BeforeAndAfter.OnOff(g, new ComparedChange(tweakId, name), first.StartedAt, _resampleSeed);
                return new OnOffTestView(g.Key, newest.ExePath, newest.Game, tweakId, name, first.StartedAt, compared.Before, compared.After)
                {
                    Result = Ended(compared),
                };
            })
            .OrderByDescending(t => t.StartedAt);
        return [.. running, .. ended];
    }

    private static List<PlaySession> TestSessions(SessionBook book, Guid testId) =>
        [.. book.Sessions.Where(s => s.Tags?.OnOff?.TestId == testId)];

    /// <summary>
    /// An ended test's verdict. "Not enough play yet" can't get more play once the test has ended, so it says why
    /// instead: too close to call, or stopped early.
    /// </summary>
    private static Comparison Ended(Comparison compared) => compared.Verdict != Verdict.NotEnoughPlay
        ? compared
        : compared with
        {
            Reason = BeforeAndAfter.Enough(compared)
                ? "Too close to call from this much play: a spot test can settle it"
                : "Stopped before both sides had enough play",
            MoreSessions = null,
        };

    /// <summary>The game id Results knows an .exe's game by: its .exe, or its folder when its launcher gives no .exe.</summary>
    private string GameIdOf(string exePath) => TryGameOf(exePath) is { } game ? game.ExePath ?? game.InstallPath : exePath;

    /// <summary>The tweak can be checked alone by an on-off test: an instant change that undo can put back.</summary>
    private bool CanTestOnOff(string tweakId) =>
        catalogue.TryGet(tweakId, out var tweak) && tweak.Reversibility != Reversibility.Destructive && WhyNotInProfile(tweak) is null;

    /// <summary>Stores the game's profile as it is, in its place in the list, with no checks: for the Engine's own changes to it.</summary>
    private GameProfile Keep(GameProfile profile)
    {
        var saved = _profiles.Load(user);
        var replaced = saved.Select(p => Games.WinPath.Same(p.ExePath, profile.ExePath) ? profile : p).ToList();
        _profiles.Save(user, replaced.Contains(profile) ? replaced : [.. saved, profile]);
        return profile;
    }
}
