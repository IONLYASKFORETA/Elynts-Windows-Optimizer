using Elynt.Core.Drivers;

namespace Elynt.Core.Tests;

/// <summary>
/// Intel's 3D feature settings in memory, as IGCL's <c>ctlGetSupported3DCapabilities</c> and <c>ctlGetSet3DFeature</c>
/// see them: one value per feature for all games, and for each game, named by its .exe file name only, its own set of
/// values and a switch (<see cref="IntelIgclSettings.GlobalOrPerApp"/>) saying whether it uses them or the all-games
/// ones. A game's own values start at the driver's defaults. What each feature supports (per game, live) can be
/// changed by a test, as another driver or GPU would report it.
/// </summary>
public sealed class FakeIntel3dFeatures : IIntel3dFeatures
{
    private readonly Dictionary<uint, Intel3dFeature> _supported = new()
    {
        [IntelIgclSettings.FramePacing] = new(IntelIgclSettings.FramePacing, PerApp: true, LiveChange: true),
        [IntelIgclSettings.EnduranceGaming] = new(IntelIgclSettings.EnduranceGaming, PerApp: true, LiveChange: true),
        [IntelIgclSettings.FrameLimit] = new(IntelIgclSettings.FrameLimit, PerApp: true, LiveChange: true),
        [IntelIgclSettings.TextureFilteringQuality] = new(IntelIgclSettings.TextureFilteringQuality, PerApp: true, LiveChange: false),
        [IntelIgclSettings.GamingFlipModes] = new(IntelIgclSettings.GamingFlipModes, PerApp: true, LiveChange: false),
        [IntelIgclSettings.AdaptiveSyncPlus] = new(IntelIgclSettings.AdaptiveSyncPlus, PerApp: true, LiveChange: false),
        [IntelIgclSettings.GlobalOrPerApp] = new(IntelIgclSettings.GlobalOrPerApp, PerApp: true, LiveChange: false),
        [IntelIgclSettings.LowLatency] = new(IntelIgclSettings.LowLatency, PerApp: true, LiveChange: true),
        [IntelIgclSettings.PrebuiltShaderDownload] = new(IntelIgclSettings.PrebuiltShaderDownload, PerApp: false, LiveChange: false),
    };

    /// <summary>The driver's own value for each feature, for all games and for a game's own settings until one is set.</summary>
    public Dictionary<uint, uint> Defaults { get; } = new()
    {
        [IntelIgclSettings.FramePacing] = IntelIgclSettings.FramePacingOff,
        [IntelIgclSettings.EnduranceGaming] = 0,
        [IntelIgclSettings.FrameLimit] = 0,
        [IntelIgclSettings.TextureFilteringQuality] = IntelIgclSettings.TextureFilteringBalanced,
        [IntelIgclSettings.GamingFlipModes] = IntelIgclSettings.FlipModeGameDecides,
        [IntelIgclSettings.AdaptiveSyncPlus] = 0,
        [IntelIgclSettings.LowLatency] = 0,
        [IntelIgclSettings.PrebuiltShaderDownload] = 0,
    };

    private readonly Dictionary<uint, uint> _global = [];
    private readonly Dictionary<string, App> _apps = new(StringComparer.OrdinalIgnoreCase);

    public string? UnavailableReason { get; set; }

    /// <summary>Every call to <see cref="Set"/>, as "feature app=value", for checking the app key and the order of changes.</summary>
    public List<string> Sets { get; } = [];

    public IReadOnlyList<Intel3dFeature> Supported()
    {
        Available();
        return [.. _supported.Values.OrderBy(f => f.Feature)];
    }

    public uint Get(uint feature, string app)
    {
        Check(feature, app);
        if (feature == IntelIgclSettings.GlobalOrPerApp)
            return _apps.TryGetValue(app, out var choice) ? choice.Choice : IntelIgclSettings.UseGlobal;
        if (app.Length == 0)
            return _global.TryGetValue(feature, out var global) ? global : Defaults[feature];
        return _apps.TryGetValue(app, out var found) && found.Values.TryGetValue(feature, out var own) ? own : Defaults[feature];
    }

