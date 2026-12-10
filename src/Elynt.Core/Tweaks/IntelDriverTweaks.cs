using Elynt.Core.Drivers;

namespace Elynt.Core.Tweaks;

/// <summary>
/// Intel's graphics driver settings as tweaks (#96), in the Gaming page's "Graphics driver" group: IGCL's 3D features,
/// for all games (whole-PC changes) and per game. Shown only on PCs with an Intel GPU whose driver settings can be read.
/// </summary>
public static class IntelDriverTweaks
{
    /// <summary>Hidden, rather than shown as not applicable, on a PC without Intel graphics.</summary>
    private static readonly Applicability OnIntel = new(RequiresAll: HardwareTraits.IntelGpu, Hide: true);

    /// <summary>Adaptive Sync Plus only matters with a variable refresh monitor, so it hides without one.</summary>
    private static readonly Applicability OnIntelWithVrr = OnIntel with { RequiresAll = HardwareTraits.IntelGpu | HardwareTraits.VrrDisplay };

    /// <summary>Endurance Gaming only acts on battery, so it hides on a desktop.</summary>
    private static readonly Applicability OnIntelLaptop = OnIntel with { RequiresAll = HardwareTraits.IntelGpu | HardwareTraits.Laptop };

    private const string AllGames = " This sets it for every game, as Intel Graphics Software's global settings do.";

    private const string OneGame =
        " This sets it in one game's own Intel settings: choose the game's .exe. A game that used Intel's settings for " +
        "all games gets its own, starting from those, so nothing else changes for it.";

    private const string AllGamesUndo =
        "Puts back exactly the value Intel's global settings had. If you changed it in Intel Graphics Software since, " +
        "undo leaves your change as it is.";

    private const string OneGameUndo =
        "Puts back exactly the value the game's own Intel settings had. A game that used Intel's settings for all games " +
        "goes back to them once none of its own values differ from them.";

    private static readonly Source IgclHeader =
        new("Intel: Graphics Control Library (IGCL) API, igcl_api.h", "https://github.com/intel/drivers.gpu.control-library/blob/master/include/igcl_api.h");

    public static TweakDefinition LowLatencyOn { get; } = Intel(
        "gaming.intel-low-latency-on",
        "Low latency: On",
        "Keeps the CPU from queuing frames ahead of Intel's graphics when they are the limit, for less input lag.",
        "Sets Intel's Low Latency mode to \"On\", so the CPU doesn't queue frames ahead of the graphics chip.",
        "Intel's driver offers it as a latency mode with no numbers of its own, and we could read no Intel page about it. " +
        "Like NVIDIA's and AMD's driver latency modes, it can only help when the graphics chip is the limit. When it " +
        "helps: games held back by the graphics, without a latency option of their own.",
        [IgclHeader],
        EvidenceTier.Situational,
        IntelIgclSettings.LowLatency, "Low Latency", IntelIgclSettings.LowLatencyOn, "On");

    public static PerGameTweak LowLatencyForGame { get; } = ForGame(
        LowLatencyOn,
        "gaming.intel-low-latency-for-game",
        "Low latency: On for a game",
        "Keeps the CPU from queuing frames ahead in the games you pick, for those held back by Intel's graphics.");

    private const string VerticalSyncEvidence =
        "Intel's driver offers it as a gaming flip mode, with no numbers of its own. VSync off gives the lowest input lag " +
        "and can tear; VSync on waits for the monitor, which stops tearing at a little more lag. When it helps: off for " +
        "competitive games on a fast monitor, on to stop tearing.";

    public static TweakDefinition VerticalSyncOff { get; } = Intel(
        "gaming.intel-vsync-off",
        "Vertical sync: Off",
        "Turns VSync off in every game, whatever the game's own setting, for the lowest input lag.",
        "Sets Intel's VSync override to \"Off\", overriding each game's own VSync choice. Off gives the lowest input " +
        "lag; without variable refresh the picture can tear.",
        VerticalSyncEvidence,
        [IgclHeader],
        EvidenceTier.Situational,
        IntelIgclSettings.GamingFlipModes, "Gaming flip mode", IntelIgclSettings.FlipModeVsyncOff, "VSync off");

