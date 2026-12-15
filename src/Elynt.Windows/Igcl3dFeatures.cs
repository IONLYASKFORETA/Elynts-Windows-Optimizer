using System.Runtime.InteropServices;
using Elynt.Core.Drivers;

namespace Elynt.Windows;

/// <summary>
/// For the driver settings: Intel's 3D features (what Intel Graphics Software sets for all games or one game) through
/// IGCL's <c>ctlGetSupported3DCapabilities</c> and <c>ctlGetSet3DFeature</c>, on the Intel card if there is one, else
/// the processor's own graphics. Only features whose value the bridge carries as one whole number are listed. A bridge
/// built before these calls (without <c>elynt_igcl_3d_features</c>) makes the settings unavailable instead of failing.
/// Not yet verified on real Intel hardware.
/// </summary>
public sealed partial class IgclGpuTuning : IIntel3dFeatures
{
    private const int NoIntelGraphics = 0x4000000D; // CTL_RESULT_ERROR_INVALID_NULL_HANDLE: the bridge found no Intel graphics

    /// <summary>More than IGCL's whole ctl_3d_feature_t list.</summary>
    private const int MostFeatures = 64;

    private string? _settingsUnavailable;
    private bool _settingsChecked;

    string? IIntel3dFeatures.UnavailableReason
    {
        get
        {
            lock (_gate)
            {
                return SettingsProblem();
            }
        }
    }

    IReadOnlyList<Intel3dFeature> IIntel3dFeatures.Supported()
    {
        lock (_gate)
        {
            Usable();
            return ReadFeatures();
        }
    }

    uint IIntel3dFeatures.Get(uint feature, string app)
    {
        lock (_gate)
        {
            Usable();
            Check3d(elynt_igcl_3d_get((int)feature, app, out var value), $"read its setting {feature}");
            return value;
        }
    }

    void IIntel3dFeatures.Set(uint feature, string app, uint value)
    {
        lock (_gate)
        {
            Usable();
            Check3d(elynt_igcl_3d_set((int)feature, app, value), $"change its setting {feature} to {value}");
        }
    }

    /// <summary>Once the settings are known to be unavailable, every call says why, rather than failing some other way.</summary>
    private void Usable()
    {
        if (SettingsProblem() is { } problem)
            throw new InvalidOperationException(problem);
    }

    /// <summary>Why the settings can't be used, from the bridge's start and one look at what the driver offers. Call holding the gate.</summary>
    private string? SettingsProblem()
    {
        if (!_settingsChecked && _initialized)
        {
            try
            {
                ReadFeatures();
            }
            catch (EntryPointNotFoundException)
            {
                _settingsUnavailable = "Intel's driver settings can't be changed: the app's bridge to Intel's driver is too old. They work once the bridge is rebuilt.";
            }
            catch (InvalidOperationException ex)
            {
                _settingsUnavailable = ex.Message;
            }
        }
        _settingsChecked = true;
        return _initialized ? _settingsUnavailable : _settingsUnavailable ?? "Intel's driver settings can't be changed on this PC.";
    }

    private List<Intel3dFeature> ReadFeatures()
    {
        var features = new NativeFeature3d[MostFeatures];
        var result = elynt_igcl_3d_features(features, features.Length, out var count);
        if (result == NoIntelGraphics)
            throw new InvalidOperationException("This PC has no Intel graphics whose driver settings the app can change.");
        Check3d(result, "list its settings");
        return [.. features.Take(count)
            .Where(feature => feature.Carried != 0)
            .Select(feature => new Intel3dFeature((uint)feature.Feature, feature.PerApp != 0, feature.LiveChange != 0))];
    }

    private static void Check3d(int result, string what)
    {
        switch (result)
        {
            case 0:
                return;
            case NotSupported:
                throw new InvalidOperationException($"Intel's driver on this PC doesn't support this: it couldn't {what}.");
            default:
                throw new InvalidOperationException($"Intel's driver couldn't {what} (IGCL code 0x{result:X}).");
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeFeature3d
    {
        public int Feature;
        public int PerApp;
        public int LiveChange;
        public int Carried;
    }

    [LibraryImport(Bridge)]
    private static partial int elynt_igcl_3d_features([Out] NativeFeature3d[] features, int capacity, out int count);

    [LibraryImport(Bridge, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int elynt_igcl_3d_get(int feature, string app, out uint value);

    [LibraryImport(Bridge, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int elynt_igcl_3d_set(int feature, string app, uint value);
}
