namespace Elynt.Core.Drivers;

/// <summary>
/// The AMD 3D settings the app reads and changes, numbered as the ADLX bridge (native/ElyntAdlx) numbers them, with the
/// values it uses from AMD's public ADLX headers (https://github.com/GPUOpen-LibrariesAndSDKs/ADLX, I3DSettings.h).
/// As a driver setting, each one's value is one whole number: bit 0 its switch as the driver reports it, and the bits
/// from 8 up its own value (Anti-Lag's level, Wait for Vertical Refresh's mode, Frame Rate Target Control's frame rate),
/// which the driver keeps while another feature has switched it off.
/// </summary>
public static class AmdAdlxSettings
{
    /// <summary>Radeon Anti-Lag (IADLX3DAntiLag), with its level (IADLX3DAntiLag1). Can't be on with Chill.</summary>
    public const uint AntiLag = 0;

    /// <summary>Radeon Chill (IADLX3DChill). Can't be on with Anti-Lag or Boost. Its frame rate range is left as it is.</summary>
    public const uint Chill = 1;

    /// <summary>Radeon Boost (IADLX3DBoost). Not a tweak: read and put back only as part of Chill's clash group.</summary>
    public const uint Boost = 2;

    /// <summary>Radeon Enhanced Sync (IADLX3DEnhancedSync). Can't be on with VSync.</summary>
    public const uint EnhancedSync = 3;

    /// <summary>
    /// Wait for Vertical Refresh, AMD's VSync (IADLX3DWaitForVerticalRefresh): its mode. The driver works out its switch
    /// from the mode, and turns it off while Enhanced Sync is on.
    /// </summary>
    public const uint WaitForVerticalRefresh = 4;

    /// <summary>Frame Rate Target Control (IADLX3DFrameRateTargetControl), with its frame rate.</summary>
    public const uint FrameRateTargetControl = 5;

    /// <summary>ADLX_ANTILAG_STATE ANTILAG: the original Anti-Lag, the level the app sets.</summary>
    public const int AntiLagLevel = 0;

    /// <summary>ADLX_ANTILAG_STATE ANTILAGNEXT. The app never sets it; undo can put it back where the user had it.</summary>
    public const int AntiLagNextLevel = 1;

    /// <summary>ADLX_WAIT_FOR_VERTICAL_REFRESH_MODE WFVR_ALWAYS_OFF.</summary>
    public const int VsyncAlwaysOff = 0;

    /// <summary>WFVR_OFF_UNLESS_APP_SPECIFIES: the driver's default, where each game's own VSync setting decides.</summary>
    public const int VsyncOffUnlessAppSpecifies = 1;

    /// <summary>WFVR_ON_UNLESS_APP_SPECIFIES.</summary>
    public const int VsyncOnUnlessAppSpecifies = 2;

    /// <summary>WFVR_ALWAYS_ON.</summary>
    public const int VsyncAlwaysOn = 3;

    /// <summary>A driver setting value: the switch, and the feature's own value.</summary>
    public static uint Value(bool enabled, int own = 0) => (enabled ? 1u : 0u) | (uint)own << 8;

    /// <summary>The switch and own value a driver setting value carries.</summary>
    public static Adlx3dFeature Feature(uint value) => new((value & 1) != 0, (int)(value >> 8));
}
