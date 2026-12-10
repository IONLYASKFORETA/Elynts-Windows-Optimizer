using Elynt.Core.Drivers;

namespace Elynt.Core.Tweaks;

/// <summary>
/// The graphics driver's own settings as tweaks (#96), in the Gaming page's "Graphics driver" group: NVIDIA's through
/// NVAPI's driver settings, for all games (whole-PC changes) and per game, the frame cap and G-SYNC included. The
/// driver reads them when a game starts, so none can go in a per-game profile. Shown only on PCs with an NVIDIA driver
/// whose settings can be read.
/// </summary>
public static class GpuDriverTweaks
{
    /// <summary>The group's name; the Engine adds the GPU's own name, one group per GPU vendor.</summary>
    public const string Group = "Graphics driver";

    /// <summary>Hidden, rather than shown as not applicable, on a PC without an NVIDIA card.</summary>
    private static readonly Applicability OnNvidia = new(RequiresAll: HardwareTraits.NvidiaGpu, Hide: true);

    private const string AllGames = " This sets it for every game, as NVIDIA's global settings do. Games pick it up the next time they start.";

    private const string OneGame =
        " This sets it in one game's NVIDIA profile: choose the game's .exe. If NVIDIA has no profile for the game, the app " +
        "makes one. The game picks it up the next time it starts.";

    private const string AllGamesUndo =
        "Puts back exactly what NVIDIA's global settings had: your earlier value, NVIDIA's own value, or no value of their " +
        "own. If you changed it in the NVIDIA app since, undo leaves your change as it is.";

    private const string OneGameUndo =
        "Puts back exactly what the game's NVIDIA profile had: your earlier value, NVIDIA's own value, or no value of its " +
        "own. A profile the app made for the game is deleted once nothing else is set on it.";

    private static readonly Source DriverSettingsList =
        new("NVIDIA: NvApiDriverSettings.h, the driver's public settings list", "https://github.com/NVIDIA/nvapi/blob/main/NvApiDriverSettings.h");

    private static readonly Source LatencyGuide =
        new("NVIDIA: System Latency Optimization Guide", "https://www.nvidia.com/en-us/geforce/guides/system-latency-optimization-guide/");

    // ---- Main section: situational ----

    public static TweakDefinition NvidiaLowLatencyOn { get; } = Nvidia(
        "gaming.nvidia-low-latency-on",
        "Low Latency Mode: On",
        "Keeps the CPU at most one frame ahead when the graphics card is the limit; use Reflex instead where a game has it.",
        "Sets NVIDIA's Low Latency Mode to \"On\" (\"Maximum pre-rendered frames\" set to 1), so the CPU queues at most one " +
        "frame ahead of the graphics card. That cuts input lag when the graphics card is the limit. In games that offer " +
        "NVIDIA Reflex, turn Reflex on in the game's own settings instead: NVIDIA says Reflex does more and overrides this.",
        "NVIDIA says Low Latency Mode \"has the most impact when your game is GPU bound, and framerates are between 60 and " +
        "100 FPS\", and that it works in DirectX 9 and 11 games: in DirectX 12 and Vulkan \"the game decides when to queue " +
        "the frame\". NVIDIA's latency guide says to use Reflex where a game has it, because it \"will ensure your CPU is " +
        "submitting work to the GPU just in time\". When it helps: DirectX 9 and 11 games without Reflex, where the graphics " +
        "card is the limit. NVIDIA's \"Ultra\" level isn't offered: its settings aren't in NVIDIA's public list.",
        [
            new("NVIDIA: Gamescom 2019 Game Ready Driver (Low Latency Mode)", "https://www.nvidia.com/en-us/geforce/news/gamescom-2019-game-ready-driver/"),
            LatencyGuide,
            DriverSettingsList,
        ],
        EvidenceTier.Situational,
        NvidiaDrsSettings.PrerenderLimit, "Maximum pre-rendered frames", 1, "1 (Low Latency Mode On)");

