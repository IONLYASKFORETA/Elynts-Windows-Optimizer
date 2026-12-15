using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Elynt.Core.Measuring;

/// <summary>One account's measuring switches and the summary of every play session it kept, oldest first.</summary>
public sealed record SessionBook(MeasuringSettings Settings, IReadOnlyList<PlaySession> Sessions)
{
    public static SessionBook Empty { get; } = new(MeasuringSettings.Default, []);

    /// <summary>
    /// The verdict a tray note last told for each game, kept with the sessions so a restarted service doesn't tell it
    /// again.
    /// </summary>
    public IReadOnlyList<ToldVerdict> Told { get; init; } = [];

    /// <summary>
    /// The newest spot test of each game, the running one among them, kept with the play sessions so a test carries on
    /// after a restart and the sessions it ran in are left out of before-and-after.
    /// </summary>
    public IReadOnlyList<SpotTest> SpotTests { get; init; } = [];
}

/// <summary>The verdict a tray note told for a game's newest before-and-after.</summary>
/// <param name="ChangedBy">Which before-and-after: its <see cref="Comparison.ChangedBy"/>.</param>
public sealed record ToldVerdict(string GameId, DateTimeOffset ChangedBy, Verdict Verdict);

/// <summary>
/// Holds each account's play sessions: a summary of every session (its measured minutes), and frame-by-frame detail
/// (frame times, in ms) for the sessions that keep it.
/// </summary>
public interface ISessionStore
{
    SessionBook Load(string user);

    void Save(string user, SessionBook book);

    /// <summary>A session's frame times, or null when none are kept for it.</summary>
    IReadOnlyList<float>? LoadFrames(string user, Guid session);

    void SaveFrames(string user, Guid session, IReadOnlyList<float> frameTimesMs);

    void DeleteFrames(string user, Guid session);
}

/// <summary>
/// Each account's play sessions and frame times held in memory, forgotten when the Engine goes: the tests' store, and
/// the Engine's when it is given none.
/// </summary>
public sealed class InMemorySessionStore : ISessionStore
{
    private readonly Dictionary<string, string> _books = new();
    private readonly Dictionary<(string, Guid), float[]> _frames = new();
    private readonly Lock _gate = new();

    // Round-trips through JSON so tests exercise the same serialization as the file store.
    public SessionBook Load(string user)
    {
        lock (_gate)
            return _books.TryGetValue(user, out var json) ? SessionJson.Deserialize(json) : SessionBook.Empty;
    }

    public void Save(string user, SessionBook book)
    {
        lock (_gate)
            _books[user] = SessionJson.Serialize(book);
    }

    public IReadOnlyList<float>? LoadFrames(string user, Guid session)
    {
        lock (_gate)
            return _frames.TryGetValue((user, session), out var frames) ? frames : null;
    }

    public void SaveFrames(string user, Guid session, IReadOnlyList<float> frameTimesMs)
    {
        lock (_gate)
            _frames[(user, session)] = [.. frameTimesMs];
    }

    public void DeleteFrames(string user, Guid session)
    {
        lock (_gate)
            _frames.Remove((user, session));
    }
}

/// <summary>
/// A folder per account: its sessions in one JSON file, replaced atomically on every save, and each kept session's
/// frame times in a file of its own (4-byte floats, about 3 MB an hour at 200 FPS).
/// </summary>
public sealed class JsonFileSessionStore(string folder) : ISessionStore
{
    public SessionBook Load(string user)
    {
        var path = Path.Combine(FolderFor(user), "sessions.json");
        if (!File.Exists(path))
            return SessionBook.Empty;
        try
        {
            return SessionJson.Deserialize(File.ReadAllText(path));
        }
        catch (JsonException)
        {
            return SessionBook.Empty;
        }
    }

    public void Save(string user, SessionBook book) =>
        AtomicFile.Write(Path.Combine(FolderFor(user), "sessions.json"), SessionJson.Serialize(book));

    public IReadOnlyList<float>? LoadFrames(string user, Guid session)
    {
        var path = FramesPath(user, session);
        if (!File.Exists(path))
            return null;
        var bytes = File.ReadAllBytes(path);
        return MemoryMarshal.Cast<byte, float>(bytes.AsSpan(0, bytes.Length - bytes.Length % sizeof(float))).ToArray();
    }

    public void SaveFrames(string user, Guid session, IReadOnlyList<float> frameTimesMs)
    {
        var frames = frameTimesMs.ToArray();
        AtomicFile.Write(FramesPath(user, session), MemoryMarshal.AsBytes(frames.AsSpan()));
    }

    public void DeleteFrames(string user, Guid session) => File.Delete(FramesPath(user, session));

    // A SID is safe as a folder name; anything else is stripped to letters, digits and dashes.
    private string FolderFor(string user) =>
        Path.Combine(folder, new string(user.Where(c => char.IsLetterOrDigit(c) || c == '-').ToArray()));

    private string FramesPath(string user, Guid session) => Path.Combine(FolderFor(user), "frames", $"{session:N}.bin");
}

internal static class SessionJson
{
    private static readonly JsonSerializerOptions Options = new()
    {
        Converters = { new JsonStringEnumConverter() },
    };

    public static string Serialize(SessionBook book) => JsonSerializer.Serialize(book, Options);

    public static SessionBook Deserialize(string json) => JsonSerializer.Deserialize<SessionBook>(json, Options) ?? SessionBook.Empty;
}
