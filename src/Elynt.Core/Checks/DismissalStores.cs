using System.Text.Json;

namespace Elynt.Core.Checks;

/// <summary>
/// The findings dismissed as "This is on purpose", each with the reading it was dismissed at. Dismissals belong to
/// the PC, not to one account: findings are whole-PC, so any administrator account sees the same ones.
/// </summary>
public interface IDismissalStore
{
    /// <summary>Each dismissed row's key, and the fingerprint of the reading it was dismissed at.</summary>
    IReadOnlyDictionary<string, string> Load();

    void Dismiss(string key, string fingerprint);

    /// <summary>Forgets a dismissal, so the finding shows again.</summary>
    void ShowAgain(string key);
}

/// <summary>
/// The dismissals held in memory, forgotten when the Engine goes: the tests' store, and the Engine's when it is given
/// none.
/// </summary>
public sealed class InMemoryDismissalStore : IDismissalStore
{
    private readonly Dictionary<string, string> _dismissed = [];
    private readonly Lock _gate = new();

    public IReadOnlyDictionary<string, string> Load()
    {
        lock (_gate)
            return new Dictionary<string, string>(_dismissed);
    }

    public void Dismiss(string key, string fingerprint)
    {
        lock (_gate)
            _dismissed[key] = fingerprint;
    }

    public void ShowAgain(string key)
    {
        lock (_gate)
            _dismissed.Remove(key);
    }
}

/// <summary>The PC's dismissals in one JSON file, read once and replaced atomically on every change.</summary>
public sealed class JsonFileDismissalStore(string path) : IDismissalStore
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    private readonly Lock _gate = new();
    private Dictionary<string, string>? _dismissed;

    public IReadOnlyDictionary<string, string> Load()
    {
        lock (_gate)
            return new Dictionary<string, string>(Dismissed());
    }

    public void Dismiss(string key, string fingerprint)
    {
        lock (_gate)
        {
            Dismissed()[key] = fingerprint;
            AtomicFile.Write(path, JsonSerializer.Serialize(_dismissed, Options));
        }
    }

    public void ShowAgain(string key)
    {
        lock (_gate)
        {
            if (Dismissed().Remove(key))
                AtomicFile.Write(path, JsonSerializer.Serialize(_dismissed, Options));
        }
    }

    private Dictionary<string, string> Dismissed()
    {
        if (_dismissed is not null)
            return _dismissed;
        try
        {
            _dismissed = File.Exists(path)
                ? JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path), Options) ?? []
                : [];
        }
        catch (JsonException)
        {
            // A damaged file only brings dismissed findings back; the user can dismiss them again.
            _dismissed = [];
        }
        return _dismissed;
    }
}