    public static TweakDefinition VerticalSyncOn { get; } = Intel(
        "gaming.intel-vsync-on",
        "Vertical sync: On",
        "Turns VSync on in every game, whatever the game's own setting, which stops tearing.",
        "Sets Intel's VSync override to \"On\", overriding each game's own VSync choice, so every frame waits for the " +
        "monitor. That stops tearing at a little more input lag.",
        VerticalSyncEvidence,
        [IgclHeader],
        EvidenceTier.Situational,
        IntelIgclSettings.GamingFlipModes, "Gaming flip mode", IntelIgclSettings.FlipModeVsyncOn, "VSync on");

    public static ChoiceGroup VerticalSyncChoice { get; } = new(
        "gaming.intel-vsync",
        "Vertical sync",
        "Overrides each game's VSync: Off gives the lowest input lag, and On stops tearing.",
        "Let the game decide",
        [new(VerticalSyncOff.Id, "Off"), new(VerticalSyncOn.Id, "On")]);

    public static PerGameTweak VerticalSyncOffForGame { get; } = ForGame(
        VerticalSyncOff,
        "gaming.intel-vsync-off-for-game",
        "Vertical sync: Off for a game",
        "Turns VSync off in the games you pick, whatever their own setting, for the lowest input lag.");

    private const string FrameRateEvidence =
        "Intel's driver offers a frame limit that holds \"independent of system power state\", with no numbers of its " +
        "own. A cap saves power and heat, and with a variable refresh monitor a cap a few frames under the refresh rate " +
        "keeps the game inside the monitor's variable refresh range, which avoids tearing without VSync's extra lag. When " +
        "it helps: a variable refresh monitor, a laptop running hot, or a game with no cap of its own. A cap below what " +
        "the game could reach costs frames by design.";

    private static TweakDefinition MaxFrameRate(uint fps, string forWhat) => Intel(
        $"gaming.intel-max-frame-rate-{fps}",
        $"Max frame rate: {fps} fps",
        $"Caps every game at {fps} fps in Intel's driver, {forWhat}.",
        $"Sets Intel's frame limiter to {fps} fps, a cap the driver holds however fast a game could run, plugged in or " +
        "on battery. With a variable refresh monitor, pick the cap just under its refresh rate: 117 for 120 Hz, 141 for " +
        "144 Hz, 162 for 165 Hz and 237 for 240 Hz. 60 suits a 60 Hz screen, or saving power and heat.",
        FrameRateEvidence,
        [IgclHeader],
        EvidenceTier.Situational,
        IntelIgclSettings.FrameLimit, "Frame Limit", fps, $"{fps} fps");

    public static TweakDefinition MaxFrameRate60 { get; } = MaxFrameRate(60, "for a 60 Hz screen or less power and heat");
    public static TweakDefinition MaxFrameRate117 { get; } = MaxFrameRate(117, "just under a 120 Hz monitor's refresh rate");
    public static TweakDefinition MaxFrameRate141 { get; } = MaxFrameRate(141, "just under a 144 Hz monitor's refresh rate");
    public static TweakDefinition MaxFrameRate162 { get; } = MaxFrameRate(162, "just under a 165 Hz monitor's refresh rate");
    public static TweakDefinition MaxFrameRate237 { get; } = MaxFrameRate(237, "just under a 240 Hz monitor's refresh rate");

    /// <summary>
    /// The same caps for one game at a time, where the driver reports its frame limit can be set per game. A per-game
    /// tweak has a switch per game rather than a pick-one row, so each cap is its own; setting a second cap for a game
    /// undoes the app's first one for it.
    /// </summary>
    private static PerGameTweak MaxFrameRateForGame(TweakDefinition allGames, uint fps) => ForGame(
        allGames,
        $"gaming.intel-max-frame-rate-{fps}-for-game",
        $"Max frame rate: {fps} fps for a game",
        $"Caps the games you pick at {fps} fps in Intel's driver.");

