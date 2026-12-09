namespace Elynt.Core.Drivers;

/// <summary>
/// The Intel 3D features the app changes, with the values it uses, from the <c>ctl_3d_feature_t</c> list and value
/// enums in Intel's public <c>igcl_api.h</c> (https://github.com/intel/drivers.gpu.control-library). Each value is one
/// whole number, as <see cref="IIntel3dFeatures"/> carries it.
/// </summary>
public static class IntelIgclSettings
{
    /// <summary>CTL_3D_FEATURE_FRAME_PACING: off (the default), no smoothing, most smoothing, or competitive.</summary>
    public const uint FramePacing = 0;

    public const uint FramePacingOff = 0;

    /// <summary>CTL_3D_FRAME_PACING_TYPES_ENABLE_MODE_FRAME_MAX_SMOOTHENING.</summary>
    public const uint FramePacingSmoothest = 2;

    /// <summary>CTL_3D_FRAME_PACING_TYPES_ENABLE_MODE_COMPETITIVE_GAMING.</summary>
    public const uint FramePacingCompetitive = 3;

    /// <summary>
    /// CTL_3D_FEATURE_ENDURANCE_GAMING: a frame cap the driver holds on battery. Its value is its control (0 off, 1 on,
    /// 2 auto) plus its mode times 256 (0 better performance, 1 balanced, 2 maximum battery).
    /// </summary>
    public const uint EnduranceGaming = 1;

    /// <summary>Endurance Gaming on, in its balanced mode.</summary>
    public const uint EnduranceGamingOnBalanced = 1 | 1 << 8;

    /// <summary>CTL_3D_FEATURE_FRAME_LIMIT: the most frames per second, whatever the power source; 0 for no cap.</summary>
    public const uint FrameLimit = 2;

    /// <summary>CTL_3D_FEATURE_TEXTURE_FILTERING_QUALITY: performance, balanced or quality.</summary>
    public const uint TextureFilteringQuality = 5;

    public const uint TextureFilteringPerformance = 0;

    public const uint TextureFilteringBalanced = 1;

    /// <summary>CTL_3D_FEATURE_GAMING_FLIP_MODES: how frames reach the screen, as one CTL_GAMING_FLIP_MODE_FLAG.</summary>
    public const uint GamingFlipModes = 9;

    /// <summary>CTL_GAMING_FLIP_MODE_FLAG_APPLICATION_DEFAULT: the game's own VSync setting.</summary>
    public const uint FlipModeGameDecides = 1 << 0;

    /// <summary>CTL_GAMING_FLIP_MODE_FLAG_VSYNC_OFF.</summary>
    public const uint FlipModeVsyncOff = 1 << 1;

    /// <summary>CTL_GAMING_FLIP_MODE_FLAG_VSYNC_ON.</summary>
    public const uint FlipModeVsyncOn = 1 << 2;

    /// <summary>
    /// CTL_3D_FEATURE_ADAPTIVE_SYNC_PLUS. Windows decides whether adaptive sync itself is on, so the value is Intel's
    /// adaptive balance on top of it: 1 on, 0 off.
    /// </summary>
    public const uint AdaptiveSyncPlus = 10;

    /// <summary>
    /// CTL_3D_FEATURE_GLOBAL_OR_PER_APP: for one game, whether it uses its own settings or the ones for all games.
    /// Not a tweak itself: the driver setting adapter switches it when it sets a value for one game.
    /// </summary>
    public const uint GlobalOrPerApp = 15;

    /// <summary>CTL_3D_GLOBAL_OR_PER_APP_TYPES_PER_APP.</summary>
    public const uint UsePerApp = 1;

    /// <summary>CTL_3D_GLOBAL_OR_PER_APP_TYPES_GLOBAL.</summary>
    public const uint UseGlobal = 2;

    /// <summary>CTL_3D_FEATURE_LOW_LATENCY: off (the default), on, or on with boost.</summary>
    public const uint LowLatency = 16;

    public const uint LowLatencyOn = 1;

    /// <summary>CTL_3D_FEATURE_PREBUILT_SHADER_DOWNLOAD: 1 downloads shaders Intel compiled ahead for a game.</summary>
    public const uint PrebuiltShaderDownload = 18;
}