    public static PerGameTweak NvidiaLowLatencyForGame { get; } = ForGame(
        NvidiaLowLatencyOn,
        "gaming.nvidia-low-latency-for-game",
        "Low Latency Mode: On for a game",
        "Keeps the CPU at most one frame ahead in the games you pick, for those limited by the graphics card.");

    private const string FrameRateEvidence =
        "NVIDIA added Max Frame Rate to its driver in January 2020 and gives no numbers for it. A cap saves power and heat, " +
        "and with G-SYNC or FreeSync a cap a few frames under the refresh rate keeps the game inside the monitor's variable " +
        "refresh range, which avoids tearing without VSync's extra lag. When it helps: a G-SYNC or FreeSync monitor, a " +
        "laptop running hot, or a game with no cap of its own. A cap below what the game could reach costs frames by design.";

    private static TweakDefinition MaxFrameRate(uint fps, string forWhat) => Nvidia(
        $"gaming.nvidia-max-frame-rate-{fps}",
        $"Max frame rate: {fps} fps",
        $"Caps every game at {fps} fps in the driver, {forWhat}.",
        $"Sets NVIDIA's Max Frame Rate to {fps} fps, a cap the driver holds however fast a game could run. With a G-SYNC " +
        "or FreeSync monitor, pick the cap just under its refresh rate: 117 for 120 Hz, 141 for 144 Hz, 162 for 165 Hz and " +
        "237 for 240 Hz. 60 suits a 60 Hz screen, or saving power and heat.",
        FrameRateEvidence,
        [
            new("NVIDIA: CES 2020 Game Ready Driver (Max Frame Rate)", "https://www.nvidia.com/en-us/geforce/news/nvidia-geforce-ces-2020-game-ready-driver/"),
            LatencyGuide,
            DriverSettingsList,
        ],
        EvidenceTier.Situational,
        NvidiaDrsSettings.FrameRateLimiter, "Frame Rate Limiter", fps, $"{fps} fps");

    public static TweakDefinition NvidiaMaxFrameRate60 { get; } = MaxFrameRate(60, "for a 60 Hz screen or less power and heat");
    public static TweakDefinition NvidiaMaxFrameRate117 { get; } = MaxFrameRate(117, "just under a 120 Hz monitor's refresh rate");
    public static TweakDefinition NvidiaMaxFrameRate141 { get; } = MaxFrameRate(141, "just under a 144 Hz monitor's refresh rate");
    public static TweakDefinition NvidiaMaxFrameRate162 { get; } = MaxFrameRate(162, "just under a 165 Hz monitor's refresh rate");
    public static TweakDefinition NvidiaMaxFrameRate237 { get; } = MaxFrameRate(237, "just under a 240 Hz monitor's refresh rate");

    /// <summary>
    /// The same caps for one game at a time. A per-game tweak has a switch per game rather than a pick-one row, so each
    /// cap is its own; setting a second cap for a game undoes the app's first one for it.
    /// </summary>
    private static PerGameTweak MaxFrameRateForGame(TweakDefinition allGames, uint fps) => ForGame(
        allGames,
        $"gaming.nvidia-max-frame-rate-{fps}-for-game",
        $"Max frame rate: {fps} fps for a game",
        $"Caps the games you pick at {fps} fps in the driver.");

    public static PerGameTweak NvidiaMaxFrameRate60ForGame { get; } = MaxFrameRateForGame(NvidiaMaxFrameRate60, 60);
    public static PerGameTweak NvidiaMaxFrameRate117ForGame { get; } = MaxFrameRateForGame(NvidiaMaxFrameRate117, 117);
    public static PerGameTweak NvidiaMaxFrameRate141ForGame { get; } = MaxFrameRateForGame(NvidiaMaxFrameRate141, 141);
    public static PerGameTweak NvidiaMaxFrameRate162ForGame { get; } = MaxFrameRateForGame(NvidiaMaxFrameRate162, 162);
    public static PerGameTweak NvidiaMaxFrameRate237ForGame { get; } = MaxFrameRateForGame(NvidiaMaxFrameRate237, 237);