    public static PerGameTweak MaxFrameRate60ForGame { get; } = MaxFrameRateForGame(MaxFrameRate60, 60);
    public static PerGameTweak MaxFrameRate117ForGame { get; } = MaxFrameRateForGame(MaxFrameRate117, 117);
    public static PerGameTweak MaxFrameRate141ForGame { get; } = MaxFrameRateForGame(MaxFrameRate141, 141);
    public static PerGameTweak MaxFrameRate162ForGame { get; } = MaxFrameRateForGame(MaxFrameRate162, 162);
    public static PerGameTweak MaxFrameRate237ForGame { get; } = MaxFrameRateForGame(MaxFrameRate237, 237);

    /// <summary>A pick-one of common caps rather than a typed value: every option is an ordinary tweak with exact undo.</summary>
    public static ChoiceGroup MaxFrameRateChoice { get; } = new(
        "gaming.intel-max-frame-rate",
        "Max frame rate",
        "A driver frame cap for every game: with variable refresh, pick the one just under your refresh rate, such as 141 for 144 Hz.",
        "No cap",
        [
            new(MaxFrameRate60.Id, "60 fps"),
            new(MaxFrameRate117.Id, "117 fps"),
            new(MaxFrameRate141.Id, "141 fps"),
            new(MaxFrameRate162.Id, "162 fps"),
            new(MaxFrameRate237.Id, "237 fps"),
        ]);

    private const string FramePacingEvidence =
        "Intel's driver lists frame pacing modes (without smoothing, with the most smoothing, and one for competitive " +
        "games) with no numbers of its own, and we could read no Intel page about them. Even pacing can make a game look " +
        "smoother at the same frame rate; we expect it to cost a little input lag, least in the competitive mode. When it " +
        "helps: a game whose frame rate is fine but that still looks uneven.";

    public static TweakDefinition FramePacingSmoothest { get; } = Intel(
        "gaming.intel-frame-pacing-smoothest",
        "Frame pacing: Smoothest",
        "Spaces frames out evenly in every game, for the smoothest picture at the frame rate the game reaches.",
        "Sets Intel's frame pacing to its most smoothing, so the driver spaces frames out evenly rather than showing " +
        "each one the moment it is ready.",
        FramePacingEvidence,
        [IgclHeader],
        EvidenceTier.Situational,
        IntelIgclSettings.FramePacing, "Frame Pacing", IntelIgclSettings.FramePacingSmoothest, "Maximum smoothing");

    public static TweakDefinition FramePacingCompetitive { get; } = Intel(
        "gaming.intel-frame-pacing-competitive",
        "Frame pacing: Competitive",
        "Paces frames in every game with Intel's mode for competitive games.",
        "Sets Intel's frame pacing to its competitive gaming mode, Intel's pacing for fast games.",
        FramePacingEvidence,
        [IgclHeader],
        EvidenceTier.Situational,
        IntelIgclSettings.FramePacing, "Frame Pacing", IntelIgclSettings.FramePacingCompetitive, "Competitive gaming");

    public static ChoiceGroup FramePacingChoice { get; } = new(
        "gaming.intel-frame-pacing",
        "Frame pacing",
        "Has the driver space frames out evenly: the smoothest picture, or Intel's mode for competitive games.",
        "Off",
        [new(FramePacingSmoothest.Id, "Smoothest"), new(FramePacingCompetitive.Id, "Competitive")]);

