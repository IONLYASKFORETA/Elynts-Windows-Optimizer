using Elynt.Core.Drivers;
using Elynt.Core.Games;
using Elynt.Core.Journal;
using Elynt.Core.Measuring;
using Elynt.Core.Profiles;
using Elynt.Core.Tweaks;
using Microsoft.Extensions.Logging;

namespace Elynt.Core;

/// <summary>
/// The session recorder's commands (which game an .exe starts, saving a session) are on the Engine command surface
/// too, so tests and the service reach them through the same seam as every other command. They stay off the pipe.
/// </summary>
public partial interface IEngine : IRecordingEngine
{
    /// <summary>Every game with play sessions for this account, newest played first, and the switch for all games.</summary>
    ResultsList ListResults();

    /// <summary>A game's report: its play sessions, newest first, its last measured session in full, and its switch.</summary>
    GameReport GetGameReport(string gameId);

    /// <summary>
    /// Every change a before-and-after compared, the newest made first: where it lives, and its verdict in each game.
    /// Changes made together each list the one verdict they share.
    /// </summary>
    IReadOnlyList<ChangeResult> ListResultsByChange();

    /// <summary>
    /// Switches measuring on or off for one game, or with a null <paramref name="gameId"/> for every game. Play
    /// sessions already kept stay.
    /// </summary>
    MeasuringResult SetMeasuring(string? gameId, bool on);

    /// <summary>Deletes every play session of a game, with its frame detail.</summary>
    MeasuringResult ClearSessions(string gameId);

    /// <summary>
    /// Streams the live readout of a game being played, for a second screen: its newest readout at once, then each one
    /// as it comes, until the game closes or <paramref name="cancellation"/> stops it. Answers at once, and unsucceeded,
    /// when the game isn't being played. Nothing is drawn over the game.
    /// </summary>
    Task<MeasuringResult> WatchLiveAsync(string gameId, IProgress<LiveReadout>? readouts = null, CancellationToken cancellation = default);
}

/// <summary>Play sessions: recording them as games run, and the Results page's commands.</summary>
public sealed partial class Engine
{
    /// <summary>Frame-by-frame detail is kept for this many of a game's newest sessions.</summary>
    public const int SessionsWithFrameDetail = 10;

    /// <summary>The frame-time chart shows at most this many points.</summary>
    private const int ChartPoints = 300;

    private readonly ISessionStore _sessions = sessions ?? new InMemorySessionStore();

    /// <summary>The game being measured right now, shared with the session recorder.</summary>
    private readonly LiveFeed _live = live ?? new LiveFeed();

    /// <summary>
    /// Mixed into each before-and-after's bootstrap with its sessions' start times: fixed, unless a test swaps the
    /// random source, so the same sessions always give the same range.
    /// </summary>
    private readonly int _resampleSeed = random?.Next() ?? 0;

    public MeasuredGame? MeasuredGameFor(string exePath)
    {
        if (GameOf(exePath) is not { } game)
            return null;
        // A game's id: its .exe, or its folder when its launcher gives no .exe (Steam, Battle.net).
        var id = game.ExePath ?? game.InstallPath;
        return _sessions.Load(user).Settings.Measures(id) ? new MeasuredGame(id, game.Name) : null;
    }

    public void SavePlaySession(PlaySession session, IReadOnlyList<float> frameTimesMs, Checks.PlayReadings? play = null)
    {
        session = session with { Tags = session.Tags ?? TagsFor(session) };
        var found = play is null ? [] : Found(JudgePlay(play));
        var marks = found.Where(f => Checks.CheckCatalogue.Default.Checks.FirstOrDefault(c => c.Id == f.CheckId)?.LeavesSessionOut != false).ToList();
        if (marks.Count > 0)
            session = session with { Marks = [.. session.Marks, .. marks.Select(f => f.Outcome.Title)] };
        var book = _sessions.Load(user);
        // The app switched a change during a spot test, so the session's tags don't say what it ran with.
        if (book.SpotTests.FirstOrDefault(t => SameGame(t.GameId, session.GameId) && t.StartedAt < session.EndedAt && (t.EndedAt ?? DateTimeOffset.MaxValue) > session.StartedAt) is { } spot)
            session = session with { Marks = [.. session.Marks, $"A spot test of '{spot.Change}' was running"] };
        var keepFrames = frameTimesMs.Count > 0;
        if (keepFrames)
            _sessions.SaveFrames(user, session.Id, frameTimesMs);

        var sessions = book.Sessions.Append(session with { FrameDetail = keepFrames }).ToList();
        // Only the game's newest sessions keep their frame detail.
        var dropFrames = sessions
            .Where(s => SameGame(s.GameId, session.GameId))
            .OrderByDescending(s => s.StartedAt)
            .Skip(SessionsWithFrameDetail)
            .Where(s => s.FrameDetail)
            .ToList();
        sessions = sessions.Select(s => dropFrames.Contains(s) ? s with { FrameDetail = false } : s).ToList();
        _sessions.Save(user, book with { Sessions = sessions });
        foreach (var old in dropFrames)
            _sessions.DeleteFrames(user, old.Id);

        _log.LogInformation("Kept a play session of {Game} for {User}: {Minutes} minutes measured{Failure}",
            session.Game, user, session.Totals?.Minutes ?? 0, session.Failure is null ? "" : $", failed: {session.Failure}");
        TellVerdict(session.GameId);
        TellUrgent(found);
        if (play is not null)
            profileNotes?.Post(new ProfileNote(user, ProfileNoteKind.PlayChecked, session.Game, ""));
        FinishOnOffTest(session);
    }