    /// <summary>A pick-one of common caps rather than a typed value: every option is an ordinary tweak with exact undo.</summary>
    public static ChoiceGroup NvidiaMaxFrameRateChoice { get; } = new(
        "gaming.nvidia-max-frame-rate",
        "Max frame rate",
        "A driver frame cap for every game: with G-SYNC, pick the one just under your refresh rate, such as 141 for 144 Hz.",
        "No cap",
        [
            new(NvidiaMaxFrameRate60.Id, "60 fps"),
            new(NvidiaMaxFrameRate117.Id, "117 fps"),
            new(NvidiaMaxFrameRate141.Id, "141 fps"),
            new(NvidiaMaxFrameRate162.Id, "162 fps"),
            new(NvidiaMaxFrameRate237.Id, "237 fps"),
        ]);

    private const string VerticalSyncEvidence =
        "NVIDIA's latency guide says to turn VSync off for the lowest latency, because \"VSYNC causes back pressure from the " +
        "display that reverberates through the entire system\". With G-SYNC it suggests VSync on together with Reflex or a " +
        "frame cap, which stops tearing at slightly more latency. NVIDIA's VSync setting works only in fullscreen games. " +
        "When it helps: off for competitive games on a fast monitor, on with G-SYNC to stop tearing.";

    public static TweakDefinition NvidiaVerticalSyncOff { get; } = Nvidia(
        "gaming.nvidia-vsync-off",
        "Vertical sync: Off",
        "Turns VSync off in every game, whatever the game's own setting, for the lowest input lag.",
        "Sets NVIDIA's Vertical sync to \"Off\", overriding each game's own VSync choice. Off gives the lowest input lag; " +
        "without G-SYNC the picture can tear.",
        VerticalSyncEvidence,
        [LatencyGuide, DriverSettingsList],
        EvidenceTier.Situational,
        NvidiaDrsSettings.VerticalSync, "Vertical Sync", NvidiaDrsSettings.VerticalSyncForceOff, "Force off");

    public static TweakDefinition NvidiaVerticalSyncOn { get; } = Nvidia(
        "gaming.nvidia-vsync-on",
        "Vertical sync: On",
        "Turns VSync on in every game, which with G-SYNC and a frame cap stops tearing.",
        "Sets NVIDIA's Vertical sync to \"On\", overriding each game's own VSync choice, so every frame waits for the " +
        "monitor. With G-SYNC and a frame cap just under the refresh rate, that stops tearing at slightly more input lag.",
        VerticalSyncEvidence,
        [LatencyGuide, DriverSettingsList],
        EvidenceTier.Situational,
        NvidiaDrsSettings.VerticalSync, "Vertical Sync", NvidiaDrsSettings.VerticalSyncForceOn, "Force on");

    public static ChoiceGroup NvidiaVerticalSyncChoice { get; } = new(
        "gaming.nvidia-vsync",
        "Vertical sync",
        "Overrides each game's VSync: Off gives the lowest input lag, and On with G-SYNC avoids tearing.",
        "Let the game decide",
        [new(NvidiaVerticalSyncOff.Id, "Off"), new(NvidiaVerticalSyncOn.Id, "On")]);

    public static PerGameTweak NvidiaVerticalSyncOffForGame { get; } = ForGame(
        NvidiaVerticalSyncOff,
        "gaming.nvidia-vsync-off-for-game",
        "Vertical sync: Off for a game",
        "Turns VSync off in the games you pick, whatever their own setting, for the lowest input lag.");

    private const string GsyncEvidence =
        "Variable refresh matches the monitor to the game's frame rate, which stops tearing without VSync's lag. NVIDIA's " +
        "driver covers fullscreen games by default. NVIDIA gives no numbers either way. When it helps: on for windowed " +
        "games too, when you play in borderless windows on a G-SYNC or G-SYNC Compatible monitor; off, for a monitor that " +
        "flickers with variable refresh.";