    public void Set(uint feature, string app, uint value)
    {
        Check(feature, app);
        Sets.Add($"{feature} {app}={value}");
        if (feature == IntelIgclSettings.GlobalOrPerApp)
            AppNamed(app).Choice = value;
        else if (app.Length == 0)
            _global[feature] = value;
        else
            AppNamed(app).Values[feature] = value;
    }

    // ---- what the driver reports, and what Intel Graphics Software does ----

    /// <summary>The driver says whether a change to the feature reaches a running game (CTL_3D_FEATURE_MISC_FLAG_LIVE_CHANGE).</summary>
    public void Live(uint feature, bool live) => _supported[feature] = _supported[feature] with { LiveChange = live };

    /// <summary>The driver says whether the feature can be set for one game (PerAppSupport).</summary>
    public void PerApp(uint feature, bool perApp) => _supported[feature] = _supported[feature] with { PerApp = perApp };

    /// <summary>A driver or GPU that doesn't offer the feature at all.</summary>
    public void Unsupported(uint feature) => _supported.Remove(feature);

    /// <summary>
    /// Intel Graphics Software sets a value for all games, or in a game's own settings, which the game then uses (its
    /// other values stay at what its own settings hold).
    /// </summary>
    public void SetInIntelApp(uint feature, uint value, string? game = null)
    {
        if (game is null)
        {
            _global[feature] = value;
            return;
        }
        var app = AppNamed(Path.GetFileName(game.Replace('\\', '/')));
        app.Choice = IntelIgclSettings.UsePerApp;
        app.Values[feature] = value;
    }

    /// <summary>Intel Graphics Software sends a game back to the settings for all games.</summary>
    public void UseGlobalInIntelApp(string game) => AppNamed(Path.GetFileName(game.Replace('\\', '/'))).Choice = IntelIgclSettings.UseGlobal;

    /// <summary>What the driver gives the game, or all games.</summary>
    public uint ValueIn(uint feature, string? game = null)
    {
        var app = game is null ? null : _apps.GetValueOrDefault(Path.GetFileName(game.Replace('\\', '/')));
        return app is { Choice: IntelIgclSettings.UsePerApp }
            ? app.Values.GetValueOrDefault(feature, Defaults[feature])
            : _global.GetValueOrDefault(feature, Defaults[feature]);
    }

    /// <summary>
    /// What the driver applies, for comparing before and after a change: every feature's value for all games, and for
    /// each game that uses its own settings, every value of those. A game's own values that it doesn't use change
    /// nothing, so they aren't listed.
    /// </summary>
    public string Describe() => string.Join("; ",
        new[] { "all games " + Values(f => _global.GetValueOrDefault(f, Defaults[f])) }.Concat(_apps
            .Where(a => a.Value.Choice == IntelIgclSettings.UsePerApp)
            .OrderBy(a => a.Key, StringComparer.OrdinalIgnoreCase)
            .Select(a => $"{a.Key} " + Values(f => a.Value.Values.GetValueOrDefault(f, Defaults[f])))));

    private string Values(Func<uint, uint> valueOf) =>
        string.Join(" ", Defaults.Keys.Where(_supported.ContainsKey).Order().Select(f => $"{f}={valueOf(f)}"));

    private void Available()
    {
        if (UnavailableReason is { } reason)
            throw new InvalidOperationException(reason);
    }

    /// <summary>IGCL refuses a feature the driver doesn't offer, a path where only a file name belongs, and a game's own value for a feature that has none.</summary>
    private void Check(uint feature, string app)
    {
        Available();
        if (!_supported.TryGetValue(feature, out var supported))
            throw new InvalidOperationException($"CTL_RESULT_ERROR_UNSUPPORTED_FEATURE: {feature}");
        if (app.Contains('\\') || app.Contains('/'))
            throw new InvalidOperationException($"CTL_RESULT_ERROR_INVALID_ARGUMENT: '{app}' is a path, not an application name");
        if (app.Length > 0 && !supported.PerApp)
            throw new InvalidOperationException($"CTL_RESULT_ERROR_UNSUPPORTED_FEATURE: {feature} for one application");
    }

    private App AppNamed(string name)
    {
        if (!_apps.TryGetValue(name, out var app))
            _apps[name] = app = new App();
        return app;
    }

    private sealed class App
    {
        public uint Choice { get; set; } = IntelIgclSettings.UseGlobal;
        public Dictionary<uint, uint> Values { get; } = [];
    }
}
