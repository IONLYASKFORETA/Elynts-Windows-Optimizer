namespace Elynt.Core.Drivers;

/// <summary>Where an NVIDIA setting's value comes from, as NVAPI's NVDRS_SETTING_LOCATION says.</summary>
public enum NvidiaSettingLocation
{
    /// <summary>On the profile that was read.</summary>
    CurrentProfile,
    GlobalProfile,
    BaseProfile,
    /// <summary>The driver's own default: no profile has a value.</summary>
    Default,
}

/// <summary>One DWORD setting read from an NVIDIA driver profile (NVAPI's NVDRS_SETTING).</summary>
/// <param name="IsPredefined">The value on the profile is NVIDIA's own predefined one rather than a user value.</param>
public sealed record NvidiaSetting(uint Value, NvidiaSettingLocation Location, bool IsPredefined);

/// <summary>
/// NVIDIA's driver settings database through NVAPI's DRS calls, as one session: the profiles the NVIDIA app and
/// NVIDIA Control Panel change. Reads and writes go to the session; <see cref="Load"/> and <see cref="Save"/> move it
/// to and from the driver. Profiles are named by their profile name.
/// </summary>
public interface INvidiaDrs
{
    /// <summary>Why NVAPI can't be used on this PC (no NVIDIA driver, or it didn't start), or null when it can.</summary>
    string? UnavailableReason { get; }

    /// <summary>Reads the driver's settings into the session, dropping anything not saved (NvAPI_DRS_LoadSettings).</summary>
    void Load();

    /// <summary>Writes the whole session back to the driver (NvAPI_DRS_SaveSettings).</summary>
    void Save();

    /// <summary>The profile the global settings change (NvAPI_DRS_GetCurrentGlobalProfile).</summary>
    string GlobalProfile();

    /// <summary>The profile the driver applies to this .exe, or null when it has none (NvAPI_DRS_FindApplicationByName).</summary>
    string? FindApplication(string exePath);

    /// <summary>Adds the .exe to the named profile, making the profile first when there is none.</summary>
    void AddApplication(string profile, string exePath);

    void DeleteProfile(string profile);

    /// <summary>How many settings the profile holds, NVIDIA's predefined ones included.</summary>
    int SettingCount(string profile);

    /// <summary>The setting as the profile sees it, or null when the driver has no value for it anywhere.</summary>
    NvidiaSetting? GetSetting(string profile, uint setting);

    void SetSetting(string profile, uint setting, uint value);

    /// <summary>Removes the profile's own value, so it inherits again (NvAPI_DRS_DeleteProfileSetting). Nothing to remove is fine.</summary>
    void DeleteSetting(string profile, uint setting);

    /// <summary>Puts back NVIDIA's predefined value on the profile (NvAPI_DRS_RestoreProfileDefaultSetting).</summary>
    void RestoreDefaultSetting(string profile, uint setting);
}

/// <summary>
/// NVIDIA's driver settings for the driver setting step, following the research's undo recipe: load fresh before each
/// change and save just after, put back the value, the inherited state or NVIDIA's predefined value, and delete a game
/// profile only when the app made it and nothing is left on it.
/// </summary>
public sealed class NvidiaDriverSettings(INvidiaDrs drs) : IDriverSettings
{
    /// <summary>The start of every game profile's name the app makes, which is how it knows the profile is its own.</summary>
    public const string ProfilePrefix = "Elynt's Windows Optimizer: ";

    // One DRS session serves every connection, and a load in the middle of another's change would drop it.
    private readonly Lock _gate = new();

    public GpuVendor Vendor => GpuVendor.Nvidia;

    public string? UnavailableReason => drs.UnavailableReason;

    public DriverSettingState Read(uint setting, string? game)
    {
        lock (_gate)
        {
            drs.Load();
            if (game is not null && drs.FindApplication(game) is null)
                // A game with no profile runs with the global settings.
                return new(drs.GetSetting(drs.GlobalProfile(), setting)?.Value, DriverSettingSource.Inherited);
            return drs.GetSetting(game is null ? drs.GlobalProfile() : drs.FindApplication(game)!, setting) switch
            {
                null => new(null, DriverSettingSource.Inherited),
                { Location: NvidiaSettingLocation.CurrentProfile, IsPredefined: false } read => new(read.Value, DriverSettingSource.Set),
                { Location: NvidiaSettingLocation.CurrentProfile } read => new(read.Value, DriverSettingSource.Predefined),
                var read => new(read.Value, DriverSettingSource.Inherited),
            };
        }
    }

    public void Write(uint setting, string? game, uint value)
    {
        lock (_gate)
        {
            drs.Load();
            var profile = game is null ? drs.GlobalProfile() : drs.FindApplication(game) ?? NewProfileFor(game);
            drs.SetSetting(profile, setting, value);
            drs.Save();
        }
    }

    public void Restore(uint setting, string? game, DriverSettingState before)
    {
        lock (_gate)
        {
            drs.Load();
            var profile = game is null ? drs.GlobalProfile() : drs.FindApplication(game);
            // A game left with no profile has nothing of the app's on it.
            if (profile is null)
                return;
            switch (before)
            {
                case { Source: DriverSettingSource.Set, Value: { } value }:
                    drs.SetSetting(profile, setting, value);
                    break;
                case { Source: DriverSettingSource.Predefined }:
                    drs.RestoreDefaultSetting(profile, setting);
                    break;
                default:
                    drs.DeleteSetting(profile, setting);
                    break;
            }
            if (game is not null && profile.StartsWith(ProfilePrefix, StringComparison.Ordinal) && drs.SettingCount(profile) == 0)
                drs.DeleteProfile(profile);
            drs.Save();
        }
    }

    private string NewProfileFor(string game)
    {
        var profile = ProfilePrefix + game;
        drs.AddApplication(profile, game);
        return profile;
    }
}