    /// <summary>G-SYNC only matters with a variable refresh monitor, so it hides without one.</summary>
    private static readonly Applicability OnNvidiaWithVrr = OnNvidia with { RequiresAll = HardwareTraits.NvidiaGpu | HardwareTraits.VrrDisplay };

    public static TweakDefinition NvidiaGsyncWindowed { get; } = Nvidia(
        "gaming.nvidia-gsync-windowed",
        "G-SYNC: fullscreen and windowed",
        "Lets G-SYNC cover games in a window or borderless window as well as fullscreen ones.",
        "Sets NVIDIA's G-SYNC to cover windowed and borderless games as well as fullscreen ones, so a game in a borderless " +
        "window gets variable refresh too.",
        GsyncEvidence,
        [LatencyGuide, DriverSettingsList],
        EvidenceTier.Situational,
        NvidiaDrsSettings.GsyncMode, "Enable G-SYNC globally", 2, "Fullscreen and windowed") with { Applicability = OnNvidiaWithVrr };

    public static TweakDefinition NvidiaGsyncOff { get; } = Nvidia(
        "gaming.nvidia-gsync-off",
        "G-SYNC: off",
        "Turns G-SYNC off for every game, for a monitor that flickers with variable refresh.",
        "Turns NVIDIA's G-SYNC off for every game. Variable refresh stops, so a monitor that flickers with it stops " +
        "flickering, and games tear or wait for VSync instead.",
        GsyncEvidence,
        [LatencyGuide, DriverSettingsList],
        EvidenceTier.Situational,
        NvidiaDrsSettings.GsyncMode, "Enable G-SYNC globally", 0, "Off") with { Applicability = OnNvidiaWithVrr };

    /// <summary>
    /// G-SYNC off for one game, through the driver's own per-game G-SYNC setting rather than the global mode, so every
    /// other game keeps G-SYNC as it is.
    /// </summary>
    public static PerGameTweak NvidiaGsyncOffForGame { get; } = ForGame(
        NvidiaGsyncOff with
        {
            WhatItDoes =
                "Turns NVIDIA's G-SYNC off for one game, with the driver's own G-SYNC setting for that game, so a game that " +
                "flickers with variable refresh stops flickering while every other game keeps it. The game tears or waits for " +
                "VSync instead." + AllGames,
        },
        "gaming.nvidia-gsync-off-for-game",
        "G-SYNC: off for a game",
        "Turns G-SYNC off in the games you pick, for one that flickers with variable refresh.",
        new DriverSettingStep(GpuVendor.Nvidia, NvidiaDrsSettings.GsyncForGame, "G-SYNC", NvidiaDrsSettings.GsyncForGameOff, "Force off"));

    public static ChoiceGroup NvidiaGsyncChoice { get; } = new(
        "gaming.nvidia-gsync",
        "G-SYNC mode",
        "Which games G-SYNC covers: fullscreen ones only, windowed ones too, or none.",
        "Fullscreen only",
        [new(NvidiaGsyncWindowed.Id, "Fullscreen and windowed"), new(NvidiaGsyncOff.Id, "Off")]);

    public static TweakDefinition NvidiaHighestRefreshRate { get; } = Nvidia(
        "gaming.nvidia-highest-refresh-rate",
        "Preferred refresh rate: Highest available",
        "Makes games that ask for 60 Hz run at your monitor's highest refresh rate instead.",
        "Sets NVIDIA's Preferred refresh rate to \"Highest available\", so a game that asks for 60 Hz, as many older games " +
        "do, runs at the monitor's highest refresh rate instead.",
        "The setting is in NVIDIA's public settings list. NVIDIA gives no numbers, and we found no measurement. When it " +
        "helps: older games that pick 60 Hz in fullscreen on a faster monitor. A game that already uses the desktop's " +
        "refresh rate doesn't change.",
        [DriverSettingsList],
        EvidenceTier.Situational,
        NvidiaDrsSettings.PreferredRefreshRate, "Preferred refresh rate", 1, "Highest available");

