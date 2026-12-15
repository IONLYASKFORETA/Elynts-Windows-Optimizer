namespace Elynt.Core.Drivers;

/// <summary>One AMD 3D feature as the driver holds it.</summary>
/// <param name="Enabled">Its switch (IsEnabled). For Wait for Vertical Refresh the driver works it out from the mode.</param>
/// <param name="Value">
/// Its own value: Anti-Lag's level, Wait for Vertical Refresh's mode or Frame Rate Target Control's frame rate; 0 for
/// a feature whose own values the app leaves alone (Chill, Boost, Enhanced Sync).
/// </param>
public sealed record Adlx3dFeature(bool Enabled, int Value = 0);

/// <summary>
/// AMD's 3D graphics settings through ADLX (<c>IADLX3DSettingsServices</c>), on the PC's AMD graphics card, else its
/// processor's own Radeon graphics: what AMD Software's global graphics settings set for every game. ADLX has no
/// settings for one game. Features are numbered as in <see cref="AmdAdlxSettings"/>.
/// </summary>
public interface IAdlx3dSettings
{
    /// <summary>Why AMD's driver settings can't be used on this PC (no AMD driver, or an old bridge), or null when they can.</summary>
    string? UnavailableReason { get; }

    /// <summary>The feature as the driver holds it now, or null when this GPU doesn't support it (IsSupported).</summary>
    Adlx3dFeature? Get(uint feature);

    /// <summary>
    /// Sets the feature's own value and its switch. Wait for Vertical Refresh only takes its mode: the driver works out
    /// its switch. Turning a feature on makes the driver switch off the ones that can't be on with it.
    /// </summary>
    void Set(uint feature, Adlx3dFeature state);

    /// <summary>How many times ADLX's settings-changed event has fired, for a change by anyone, since the app started listening.</summary>
    long ChangesReported { get; }
}

/// <summary>
/// AMD's driver settings for the driver setting step: for all games only, as ADLX has no settings for one game. Each
/// value is a feature's switch and own value (<see cref="AmdAdlxSettings.Value"/>). Undo writes back only what differs
/// from what was read before, so the driver isn't told to change what it already holds.
/// </summary>
public sealed class AmdDriverSettings(IAdlx3dSettings adlx) : IDriverSettings
{
    // One driver for every connection: a feature's value and switch change together.
    private readonly Lock _gate = new();

    public GpuVendor Vendor => GpuVendor.Amd;

    public string? UnavailableReason => adlx.UnavailableReason;

    public long ChangesReported => adlx.ChangesReported;

    public DriverSettingState Read(uint setting, string? game)
    {
        lock (_gate)
        {
            var feature = adlx.Get(setting) ?? throw new InvalidOperationException(NotOffered);
            return new(AmdAdlxSettings.Value(feature.Enabled, feature.Value), DriverSettingSource.Set);
        }
    }

    public void Write(uint setting, string? game, uint value)
    {
        lock (_gate)
        {
            adlx.Set(setting, AmdAdlxSettings.Feature(value));
        }
    }

    public void Restore(uint setting, string? game, DriverSettingState before)
    {
        lock (_gate)
        {
            if (before.Value is { } value && Read(setting, game) != before)
                adlx.Set(setting, AmdAdlxSettings.Feature(value));
        }
    }

    /// <summary>ADLX has no settings for one game, and a GPU can lack a feature (IsSupported). Never throws.</summary>
    public string? WhyNotOffered(uint setting, string? game)
    {
        if (game is not null)
            return "AMD's driver library has no settings for one game: set a game's own value in AMD Software.";
        try
        {
            lock (_gate)
            {
                return adlx.Get(setting) is null ? NotOffered : null;
            }
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    /// <summary>ADLX's own list of features that can't be on together (I3DSettings.h), less those this GPU lacks.</summary>
    public IReadOnlyList<uint> Clashes(uint setting) => [.. ClashGroup(setting).Where(feature => WhyNotOffered(feature, game: null) is null)];

    private static uint[] ClashGroup(uint setting) => setting switch
    {
        AmdAdlxSettings.AntiLag => [AmdAdlxSettings.Chill],
        AmdAdlxSettings.Chill => [AmdAdlxSettings.AntiLag, AmdAdlxSettings.Boost],
        AmdAdlxSettings.Boost => [AmdAdlxSettings.Chill],
        AmdAdlxSettings.EnhancedSync => [AmdAdlxSettings.WaitForVerticalRefresh],
        AmdAdlxSettings.WaitForVerticalRefresh => [AmdAdlxSettings.EnhancedSync],
        _ => [],
    };

    /// <summary>
    /// A value that turns its feature on switches the clashing one off, and ADLX says a feature switched off that way
    /// keeps its own values for when it goes back on.
    /// </summary>
    public DriverSettingState AfterClash(uint clashing, DriverSettingState before, uint setting, uint value) =>
        AmdAdlxSettings.Feature(value).Enabled && before.Value is { } was ? before with { Value = was & ~1u } : before;

    private const string NotOffered = "AMD's graphics driver on this PC doesn't offer this setting.";
}