    public static TweakDefinition AdaptiveSyncPlusOn { get; } = Intel(
        "gaming.intel-adaptive-sync-plus",
        "Adaptive Sync Plus: On",
        "Adds Intel's adaptive balance to your variable refresh monitor's adaptive sync.",
        "Turns on Intel's Adaptive Sync Plus: its adaptive balance on top of the adaptive sync Windows turns on for a " +
        "variable refresh monitor.",
        "Intel's driver offers it with no description beyond its name and its adaptive balance strength, and we could " +
        "read no Intel page about it. It only matters with a variable refresh monitor; Windows itself decides which " +
        "games get adaptive sync. When it helps: a variable refresh monitor where games look uneven as their frame rate " +
        "moves.",
        [IgclHeader],
        EvidenceTier.Situational,
        IntelIgclSettings.AdaptiveSyncPlus, "Adaptive Sync Plus", 1, "Adaptive balance on") with { Applicability = OnIntelWithVrr };

    public static TweakDefinition PrebuiltShadersOn { get; } = Intel(
        "gaming.intel-prebuilt-shaders",
        "Prebuilt shader download: On",
        "Lets Intel's driver download shaders compiled ahead for a game, so it compiles fewer when it first runs.",
        "Turns on Intel's prebuilt shader download, so the driver fetches shaders Intel compiled ahead for a game rather " +
        "than compiling all of them on your PC.",
        "Intel's driver offers it with no numbers of its own, and we could read no Intel page about it. Compiling shaders " +
        "is what makes a game stutter the first time it shows something new, so fewer to compile should mean less of " +
        "that; this is our reading of the setting, not Intel's claim. When it helps: the first runs of a game, and after " +
        "a driver update.",
        [IgclHeader],
        EvidenceTier.Situational,
        IntelIgclSettings.PrebuiltShaderDownload, "Prebuilt Shader Download", 1, "On");

    /// <summary>Endurance Gaming only acts on battery, so it shows on laptops only, as a battery setting.</summary>
    public static TweakDefinition EnduranceGamingOn { get; } = Intel(
        "gaming.intel-endurance-gaming",
        "Endurance Gaming: On",
        "On battery, caps games' frame rate so the laptop's battery lasts longer; plugged in, it does nothing.",
        "Turns on Intel's Endurance Gaming in its balanced mode. On battery, the driver caps games' frame rate to make the " +
        "battery last longer; plugged in, games run as before. It's a battery setting: games run slower on battery with it.",
        "Intel's driver describes it as the most frames per second to use \"when in DC mode\", on battery, with three " +
        "modes from better performance to maximum battery. We could read no Intel numbers for how much longer a battery " +
        "lasts. When it helps: playing on battery, when lasting longer matters more than frame rate.",
        [IgclHeader],
        EvidenceTier.Situational,
        IntelIgclSettings.EnduranceGaming, "Endurance Gaming", IntelIgclSettings.EnduranceGamingOnBalanced, "On, balanced")
        with { Applicability = OnIntelLaptop, Purpose = TweakPurpose.Battery };

    // ---- Possible placebo ----

    public static TweakDefinition TextureFilteringPerformance { get; } = Intel(
        "gaming.intel-texture-filtering-performance",
        "Texture filtering: Performance",
        "Trades a little texture sharpness for speed, which costs modern graphics very little anyway.",
        "Sets Intel's texture filtering quality to \"Performance\", which trades a little texture sharpness for speed.",
        "Intel's driver offers it with no numbers of its own, and we found no measurement of a game running faster with " +
        "it. Texture filtering costs modern graphics very little, and textures can look worse. It's popular in tweak " +
        "guides, so it's here with what's known.",
        [IgclHeader],
        EvidenceTier.PossiblePlacebo,
        IntelIgclSettings.TextureFilteringQuality, "Texture Filtering Quality", IntelIgclSettings.TextureFilteringPerformance, "Performance");

    public static PerGameTweak TextureFilteringPerformanceForGame { get; } = ForGame(
        TextureFilteringPerformance,
        "gaming.intel-texture-filtering-performance-for-game",
        "Texture filtering: Performance for a game",
        "Trades a little texture sharpness for speed in the games you pick.");

