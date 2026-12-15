using Elynt.Core.Drivers;

namespace Elynt.Core.Tests;

/// <summary>
/// AMD's 3D graphics settings in memory, as ADLX's <c>IADLX3DSettingsServices</c> sees them on one GPU: each feature's
/// switch and its own value (Anti-Lag's level, Wait for Vertical Refresh's mode, Frame Rate Target Control's frame
/// rate), with ADLX's own clash rules. Turning a feature on switches off the ones that can't be on with it, which keep
/// their own values for when they go back on: Anti-Lag and Chill, Chill and Boost, and Enhanced Sync and VSync, whose
/// switch follows its mode while Enhanced Sync is off. Every change, the app's own too, fires ADLX's settings-changed
/// event, which this counts.
/// </summary>
public sealed class FakeAdlx3dSettings : IAdlx3dSettings
{
    private readonly Dictionary<uint, (bool Enabled, int Value)> _features = new()
    {
        [AmdAdlxSettings.AntiLag] = (false, AmdAdlxSettings.AntiLagLevel),
        [AmdAdlxSettings.Chill] = (false, 0),
        [AmdAdlxSettings.Boost] = (false, 0),
        [AmdAdlxSettings.EnhancedSync] = (false, 0),
        // Its switch is worked out from its mode on every read.
        [AmdAdlxSettings.WaitForVerticalRefresh] = (false, AmdAdlxSettings.VsyncOffUnlessAppSpecifies),
        [AmdAdlxSettings.FrameRateTargetControl] = (false, 150),
    };

    public string? UnavailableReason { get; set; }

    public long ChangesReported { get; private set; }

    public Adlx3dFeature? Get(uint feature)
    {
        Available();
        if (!_features.TryGetValue(feature, out var state))
            return null;
        return feature == AmdAdlxSettings.WaitForVerticalRefresh
            ? new(VsyncOn(), state.Value)
            : new(state.Enabled, state.Value);
    }

    public void Set(uint feature, Adlx3dFeature state)
    {
        Available();
        if (!_features.ContainsKey(feature))
            throw new InvalidOperationException($"ADLX_NOT_SUPPORTED: feature {feature}");
        Change(feature, state.Enabled, state.Value);
    }

    // ---- what AMD Software does, and what the driver reports ----

    /// <summary>AMD Software changes a feature: its switch, and its own value when given.</summary>
    public void SetInAmdSoftware(uint feature, bool enabled, int? value = null) =>
        Change(feature, enabled, value ?? _features[feature].Value);

    /// <summary>A GPU or driver that doesn't support the feature (IsSupported false).</summary>
    public void Unsupported(uint feature) => _features.Remove(feature);

    /// <summary>Every feature as the driver reports it, for comparing before and after a change.</summary>
    public string Describe() => string.Join("; ", _features.Keys.Order().Select(feature => $"{feature}={Get(feature)}"));

    private void Change(uint feature, bool enabled, int value)
    {
        _features[feature] = (enabled, value);
        // ADLX's clash rules: the feature going on switches off the ones that can't be on with it.
        if (feature == AmdAdlxSettings.AntiLag && enabled)
            SwitchOff(AmdAdlxSettings.Chill);
        if (feature == AmdAdlxSettings.Chill && enabled)
        {
            SwitchOff(AmdAdlxSettings.AntiLag);
            SwitchOff(AmdAdlxSettings.Boost);
        }
        if (feature == AmdAdlxSettings.Boost && enabled)
            SwitchOff(AmdAdlxSettings.Chill);
        if (feature == AmdAdlxSettings.WaitForVerticalRefresh && value is AmdAdlxSettings.VsyncOnUnlessAppSpecifies or AmdAdlxSettings.VsyncAlwaysOn)
            SwitchOff(AmdAdlxSettings.EnhancedSync);
        ChangesReported++;
    }

    private void SwitchOff(uint feature)
    {
        if (_features.TryGetValue(feature, out var state))
            _features[feature] = state with { Enabled = false };
    }

    /// <summary>VSync is on when its mode turns it on and Enhanced Sync, which switches it off, isn't.</summary>
    private bool VsyncOn() =>
        _features[AmdAdlxSettings.WaitForVerticalRefresh].Value is AmdAdlxSettings.VsyncOnUnlessAppSpecifies or AmdAdlxSettings.VsyncAlwaysOn &&
        !(_features.TryGetValue(AmdAdlxSettings.EnhancedSync, out var enhanced) && enhanced.Enabled);

    private void Available()
    {
        if (UnavailableReason is { } reason)
            throw new InvalidOperationException(reason);
    }
}