    public static PerGameTweak NvidiaHighestRefreshRateForGame { get; } = ForGame(
        NvidiaHighestRefreshRate,
        "gaming.nvidia-highest-refresh-rate-for-game",
        "Highest refresh rate for a game",
        "Makes the games you pick run at your monitor's highest refresh rate when they ask for 60 Hz.");

    // ---- Possible placebo ----

    private const string NoNvidiaNumbers =
        "NVIDIA's latency guide doesn't mention it, and we found no NVIDIA measurement of a game running faster with it.";

    public static TweakDefinition NvidiaPreferMaximumPerformance { get; } = Nvidia(
        "gaming.nvidia-prefer-maximum-performance",
        "Power management: Prefer maximum performance",
        "Keeps the graphics card at high clocks while a game runs, though the card ramps up under load on its own.",
        "Sets NVIDIA's Power management mode to \"Prefer maximum performance\", which keeps the graphics card at high " +
        "clocks while a game runs instead of letting it lower them when it can.",
        NoNvidiaNumbers + " The card raises its clocks under load by itself, and keeping them up costs power and heat. It's " +
        "popular in tweak guides, so it's here with what's known.",
        [LatencyGuide, DriverSettingsList],
        EvidenceTier.PossiblePlacebo,
        NvidiaDrsSettings.PowerManagementMode, "Power management mode", 1, "Prefer maximum performance");

    public static PerGameTweak NvidiaPreferMaximumPerformanceForGame { get; } = ForGame(
        NvidiaPreferMaximumPerformance,
        "gaming.nvidia-prefer-maximum-performance-for-game",
        "Prefer maximum performance for a game",
        "Keeps the graphics card at high clocks while the games you pick run.");

    public static TweakDefinition NvidiaTextureFilteringHighPerformance { get; } = Nvidia(
        "gaming.nvidia-texture-filtering-high-performance",
        "Texture filtering: High performance",
        "Trades a little texture sharpness for speed, which costs a modern graphics card very little anyway.",
        "Sets NVIDIA's \"Texture filtering - Quality\" to \"High performance\", which trades a little texture sharpness " +
        "for speed.",
        NoNvidiaNumbers + " Texture filtering costs a modern graphics card very little, and textures can look worse.",
        [LatencyGuide, DriverSettingsList],
        EvidenceTier.PossiblePlacebo,
        NvidiaDrsSettings.TextureFilteringQuality, "Texture filtering - Quality", 20, "High performance");

    public static PerGameTweak NvidiaTextureFilteringHighPerformanceForGame { get; } = ForGame(
        NvidiaTextureFilteringHighPerformance,
        "gaming.nvidia-texture-filtering-high-performance-for-game",
        "Texture filtering: High performance for a game",
        "Trades a little texture sharpness for speed in the games you pick.");

    public static TweakDefinition NvidiaThreadedOptimizationOn { get; } = Nvidia(
        "gaming.nvidia-threaded-optimization-on",
        "Threaded optimization: On",
        "Lets the driver use more CPU threads in every game rather than deciding for itself.",
        "Sets NVIDIA's Threaded optimization to \"On\" rather than \"Auto\", so the driver may spread its own work over " +
        "more CPU threads in every game.",
        NoNvidiaNumbers + " NVIDIA's own name for the setting marks it as an OpenGL one, and \"Auto\", the default, already " +
        "turns it on where the driver decides it helps.",
        [LatencyGuide, DriverSettingsList],
        EvidenceTier.PossiblePlacebo,
        NvidiaDrsSettings.ThreadedOptimization, "Threaded optimization", 1, "On");

    public static PerGameTweak NvidiaThreadedOptimizationForGame { get; } = ForGame(
        NvidiaThreadedOptimizationOn,
        "gaming.nvidia-threaded-optimization-for-game",
        "Threaded optimization: On for a game",
        "Lets the driver use more CPU threads in the games you pick.");

