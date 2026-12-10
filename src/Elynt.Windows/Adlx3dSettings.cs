using System.Runtime.InteropServices;
using Elynt.Core.Drivers;

namespace Elynt.Windows;

/// <summary>
/// For the driver settings: AMD's 3D graphics settings (what AMD Software's global graphics settings set for every game)
/// through ADLX's <c>IADLX3DSettingsServices</c>, on the AMD graphics card if there is one, else the processor's own
/// Radeon graphics. The bridge counts ADLX's settings-changed events, which this reads. A bridge built before these
/// calls (without <c>elynt_adlx_3d_get</c>) makes the settings unavailable instead of failing. Not yet verified on real
/// AMD hardware.
/// </summary>
public sealed partial class AdlxGpuTuning : IAdlx3dSettings
{
    private string? _settingsUnavailable;
    private bool _settingsChecked;

    string? IAdlx3dSettings.UnavailableReason
    {
        get
        {
            lock (_gate)
            {
                return SettingsProblem();
            }
        }
    }

    Adlx3dFeature? IAdlx3dSettings.Get(uint feature)
    {
        lock (_gate)
        {
            SettingsUsable();
            Check3d(elynt_adlx_3d_get((int)feature, out var setting), $"read its setting {feature}");
            return setting.Supported == 0 ? null : new Adlx3dFeature(setting.Enabled != 0, setting.Value);
        }
    }

    void IAdlx3dSettings.Set(uint feature, Adlx3dFeature state)
    {
        lock (_gate)
        {
            SettingsUsable();
            Check3d(elynt_adlx_3d_set((int)feature, state.Enabled ? 1 : 0, state.Value), $"change its setting {feature}");
        }
    }

    /// <summary>None while the settings can't be used, or when the bridge can't say.</summary>
    long IAdlx3dSettings.ChangesReported
    {
        get
        {
            lock (_gate)
            {
                return SettingsProblem() is null && elynt_adlx_3d_changes(out var count) == 0 ? count : 0;
            }
        }
    }

    /// <summary>Once the settings are known to be unavailable, every call says why, rather than failing some other way.</summary>
    private void SettingsUsable()
    {
        if (SettingsProblem() is { } problem)
            throw new InvalidOperationException(problem);
    }

    /// <summary>Why the settings can't be used, from the bridge's start and one read. Call holding the gate.</summary>
    private string? SettingsProblem()
    {
        if (!_settingsChecked && _initialized)
        {
            try
            {
                _settingsUnavailable = elynt_adlx_3d_get((int)AmdAdlxSettings.AntiLag, out _) switch
                {
                    0 => null,
                    AdlxNotSupported => "This PC has no AMD graphics whose driver settings the app can change.",
                    var code => $"AMD's driver settings can't be changed: AMD's driver didn't open them (AMD's error code {code}).",
                };
            }
            catch (EntryPointNotFoundException)
            {
                _settingsUnavailable =
                    "AMD's driver settings can't be changed: the app's bridge to AMD's driver is too old. They work once the bridge is rebuilt.";
            }
        }
        _settingsChecked = true;
        return _initialized ? _settingsUnavailable : _settingsUnavailable ?? "AMD's driver settings can't be changed on this PC.";
    }

    private static void Check3d(int result, string what)
    {
        switch (result)
        {
            case 0:
                return;
            case AdlxNotSupported:
                throw new InvalidOperationException($"AMD's driver on this PC doesn't support this: it couldn't {what}.");
            default:
                throw new InvalidOperationException($"AMD's driver couldn't {what} (AMD's error code {result}).");
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeSetting3d
    {
        public int Supported;
        public int Enabled;
        public int Value;
    }

    [LibraryImport(Bridge)]
    private static partial int elynt_adlx_3d_get(int feature, out NativeSetting3d setting);

    [LibraryImport(Bridge)]
    private static partial int elynt_adlx_3d_set(int feature, int enabled, int value);

    [LibraryImport(Bridge)]
    private static partial int elynt_adlx_3d_changes(out long count);
}
