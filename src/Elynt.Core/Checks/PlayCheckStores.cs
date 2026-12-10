using System.Text.Json;
using System.Text.Json.Serialization;

namespace Elynt.Core.Checks;

/// <summary>What the checks that run during a game found in one game, after it closed.</summary>
/// <param name="Game">The game's name.</param>
/// <param name="PlayedAt">When the game closed.</param>
/// <param name="Outcomes">Each check's outcomes, by check id; a check that didn't fit this PC has none.</param>
public sealed record PlayCheckResults(string Game, DateTimeOffset PlayedAt, IReadOnlyDictionary<string, IReadOnlyList<CheckOutcome>> Outcomes)
{
    /// <summary>One check's outcomes in this game; none when it judged nothing.</summary>
    public IReadOnlyList<CheckOutcome> Of(string checkId) => Outcomes.TryGetValue(checkId, out var outcomes) ? outcomes : [];
}

/// <summary>
/// What the checks that run during a game found in the last game played on this PC. Whole-PC, like every finding, so
/// any administrator account sees them, whoever played.
/// </summary>
public interface IPlayCheckStore
{
    /// <summary>The last game's results, or null before any game has been judged.</summary>
    PlayCheckResults? Load();

    /// <summary>Keeps a game's results in place of the game's before it.</summary>
    void Save(PlayCheckResults results);
}

/// <summary>
/// The last game's results held in memory, forgotten when the Engine goes: the tests' store, and the Engine's when it
/// is given none.
/// </summary>
public sealed class InMemoryPlayCheckStore : IPlayCheckStore
{
    private readonly Lock _gate = new();
    private string? _json;

    // Round-trips through JSON so tests exercise the same serialization as the file store.
    public PlayCheckResults? Load()
    {
        lock (_gate)
            return _json is null ? null : PlayCheckJson.Deserialize(_json);
    }

    public void Save(PlayCheckResults results)
    {
        lock (_gate)
            _json = PlayCheckJson.Serialize(results);
    }
}

/// <summary>The last game's results in one JSON file, replaced atomically on every save.</summary>
public sealed class JsonFilePlayCheckStore(string path) : IPlayCheckStore
{
    public PlayCheckResults? Load()
    {
        if (!File.Exists(path))
            return null;
        try
        {
            return PlayCheckJson.Deserialize(File.ReadAllText(path));
        }
        catch (JsonException)
        {
            // A damaged file only forgets the last game's results; the next game checks again.
            return null;
        }
    }

    public void Save(PlayCheckResults results) => AtomicFile.Write(path, PlayCheckJson.Serialize(results));
}

internal static class PlayCheckJson
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static string Serialize(PlayCheckResults results) => JsonSerializer.Serialize(results, Options);

    public static PlayCheckResults? Deserialize(string json) => JsonSerializer.Deserialize<PlayCheckResults>(json, Options);
}
