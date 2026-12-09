using Elynt.Core.Games;

namespace Elynt.Core.Drivers;

/// <summary>One 3D feature as Intel's driver reports it on this PC (one <c>ctl_3d_feature_details_t</c>).</summary>
/// <param name="Feature">Its <c>ctl_3d_feature_t</c> number, as in <see cref="IntelIgclSettings"/>.</param>
/// <param name="PerApp">It can be set for one game (PerAppSupport).</param>
/// <param name="LiveChange">A change reaches a game that is already running (CTL_3D_FEATURE_MISC_FLAG_LIVE_CHANGE).</param>
public sealed record Intel3dFeature(uint Feature, bool PerApp, bool LiveChange);

/// <summary>
/// Intel's 3D feature settings through IGCL (<c>ctlGetSupported3DCapabilities</c>, <c>ctlGetSet3DFeature</c>): what
/// Intel Graphics Software sets for all games or for one game. A game is named by its .exe file name only, never its
/// path, and an empty name means all games. Each value is one whole number: a switch 0 or 1, a number as it is (0 when
/// off), a choice its enum value, and the two features with their own structures as <see cref="IntelIgclSettings"/>
/// says.
/// </summary>
public interface IIntel3dFeatures
{
    /// <summary>Why Intel's driver settings can't be used on this PC (no Intel driver, or it didn't start), or null when they can.</summary>
    string? UnavailableReason { get; }

    /// <summary>The features this PC's Intel driver offers, as it reports them now.</summary>
    IReadOnlyList<Intel3dFeature> Supported();

    /// <summary>One feature's value, for all games (<paramref name="app"/> empty) or in one game's own settings.</summary>
    uint Get(uint feature, string app);

    /// <summary>Sets one feature's value, for all games (<paramref name="app"/> empty) or in one game's own settings.</summary>
    void Set(uint feature, string app, uint value);
}

/// <summary>
/// Intel's driver settings for the driver setting step. For all games it reads and sets Intel's global value. For one
/// game it uses the game's own settings, which Intel keeps by .exe file name: a game that uses the settings for all
/// games is switched to its own, starting from the values for all games so nothing else changes for it. Undo puts
/// back the value read before, and a game goes back to the settings for all games once none of its own values differ.
/// </summary>
public sealed class IntelDriverSettings(IIntel3dFeatures features) : IDriverSettings
{
    private const string AllGames = "";

    // One driver for every connection: a game's switch to its own settings and its values change together.
    private readonly Lock _gate = new();

    public GpuVendor Vendor => GpuVendor.Intel;

    public string? UnavailableReason => features.UnavailableReason;

    public DriverSettingState Read(uint setting, string? game)
    {
        lock (_gate)
        {
            if (game is null)
                return new(features.Get(setting, AllGames), DriverSettingSource.Set);
            var app = AppName(game);
            return UsesOwnSettings(app)
                ? new(features.Get(setting, app), DriverSettingSource.Set)
                // A game on the settings for all games runs with those.
                : new(features.Get(setting, AllGames), DriverSettingSource.Inherited);
        }
    }

    public void Write(uint setting, string? game, uint value)
    {
        lock (_gate)
        {
            if (game is null)
            {
                features.Set(setting, AllGames, value);
                return;
            }
            var app = AppName(game);
            if (!UsesOwnSettings(app))
            {
                // Its own settings start from the values for all games, so only this one changes for it.
                foreach (var feature in OwnSettings())
                    features.Set(feature, app, features.Get(feature, AllGames));
                features.Set(IntelIgclSettings.GlobalOrPerApp, app, IntelIgclSettings.UsePerApp);
            }
            features.Set(setting, app, value);
        }
    }

    public void Restore(uint setting, string? game, DriverSettingState before)
    {
        lock (_gate)
        {
            if (game is null)
            {
                if (before.Value is { } global)
                    features.Set(setting, AllGames, global);
                return;
            }
            var app = AppName(game);
            if (!UsesOwnSettings(app))
                return;
            // A game that used the settings for all games gets their value back, as it had before.
            if ((before.Source == DriverSettingSource.Inherited ? features.Get(setting, AllGames) : before.Value) is { } value)
                features.Set(setting, app, value);
            // Once none of its own values differ, it goes back to the settings for all games, so later changes to those
            // reach it again. The driver can't say who turned its own settings on, and the game runs the same either way.
            if (HasSwitch() && OwnSettings().All(feature => features.Get(feature, app) == features.Get(feature, AllGames)))
                features.Set(IntelIgclSettings.GlobalOrPerApp, app, IntelIgclSettings.UseGlobal);
        }
    }

    public string? WhyNotOffered(uint setting, string? game)
    {
        if (Offered(setting) is not { } feature)
            return "Intel's graphics driver on this PC doesn't offer this setting.";
        return game is not null && !feature.PerApp
            ? "Intel's graphics driver on this PC can set this for all games only, not for one game."
            : null;
    }

    public bool ChangesLive(uint setting) => Offered(setting)?.LiveChange == true;

    /// <summary>The feature as the driver reports it now, or null when it isn't offered or the driver can't say. Never throws.</summary>
    private Intel3dFeature? Offered(uint setting)
    {
        try
        {
            return features.Supported().FirstOrDefault(feature => feature.Feature == setting);
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>IGCL names a game by its .exe file name only.</summary>
    private static string AppName(string game) => WinPath.FileName(game);

    /// <summary>
    /// Whether the game uses its own settings. A driver without the switch between a game's own settings and all
    /// games' is taken to use a game's own values whenever it has them.
    /// </summary>
    private bool UsesOwnSettings(string app) =>
        !HasSwitch() || features.Get(IntelIgclSettings.GlobalOrPerApp, app) == IntelIgclSettings.UsePerApp;

    private bool HasSwitch() => Offered(IntelIgclSettings.GlobalOrPerApp) is not null;

    /// <summary>The features a game can have its own value for, the switch between its own and all games' settings aside.</summary>
    private IEnumerable<uint> OwnSettings() => features.Supported()
        .Where(feature => feature.PerApp && feature.Feature != IntelIgclSettings.GlobalOrPerApp)
        .Select(feature => feature.Feature);
}
