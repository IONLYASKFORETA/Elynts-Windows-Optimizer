using Elynt.Core.Drivers;

namespace Elynt.Core.Tests;

/// <summary>
/// NVIDIA's driver settings database in memory, as NVAPI's DRS calls see it. The driver's own copy
/// (<see cref="SetInNvidiaApp"/>, <see cref="ValueIn"/>) is apart from the session the app reads and writes, which only
/// <see cref="Load"/> and <see cref="Save"/> move between, so an adapter that forgets to load first saves a stale
/// session over the NVIDIA app's change, and one that forgets to save changes nothing.
/// </summary>
public sealed class FakeNvidiaDrs : INvidiaDrs
{
    public const string Global = "Base Profile";

    /// <summary>The driver's own database: what NVIDIA's app shows and what games get.</summary>
    private Dictionary<string, Profile> _driver = new(StringComparer.OrdinalIgnoreCase) { [Global] = new() };
    private Dictionary<string, Profile> _session = new(StringComparer.OrdinalIgnoreCase) { [Global] = new() };

    /// <summary>The driver's built-in values, used where no profile has one: NVIDIA's documented defaults.</summary>
    public Dictionary<uint, uint> Defaults { get; } = new(NvidiaDrsSettings.Defaults);

    public string? UnavailableReason { get; set; }

    public int Saves { get; private set; }

    public void Load() => _session = Copy(_driver);

    public void Save()
    {
        _driver = Copy(_session);
        Saves++;
    }

    public string GlobalProfile() => Global;

    public string? FindApplication(string exePath) => Find(_session, exePath);

    public void AddApplication(string profile, string exePath)
    {
        if (!_session.TryGetValue(profile, out var found))
            _session[profile] = found = new();
        found.Apps.Add(exePath);
    }

    public void DeleteProfile(string profile)
    {
        if (profile == Global || !_session.Remove(profile))
            throw new InvalidOperationException($"NVAPI_PROFILE_NOT_FOUND: {profile}");
    }

    public int SettingCount(string profile) => Existing(profile).Values.Count;

    public NvidiaSetting? GetSetting(string profile, uint setting)
    {
        if (Existing(profile).Values.TryGetValue(setting, out var own))
            return new(own.Value, NvidiaSettingLocation.CurrentProfile, own.Predefined);
        if (profile != Global && _session[Global].Values.TryGetValue(setting, out var global))
            return new(global.Value, NvidiaSettingLocation.GlobalProfile, global.Predefined);
        return Defaults.TryGetValue(setting, out var value) ? new(value, NvidiaSettingLocation.Default, true) : null;
    }

    public void SetSetting(string profile, uint setting, uint value) => Existing(profile).Values[setting] = new(value, false);

    public void DeleteSetting(string profile, uint setting)
    {
        var found = Existing(profile);
        if (found.Values.TryGetValue(setting, out var own) && !own.Predefined)
            RestoreOrRemove(found, setting);
    }

    public void RestoreDefaultSetting(string profile, uint setting) => RestoreOrRemove(Existing(profile), setting);

    // ---- what NVIDIA's app and the driver do, straight to the driver's database ----

    /// <summary>The NVIDIA app sets a value and saves it, for all games or in the game's profile (made, not by the app, when it has none).</summary>
    public void SetInNvidiaApp(uint setting, uint value, string? game = null)
    {
        var profile = ProfileIn(_driver, game, "NVIDIA app");
        profile.Values[setting] = new(value, false);
    }

    /// <summary>A driver install that ships a profile for this game with NVIDIA's own value for a setting.</summary>
    public void Predefine(uint setting, uint value, string? game = null)
    {
        var profile = ProfileIn(_driver, game, "NVIDIA");
        profile.Values[setting] = new(value, true);
        profile.Shipped[setting] = value;
    }

    /// <summary>A driver install that resets every value set by hand, keeping NVIDIA's own profiles.</summary>
    public void DriverReinstalled()
    {
        foreach (var (name, profile) in _driver.ToList())
        {
            foreach (var (setting, value) in profile.Values.Where(v => !v.Value.Predefined).ToList())
                RestoreOrRemove(profile, setting);
            if (profile.Values.Count == 0 && name != Global && profile.Shipped.Count == 0)
                _driver.Remove(name);
        }
    }

    /// <summary>What the driver gives the game, or all games: the value in effect and where it comes from.</summary>
    public (uint? Value, string From) ValueIn(uint setting, string? game = null)
    {
        var profile = game is null ? Global : Find(_driver, game);
        if (profile is not null && _driver[profile].Values.TryGetValue(setting, out var own))
            return (own.Value, own.Predefined ? $"{profile} (NVIDIA's value)" : profile);
        if (_driver[Global].Values.TryGetValue(setting, out var global))
            return (global.Value, Global);
        return (Defaults.TryGetValue(setting, out var value) ? value : null, "driver default");
    }

    /// <summary>The driver's profile names, each with its programs.</summary>
    public IReadOnlyList<string> Profiles => _driver.Select(p => $"{p.Key} [{string.Join(", ", p.Value.Apps)}]").Order().ToList();

    /// <summary>Everything in the driver's database, for comparing before and after a change.</summary>
    public string Describe() => string.Join("; ", _driver.OrderBy(p => p.Key).Select(p =>
        $"{p.Key} [{string.Join(", ", p.Value.Apps)}] " +
        string.Join(" ", p.Value.Values.OrderBy(v => v.Key).Select(v => $"{v.Key:X8}={v.Value.Value}{(v.Value.Predefined ? "*" : "")}"))));

    private static void RestoreOrRemove(Profile profile, uint setting)
    {
        if (profile.Shipped.TryGetValue(setting, out var shipped))
            profile.Values[setting] = new(shipped, true);
        else
            profile.Values.Remove(setting);
    }

    private Profile Existing(string profile) =>
        _session.TryGetValue(profile, out var found) ? found : throw new InvalidOperationException($"NVAPI_PROFILE_NOT_FOUND: {profile}");

    private static Profile ProfileIn(Dictionary<string, Profile> database, string? game, string maker)
    {
        if (game is null)
            return database[Global];
        if (Find(database, game) is { } existing)
            return database[existing];
        var profile = new Profile();
        profile.Apps.Add(game);
        database[$"{maker}: {Path.GetFileName(game.Replace('\\', '/'))}"] = profile;
        return profile;
    }

    /// <summary>NVIDIA matches a program by its full path or, in its own profiles, by its file name.</summary>
    private static string? Find(Dictionary<string, Profile> database, string exePath) => database
        .FirstOrDefault(p => p.Value.Apps.Any(app => string.Equals(app, exePath, StringComparison.OrdinalIgnoreCase) ||
                                                     string.Equals(app, Path.GetFileName(exePath.Replace('\\', '/')), StringComparison.OrdinalIgnoreCase)))
        .Key;

    private static Dictionary<string, Profile> Copy(Dictionary<string, Profile> database) =>
        database.ToDictionary(p => p.Key, p => p.Value.Copy(), StringComparer.OrdinalIgnoreCase);

    private sealed record Entry(uint Value, bool Predefined);

    private sealed class Profile
    {
        public List<string> Apps { get; init; } = [];
        public Dictionary<uint, Entry> Values { get; init; } = [];
        /// <summary>NVIDIA's own values, which restoring the default puts back.</summary>
        public Dictionary<uint, uint> Shipped { get; init; } = [];

        public Profile Copy() => new() { Apps = [.. Apps], Values = new(Values), Shipped = new(Shipped) };
    }
}