    /// <summary>The findings among a game's results, each with the key of the PC checks row it shows as.</summary>
    private static List<(string Key, string CheckId, Checks.CheckOutcome Outcome)> Found(Checks.PlayCheckResults results) =>
    [
        .. results.Outcomes
            .SelectMany(check => check.Value.Select(outcome =>
                (Key: outcome.Subject.Length == 0 ? check.Key : $"{check.Key}:{outcome.Subject}", CheckId: check.Key, Outcome: outcome)))
            .Where(found => found.Outcome.State == Checks.CheckState.Found),
    ];

    /// <summary>
    /// A tray note for each urgent finding (a missing power cable, heavy heat throttling), posted once the game has closed
    /// and its session is kept; clicking it opens the finding on PC checks.
    /// </summary>
    private void TellUrgent(IEnumerable<(string Key, string CheckId, Checks.CheckOutcome Outcome)> found)
    {
        if (profileNotes is null)
            return;
        foreach (var (key, _, outcome) in found.Where(f => f.Outcome.Urgent))
            profileNotes.Post(new ProfileNote(user, ProfileNoteKind.Finding, outcome.Title, $"{outcome.Line} Click here to see what to do.")
            {
                CheckKey = key,
            });
    }

    /// <summary>
    /// Posts a tray note when the game's newest verdict arrives (the first one other than "Not enough play yet" for its
    /// newest group of changes) or changes, never after a session that leaves it as it was. What was told is kept with
    /// the play sessions, so a restarted service doesn't tell it again. Nothing is worked out with nobody to tell.
    /// </summary>
    private void TellVerdict(string gameId)
    {
        if (profileNotes is null)
            return;
        var book = _sessions.Load(user);
        if (Compare(book, gameId, newestOnly: true).Newest is not { Verdict: not Verdict.NotEnoughPlay } newest)
            return;
        var told = book.Told.FirstOrDefault(t => SameGame(t.GameId, gameId));
        var was = told is not null && told.ChangedBy == newest.ChangedBy ? told.Verdict : (Verdict?)null;
        if (was == newest.Verdict)
            return;

        _sessions.Save(user, book with
        {
            Told = [.. book.Told.Where(t => !SameGame(t.GameId, gameId)), new ToldVerdict(gameId, newest.ChangedBy, newest.Verdict)],
        });
        var name = NameOf(book, gameId);
        var verdict = $"{VerdictWords(newest.Verdict)} after {ChangesWords(newest.Changes)}";
        var message = was is { } before
            ? $"Now {char.ToLowerInvariant(verdict[0])}{verdict[1..]} (it was {VerdictWords(before).ToLowerInvariant()}): {newest.Reason}."
            : $"{verdict}: {newest.Reason}.";
        profileNotes.Post(new ProfileNote(user, ProfileNoteKind.Verdict,
            was is null ? $"New result in {name}" : $"{name}'s result changed",
            $"{message} Click here to see it on Results.") { GameId = gameId });
    }

    private static string VerdictWords(Verdict verdict) => verdict switch
    {
        Verdict.Better => "Better",
        Verdict.Worse => "Worse",
        Verdict.NoClearDifference => "No clear difference",
        _ => "Not enough play yet",
    };

    /// <summary>"Game Mode", "Game Mode and 2 other changes", or "undoing Game Mode".</summary>
    private static string ChangesWords(IReadOnlyList<ComparedChange> changes)
    {
        var first = changes[0].Undone ? $"undoing {changes[0].Name}" : changes[0].Name;
        return changes.Count switch
        {
            1 => first,
            2 => $"{first} and 1 other change",
            _ => $"{first} and {changes.Count - 1} other changes",
        };
    }