    /// <summary>
    /// Intel's shared GPU memory override isn't in IGCL, so it's advice: where to find it in Intel Graphics Software,
    /// on Core Ultra laptops, whose built-in graphics have no memory of their own.
    /// </summary>
    public static Advice SharedGpuMemoryAdvice { get; } = new(
        Id: "gaming.intel-shared-gpu-memory",
        Section: Sections.Gaming,
        Title: "Intel graphics: more memory for games",
        Text:
            "The graphics built into this laptop's Intel Core Ultra processor use the laptop's own memory. Intel " +
            "Graphics Software has a Shared GPU Memory Override that sets how much of it they may use, up to 87% by " +
            "Tom's Hardware's report. A game that runs short of graphics memory on the built-in graphics can stutter " +
            "less with more. Memory the graphics take is gone from Windows and your apps, so with 16 GB or less leave " +
            "them plenty. Open Intel Graphics Software and look for Shared GPU Memory Override in its graphics " +
            "settings. The app can't change it for you: Intel's driver library has no setting for it.",
        Sources:
        [
            new("Tom's Hardware: Intel's new graphics driver lets Core Ultra laptops dedicate up to 87% of memory to the iGPU (community)",
                "https://www.tomshardware.com/pc-components/gpu-drivers/intels-new-graphics-driver-lets-you-dedicate-up-to-87-percent-of-laptop-memory-capacity-to-the-igpu-for-vram-core-ultra-cpus-get-shared-gpu-memory-override-feature"),
        ])
    {
        Applicability = new(RequiresAll: HardwareTraits.Laptop | HardwareTraits.IntelGpu | HardwareTraits.CoreUltraCpu),
    };

    /// <summary>The advice that goes with Intel's settings on the Gaming page.</summary>
    public static IReadOnlyList<Advice> Advice { get; } = [SharedGpuMemoryAdvice];

    public static IReadOnlyList<TweakDefinition> All { get; } =
    [
        LowLatencyOn,
        MaxFrameRate60, MaxFrameRate117, MaxFrameRate141, MaxFrameRate162, MaxFrameRate237,
        VerticalSyncOff, VerticalSyncOn,
        FramePacingSmoothest, FramePacingCompetitive,
        AdaptiveSyncPlusOn, PrebuiltShadersOn, EnduranceGamingOn,
        TextureFilteringPerformance,
    ];

    /// <summary>Settings for one game at a time, each next to its all-games setting.</summary>
    public static IReadOnlyList<PerGameTweak> PerGame { get; } =
    [
        LowLatencyForGame,
        MaxFrameRate60ForGame, MaxFrameRate117ForGame, MaxFrameRate141ForGame, MaxFrameRate162ForGame, MaxFrameRate237ForGame,
        VerticalSyncOffForGame, TextureFilteringPerformanceForGame,
    ];

    public static IReadOnlyList<ChoiceGroup> Choices { get; } = [MaxFrameRateChoice, VerticalSyncChoice, FramePacingChoice];

    private static TweakDefinition Intel(
        string id, string name, string summary, string whatItDoes, string evidence, IReadOnlyList<Source> sources, EvidenceTier tier,
        uint feature, string featureName, uint value, string valueName) => new(
        id,
        Sections.Gaming,
        name,
        whatItDoes + AllGames,
        evidence,
        sources,
        tier,
        AllGamesUndo,
        [new DriverSettingStep(GpuVendor.Intel, feature, featureName, value, valueName)])
    {
        Summary = summary,
        Group = GpuDriverTweaks.Group,
        DriverVendor = GpuVendor.Intel,
        TakesEffect = TakesEffect.NextGameStart,
        Applicability = OnIntel,
    };

    /// <summary>The same value as an all-games setting, set in one game's own Intel settings instead.</summary>
    private static PerGameTweak ForGame(TweakDefinition allGames, string id, string name, string summary)
    {
        var step = (DriverSettingStep)allGames.Steps.Single();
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
            exePath => [step with { Game = exePath }]);
    }
}
