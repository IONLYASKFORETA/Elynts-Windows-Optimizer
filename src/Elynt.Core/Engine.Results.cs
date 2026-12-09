using Elynt.Core.Games;
using Elynt.Core.Measuring;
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
    /// Switches measuring on or off for one game, or with a null <paramref name="gameId"/> for every game. Play
    /// sessions already kept stay.
    /// </summary>
    MeasuringResult SetMeasuring(string? gameId, bool on);

    /// <summary>Deletes every play session of a game, with its frame detail.</summary>
    MeasuringResult ClearSessions(string gameId);
}

/// <summary>Play sessions: recording them as games run, and the Results page's commands.</summary>
public sealed partial class Engine
{
    /// <summary>Frame-by-frame detail is kept for this many of a game's newest sessions.</summary>
    public const int SessionsWithFrameDetail = 10;

    /// <summary>The frame-time chart shows at most this many points.</summary>
    private const int ChartPoints = 300;

    private readonly ISessionStore _sessions = sessions ?? new InMemorySessionStore();

    public MeasuredGame? MeasuredGameFor(string exePath)
    {
        if (GameOf(exePath) is not { } game)
            return null;
        // A game's id: its .exe, or its folder when its launcher gives no .exe (Steam, Battle.net).
        var id = game.ExePath ?? game.InstallPath;
        return _sessions.Load(user).Settings.Measures(id) ? new MeasuredGame(id, game.Name) : null;
    }

    public void SavePlaySession(PlaySession session, IReadOnlyList<float> frameTimesMs)
    {
        var book = _sessions.Load(user);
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
    }

    public ResultsList ListResults()
    {
        var book = _sessions.Load(user);
        var games = book.Sessions
            .GroupBy(s => s.GameId, StringComparer.OrdinalIgnoreCase)
            .Select(sessions => (Latest: sessions.MaxBy(s => s.StartedAt)!, Count: sessions.Count()))
            .OrderByDescending(game => game.Latest.StartedAt)
            .Select(game => new GameResult(game.Latest.GameId, game.Latest.Game, game.Count, View(game.Latest)))
            .ToList();
        return new ResultsList(book.Settings.EveryGame, games);
    }

    public GameReport GetGameReport(string gameId)
    {
        var book = _sessions.Load(user);
        var sessions = book.Sessions.Where(s => SameGame(s.GameId, gameId)).OrderByDescending(s => s.StartedAt).ToList();
        var measured = sessions.FirstOrDefault(s => s.Totals is not null);
        return new GameReport(gameId, NameOf(book, gameId), book.Settings.IsGameOn(gameId), book.Settings.EveryGame, [.. sessions.Select(View)])
        {
            LastMeasured = measured is null ? null : new SessionDetail(measured.Id, measured.Blocks, Chart(measured)),
        };
    }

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

    /// <summary>The game's name as its newest session has it, else the name of its .exe or folder.</summary>
    private static string NameOf(SessionBook book, string gameId) =>
        book.Sessions.Where(s => SameGame(s.GameId, gameId)).MaxBy(s => s.StartedAt)?.Game
        ?? Path.GetFileNameWithoutExtension(WinPath.FileName(gameId));

    public MeasuringResult ClearSessions(string gameId)
    {
        var book = _sessions.Load(user);
        var cleared = book.Sessions.Where(s => SameGame(s.GameId, gameId)).ToList();
        if (cleared.Count == 0)
            return new(false, "That game has no play sessions to clear.");
        _sessions.Save(user, book with { Sessions = [.. book.Sessions.Except(cleared)] });
        foreach (var session in cleared.Where(s => s.FrameDetail))
            _sessions.DeleteFrames(user, session.Id);
        var game = cleared.MaxBy(s => s.StartedAt)!.Game;
        return new(true, cleared.Count == 1
            ? $"Cleared {game}'s play session. Its next play starts a new one."
            : $"Cleared {game}'s {cleared.Count} play sessions. Its next play starts afresh.");
    }

    private static SessionView View(PlaySession session) =>
        new(session.Id, session.StartedAt, session.EndedAt, session.Failure, session.Totals, session.FrameDetail);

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
