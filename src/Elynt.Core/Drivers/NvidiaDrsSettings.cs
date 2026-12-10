namespace Elynt.Core.Drivers;

/// <summary>
/// The NVIDIA driver settings the app changes, with the values it uses, from NVIDIA's public, MIT-licensed
/// <c>NvApiDriverSettings.h</c> (https://github.com/NVIDIA/nvapi/blob/main/NvApiDriverSettings.h). Only documented
/// settings: Low Latency "Ultra" isn't in that list, so it isn't here.
/// </summary>
public static class NvidiaDrsSettings
{
    /// <summary>PRERENDERLIMIT_ID, "Maximum pre-rendered frames": Low Latency Mode. 0 lets the game decide (the default); 1 is "On".</summary>
    public const uint PrerenderLimit = 0x007BA09E;

    /// <summary>FRL_FPS_ID, "Frame Rate Limiter": Max Frame Rate in frames per second, 0 for off (the default), up to 1023.</summary>
    public const uint FrameRateLimiter = 0x10835002;

    /// <summary>VSYNCMODE_ID, "Vertical Sync".</summary>
    public const uint VerticalSync = 0x00A879CF;

    /// <summary>VSYNCMODE_PASSIVE: "Use the 3D application setting", the default.</summary>
    public const uint VerticalSyncGameDecides = 0x60925292;

    public const uint VerticalSyncForceOff = 0x08416747;

    public const uint VerticalSyncForceOn = 0x47814940;

    /// <summary>VRR_MODE_ID, "Enable G-SYNC globally": 0 off, 1 fullscreen only (the default), 2 fullscreen and windowed.</summary>
    public const uint GsyncMode = 0x1194F158;

    /// <summary>VRR_APP_OVERRIDE_ID, "G-SYNC": one game's own G-SYNC. 0 allows it (the default), as the global mode has it.</summary>
    public const uint GsyncForGame = 0x10A879CF;

    /// <summary>VRR_APP_OVERRIDE_FORCE_OFF: G-SYNC off for the game.</summary>
    public const uint GsyncForGameOff = 1;

    /// <summary>REFRESH_RATE_OVERRIDE_ID, "Preferred refresh rate": 0 lets the game decide (the default), 1 is the highest available.</summary>
    public const uint PreferredRefreshRate = 0x0064B541;

    /// <summary>PREFERRED_PSTATE_ID, "Power management mode": 1 prefers maximum performance; 5, optimal power, is the default.</summary>
    public const uint PowerManagementMode = 0x1057EB71;

    /// <summary>QUALITY_ENHANCEMENTS_ID, "Texture filtering - Quality": 0 quality (the default), 20 high performance.</summary>
    public const uint TextureFilteringQuality = 0x00CE2691;

    /// <summary>OGL_THREAD_CONTROL_ID, "Threaded optimization": 0 lets the driver decide (the default), 1 on, 2 off.</summary>
    public const uint ThreadedOptimization = 0x20C1221E;

    /// <summary>
    /// PS_SHADERDISKCACHE_MAX_SIZE_ID, "Shader disk cache maximum size": 0x4000 by default. NVIDIA Profile Inspector (a
    /// community tool) reads it as megabytes, so 0x4000 is 16 GB and 0x19000 is 100 GB.
    /// </summary>
    public const uint ShaderCacheSize = 0x00AC8497;

    /// <summary>The driver's own value for each of these settings when no profile has one.</summary>
    public static IReadOnlyDictionary<uint, uint> Defaults { get; } = new Dictionary<uint, uint>
    {
        [PrerenderLimit] = 0,
        [FrameRateLimiter] = 0,
        [VerticalSync] = VerticalSyncGameDecides,
        [GsyncMode] = 1,
        [GsyncForGame] = 0,
        [PreferredRefreshRate] = 0,
        [PowerManagementMode] = 5,
        [TextureFilteringQuality] = 0,
        [ThreadedOptimization] = 0,
        [ShaderCacheSize] = 0x4000,
    };
}