    public static TweakDefinition NvidiaBiggerShaderCache { get; } = Nvidia(
        "gaming.nvidia-bigger-shader-cache",
        "Shader cache: 100 GB",
        "Lets the driver keep more compiled shaders on disk, which only matters once a big game library fills the cache.",
        "Raises the most disk space NVIDIA's shader cache may use, from the driver's 16 GB to 100 GB, so a large game " +
        "library keeps more compiled shaders and games rebuild them less often. It is set for all games only, as in the " +
        "NVIDIA app.",
        "It can only help once a big library fills the cache, and the driver's default is already 16 GB. NVIDIA's public " +
        "settings list gives the default as 0x4000; reading that as megabytes comes from NVIDIA Profile Inspector, a " +
        "community tool. It uses more disk space.",
        [
            DriverSettingsList,
            new("NVIDIA Profile Inspector: setting names and values (community)",
                "https://github.com/Orbmu2k/nvidiaProfileInspector/blob/master/nvidiaProfileInspector/CustomSettingNames.xml"),
        ],
        EvidenceTier.PossiblePlacebo,
        NvidiaDrsSettings.ShaderCacheSize, "Shader disk cache maximum size", 0x19000, "100 GB");

    public static IReadOnlyList<TweakDefinition> All { get; } =
    [
        NvidiaLowLatencyOn,
        NvidiaMaxFrameRate60, NvidiaMaxFrameRate117, NvidiaMaxFrameRate141, NvidiaMaxFrameRate162, NvidiaMaxFrameRate237,
        NvidiaVerticalSyncOff, NvidiaVerticalSyncOn,
        NvidiaGsyncWindowed, NvidiaGsyncOff,
        NvidiaHighestRefreshRate,
        NvidiaPreferMaximumPerformance, NvidiaTextureFilteringHighPerformance, NvidiaThreadedOptimizationOn, NvidiaBiggerShaderCache,
    ];

    /// <summary>Settings for one game at a time, each next to its all-games setting.</summary>
    public static IReadOnlyList<PerGameTweak> PerGame { get; } =
    [
        NvidiaLowLatencyForGame,
        NvidiaMaxFrameRate60ForGame, NvidiaMaxFrameRate117ForGame, NvidiaMaxFrameRate141ForGame, NvidiaMaxFrameRate162ForGame,
        NvidiaMaxFrameRate237ForGame,
        NvidiaVerticalSyncOffForGame, NvidiaGsyncOffForGame, NvidiaHighestRefreshRateForGame,
        NvidiaPreferMaximumPerformanceForGame, NvidiaTextureFilteringHighPerformanceForGame, NvidiaThreadedOptimizationForGame,
    ];

    public static IReadOnlyList<ChoiceGroup> Choices { get; } = [NvidiaMaxFrameRateChoice, NvidiaVerticalSyncChoice, NvidiaGsyncChoice];

    private static TweakDefinition Nvidia(
        string id, string name, string summary, string whatItDoes, string evidence, IReadOnlyList<Source> sources, EvidenceTier tier,
        uint setting, string settingName, uint value, string valueName) => new(
        id,
        Sections.Gaming,
        name,
        whatItDoes + AllGames,
        evidence,
        sources,
        tier,
        AllGamesUndo,
        [new DriverSettingStep(GpuVendor.Nvidia, setting, settingName, value, valueName)])
    {
        Summary = summary,
        Group = Group,
        DriverVendor = GpuVendor.Nvidia,
        TakesEffect = TakesEffect.NextGameStart,
        Applicability = OnNvidia,
    };

    /// <summary>
    /// The same value as an all-games setting, set in one game's NVIDIA profile instead, or <paramref name="step"/>'s
    /// value where the driver has a setting of its own for one game.
    /// </summary>
    private static PerGameTweak ForGame(TweakDefinition allGames, string id, string name, string summary, DriverSettingStep? step = null)
    {
        var setting = step ?? (DriverSettingStep)allGames.Steps.Single();
        return new(
            allGames with
            {
                Id = id,
                Name = name,
                Summary = summary,
                WhatItDoes = allGames.WhatItDoes[..^AllGames.Length] + OneGame,
                Undo = OneGameUndo,
                Steps = [],
            },
            exePath => [setting with { Game = exePath }]);
    }
}