    public ResultsList ListResults()
    {
        var book = _sessions.Load(user);
        var playing = _live.Playing(user);
        var games = book.Sessions
            .GroupBy(s => s.GameId, StringComparer.OrdinalIgnoreCase)
            .Select(sessions => (Latest: sessions.MaxBy(s => s.StartedAt)!, Count: sessions.Count()))
            .OrderByDescending(game => game.Latest.StartedAt)
            .Select(game =>
            {
                var compared = Compare(book, game.Latest.GameId, newestOnly: true);
                return new GameResult(game.Latest.GameId, game.Latest.Game, game.Count, View(game.Latest))
                {
                    Newest = compared.Newest,
                    StartedAgain = compared.StartedAgain,
                    Playing = playing is not null && SameGame(game.Latest.GameId, playing.GameId),
                };
            })
            .ToList();
        // The game being played comes first, with a row of its own while its first play session is still running.
        if (playing is not null && !games.Any(g => g.Playing))
            games.Add(new GameResult(playing.GameId, playing.Name, 0, Latest: null) { Playing = true });
        return new ResultsList(book.Settings.EveryGame, [.. games.OrderByDescending(g => g.Playing)])
        {
            SpotTest = RunningSpotTest(book) is { } spot ? View(spot) : null,
        };
    }

    public GameReport GetGameReport(string gameId)
    {
        var book = _sessions.Load(user);
        var sessions = book.Sessions.Where(s => SameGame(s.GameId, gameId)).OrderByDescending(s => s.StartedAt).ToList();
        var measured = sessions.FirstOrDefault(s => s.Totals is not null);
        var compared = Compare(book, gameId, newestOnly: false);
        return new GameReport(gameId, NameOf(book, gameId), book.Settings.IsGameOn(gameId), book.Settings.EveryGame, [.. sessions.Select(View)])
        {
            LastMeasured = measured is null ? null : new SessionDetail(measured.Id, measured.Blocks, Chart(measured))
            {
                Sensors = SensorRange.Of(measured.Blocks),
            },
            Comparisons = compared.Comparisons,
            StartedAgain = compared.StartedAgain,
            WithoutBefore = [.. compared.WithoutBefore
                .Where(c => c.TweakId is not null)
                .Select(c => new ChangeWithoutBefore(c.TweakId!, c.Name) { CanTestOnOff = CanTestOnOff(c.TweakId!) })],
            ExePath = sessions.FirstOrDefault()?.ExePath,
            OnOffTests = OnOffTestsOf(book, gameId),
            SpotTest = SpotTestOf(book, gameId),
        };
    }

    public IReadOnlyList<ChangeResult> ListResultsByChange()
    {
        var book = _sessions.Load(user);
        var entries = journal.EntriesFor(user).Select((entry, order) => (entry, order)).ToDictionary(e => e.entry.Id);
        var games = new Dictionary<Guid, (SessionChange Change, List<ChangeInGame> Games)>();
        // Each game's own before-and-afters, worked out once: a change lists the verdict of the group it was made in.
        foreach (var gameId in book.Sessions.GroupBy(s => s.GameId, StringComparer.OrdinalIgnoreCase)
                     .OrderByDescending(g => g.Max(s => s.StartedAt))
                     .Select(g => g.Key))
        {
            var compared = Compare(book, gameId, newestOnly: false);
            var name = NameOf(book, gameId);
            var exe = book.Sessions.Where(s => SameGame(s.GameId, gameId)).MaxBy(s => s.StartedAt)?.ExePath;
            for (var i = compared.Comparisons.Count - 1; i >= 0; i--)
            {
                var comparison = compared.Comparisons[i];
                var since = compared.StartedAgain is { } update && comparison.ChangedBy <= update.At ? update : null;
                foreach (var change in compared.Made[i])
                {
                    if (!games.TryGetValue(change.Id, out var row))
                        games[change.Id] = row = (change, []);
                    // Made once, so compared once in each game; the newest stands if the history says otherwise.
                    row.Games.RemoveAll(g => SameGame(g.GameId, gameId));
                    row.Games.Add(new ChangeInGame(gameId, name, comparison, since) { ExePath = exe });
                }
            }
        }

        return games.Values
            .OrderByDescending(row => entries.TryGetValue(row.Change.Id, out var made) ? made.order : -1)
            .Select(row =>
            {
                var entry = entries.TryGetValue(row.Change.Id, out var made) ? made.entry : null;
                return new ChangeResult(row.Change.Id, row.Change.TweakId,
                    entry is null ? NameOfTweak(row.Change.TweakId) : History.NameOf(entry),
                    WhereItLives(row.Change.TweakId), row.Games)
                {
                    CanUndo = entry is not null && History.IsNewest(entry) && !History.IsDestructive(entry),
                    CanTestOnOff = CanTestOnOff(row.Change.TweakId),
                };
            })
            .ToList();
    }

