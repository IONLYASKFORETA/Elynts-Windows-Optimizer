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

    public static IReadOnlyList<TweakDefinition> All { get; } = [LowLatencyOn, VerticalSyncOff, VerticalSyncOn];

    /// <summary>Settings for one game at a time, each next to its all-games setting.</summary>
    public static IReadOnlyList<PerGameTweak> PerGame { get; } = [LowLatencyForGame, VerticalSyncOffForGame];

    public static IReadOnlyList<ChoiceGroup> Choices { get; } = [VerticalSyncChoice];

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