    private string NameOfTweak(string tweakId) => catalogue.TryGet(tweakId, out var tweak) ? tweak.Name : tweakId;

    /// <summary>The page a change lives on, and its group there: "Gaming · Graphics driver", "Startup &amp; Services".</summary>
    private string WhereItLives(string tweakId)
    {
        if (UndoHistory.KindOf(tweakId) is ChangeKind.StartupSwitch or ChangeKind.Service)
            return Sections.StartupAndServices;
        if (!catalogue.TryGet(tweakId, out var tweak))
            return "";
        var group = tweak.Tier == EvidenceTier.PossiblePlacebo ? "Possible placebo"
            : tweak.DriverVendor is not null ? GpuDriverTweaks.Group
            : tweak.Group;
        return group is null ? tweak.Section : $"{tweak.Section} · {group}";
    }

    /// <summary>
    /// The game's before-and-afters, or with <paramref name="newestOnly"/> just the newest since the last update. The
    /// same sessions always give the same ranges, so a verdict never changes between reads.
    /// </summary>
    private GameComparisons Compare(SessionBook book, string gameId, bool newestOnly)
    {
        var entries = journal.EntriesFor(user).ToDictionary(e => e.Id);
        string Name(SessionChange change) =>
            entries.TryGetValue(change.Id, out var entry) ? History.NameOf(entry)
            : catalogue.TryGet(change.TweakId, out var tweak) ? tweak.Name
            : change.TweakId;
        return BeforeAndAfter.Of(book.Sessions.Where(s => SameGame(s.GameId, gameId)), Name, NameOf(book, gameId), _resampleSeed, newestOnly);
    }

    /// <summary>
    /// What the session ran with, read as it is kept: the changes on in this account's Undo history (not the temporary
    /// ones a per-game profile makes, which the profile stands for), the game's per-game profile and its tuning, the
    /// Windows build, the graphics driver and the game .exe's version. A value that can't be read is left empty.
    /// </summary>
    private SessionTags TagsFor(PlaySession session)
    {
        var changes = journal.EntriesFor(user)
            .Where(e => !e.Temporary && e.Status is Journal.EntryStatus.Applying or Journal.EntryStatus.Applied)
            .Select(e => new SessionChange(e.Id, e.TweakId))
            .ToList();
        var profile = ProfileFor(session.ExePath);
        return new SessionTags(changes, ProfileKey(profile), TuningKey(profile), Read(() => system.System.OsBuild), Read(GpuDriver),
            Read(() => (system.Games ?? NoGameSources.Instance).FileVersion(session.ExePath)))
        {
            OnOff = OnOffTagFor(session, profile),
        };

        string? Read(Func<string?> read)
        {
            try
            {
                return read() is { Length: > 0 } value ? value : null;
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "Couldn't read a play session's tag");
                return null;
            }
        }
    }

    /// <summary>Each graphics card's driver version, as the Drivers page shows it.</summary>
    private string? GpuDriver() => system.Drivers?.Inventory.DisplayAdapters() is { Count: > 0 } adapters
        ? string.Join(", ", adapters.Select(a => DriverVersions.Display(a.Vendor, a.DriverVersion, a.VendorVersion)))
        : null;

    /// <summary>The profile's changes apart from its tuning, as a key that changes when they do.</summary>
    private static string? ProfileKey(GameProfile? profile) => profile is null ? null : string.Join(";",
        string.Join(",", profile.TweakIds),
        string.Join(",", profile.AppsToClose.Order(StringComparer.OrdinalIgnoreCase)),
        profile.Priority?.ToString() ?? "",
        profile.RaiseTimerResolution ? "timer" : "");

    /// <summary>The profile's GPU and CPU tuning, as a key that changes when it does; null when it has none.</summary>
    private static string? TuningKey(GameProfile? profile) => profile is null || (profile.GpuTuning.Count == 0 && profile.CpuTuning is null)
        ? null
        : string.Join(";", profile.GpuTuning
            .OrderBy(gpu => gpu.DeviceId, StringComparer.Ordinal)
            .Select(gpu => $"{gpu.DeviceId}:{string.Join(",", gpu.Values.OrderBy(v => v.Key, StringComparer.Ordinal).Select(v => $"{v.Key}={v.Value}"))}")
            .Append(profile.CpuTuning?.ToString() ?? ""));

    public MeasuringResult SetMeasuring(string? gameId, bool on)
    {
        var book = _sessions.Load(user);
        if (gameId is null)
        {
            _sessions.Save(user, book with { Settings = book.Settings with { EveryGame = on } });
            return new(true, on
                ? "Every game you play is measured again, from its next play."
                : "Measuring is off: no game is measured until you switch it back on. The play sessions kept so far stay.");
        }

        var off = book.Settings.GamesOff.Where(g => !SameGame(g, gameId));
        _sessions.Save(user, book with { Settings = book.Settings with { GamesOff = on ? [.. off] : [.. off, gameId] } });
        var name = NameOf(book, gameId);
        return new(true, on
            ? $"{name} is measured again from its next play."
            : $"{name} isn't measured any more. Its play sessions so far stay until you clear them.");
    }

    /// <summary>
    /// The game's name as its newest session has it, or as the session recorder has it while its first session runs,
    /// else the name of its .exe or folder.
    /// </summary>
    private string NameOf(SessionBook book, string gameId) =>
        book.Sessions.Where(s => SameGame(s.GameId, gameId)).MaxBy(s => s.StartedAt)?.Game
        ?? (_live.Playing(user) is { } playing && SameGame(playing.GameId, gameId) ? playing.Name : null)
        ?? Path.GetFileNameWithoutExtension(WinPath.FileName(gameId));

    public MeasuringResult ClearSessions(string gameId)
    {
        var book = _sessions.Load(user);
        var cleared = book.Sessions.Where(s => SameGame(s.GameId, gameId)).ToList();
        if (cleared.Count == 0)
            return new(false, "That game has no play sessions to clear.");
        _sessions.Save(user, book with
        {
            Sessions = [.. book.Sessions.Except(cleared)],
            Told = [.. book.Told.Where(t => !SameGame(t.GameId, gameId))],
        });
        foreach (var session in cleared.Where(s => s.FrameDetail))
            _sessions.DeleteFrames(user, session.Id);
        var game = cleared.MaxBy(s => s.StartedAt)!.Game;
        return new(true, cleared.Count == 1
            ? $"Cleared {game}'s play session. Its next play starts a new one."
            : $"Cleared {game}'s {cleared.Count} play sessions. Its next play starts afresh.");
    }

    public async Task<MeasuringResult> WatchLiveAsync(string gameId, IProgress<LiveReadout>? readouts = null, CancellationToken cancellation = default)
    {
        using var watch = _live.Watch(user, gameId);
        if (watch is null)
            return new(false, $"{NameOf(_sessions.Load(user), gameId)} isn't running now, so there is nothing live to show.");
        await foreach (var readout in watch.Readouts.ReadAllAsync(cancellation))
            readouts?.Report(readout);
        return new(true, $"{watch.Game} has closed, so its live readout has ended.");
    }

    private static SessionView View(PlaySession session) =>
        new(session.Id, session.StartedAt, session.EndedAt, session.Failure, session.Totals, session.FrameDetail)
        {
            Connection = session.Connection,
            Transfers = session.Transfers,
            // An ordinary session keeps the shared empty list, so two views of it compare equal.
            Marks = session.Marks.Count == 0 ? [] : session.Marks,
        };

    /// <summary>The session's frame times for its chart: the slowest frame of each stretch, so no spike is lost.</summary>
    private FrameTimeChart? Chart(PlaySession session)
    {
        if (!session.FrameDetail || _sessions.LoadFrames(user, session.Id) is not { Count: > 0 } frames)
            return null;
        var points = Math.Min(ChartPoints, frames.Count);
        var slowest = new List<double>(points);
        for (var point = 0; point < points; point++)
        {
            var slow = 0f;
            for (var i = point * frames.Count / points; i < (point + 1) * frames.Count / points; i++)
                slow = Math.Max(slow, frames[i]);
            slowest.Add(slow);
        }
        var sorted = frames.Order().ToList();
        var middle = sorted.Count / 2;
        var median = sorted.Count % 2 == 1 ? sorted[middle] : (sorted[middle - 1] + sorted[middle]) / 2;
        return new FrameTimeChart(slowest, median);
    }

    private static bool SameGame(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
