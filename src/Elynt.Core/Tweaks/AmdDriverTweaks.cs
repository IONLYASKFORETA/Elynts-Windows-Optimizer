using Elynt.Core.Drivers;

namespace Elynt.Core.Tweaks;

/// <summary>
/// AMD's graphics driver settings as tweaks (#96), in the Gaming page's "Graphics driver" group: ADLX's 3D settings,
/// for all games only (whole-PC changes), because ADLX has no settings for one game. Settings the driver won't have on
/// together (Anti-Lag and Chill, Enhanced Sync and VSync) are saved and undone with each change as one. Shown only on
/// PCs with an AMD GPU whose driver settings can be read.
/// </summary>
public static class AmdDriverTweaks
{
    /// <summary>Hidden, rather than shown as not applicable, on a PC without AMD graphics.</summary>
    private static readonly Applicability OnAmd = new(RequiresAll: HardwareTraits.AmdGpu, Hide: true);

    private const string AllGames =
        " This sets it for every game, as AMD Software's global graphics settings do. The app can't set it for one game: " +
        "AMD's driver library has no settings for one game, so set a game's own value in AMD Software, on the game's " +
        "page under Gaming.";

    private const string Undo =
        "Puts back exactly what AMD's settings had, together with any setting the driver switched off because it can't " +
        "be on at the same time. If you changed one of them in AMD Software since, undo leaves your change as it is.";

    private static readonly Source AdlxHeader =
        new("AMD: ADLX SDK, I3DSettings.h (the driver's 3D settings)", "https://github.com/GPUOpen-LibrariesAndSDKs/ADLX/blob/main/SDK/Include/I3DSettings.h");

    public static TweakDefinition AntiLagOn { get; } = Amd(
        "gaming.amd-anti-lag-on",
        "Anti-Lag: On",
        "Keeps the CPU from getting too far ahead of the graphics card when the card is the limit, for less input lag.",
        "Turns on Radeon Anti-Lag at its \"Anti-Lag\" level, so the driver paces the CPU's work to stay just ahead of the " +
        "graphics card. AMD's driver can't have Radeon Chill on at the same time, so it switches Chill off.",
        "AMD says Anti-Lag \"helps reduce input lag in GPU-limited cases by controlling the pace of the CPU work to ensure " +
        "it doesn't get too far ahead of the GPU\", and gives no numbers of its own. Like NVIDIA's and Intel's latency " +
        "modes, it can only help when the graphics card is the limit. When it helps: games held back by the graphics " +
        "card, without a latency option of their own. Anti-Lag Next, AMD's newer level, isn't offered: it works inside " +
        "a game's own code, so it waits for a check on a real PC.",
        [AdlxHeader],
        EvidenceTier.Situational,
        AmdAdlxSettings.AntiLag, "Radeon Anti-Lag", AmdAdlxSettings.Value(true, AmdAdlxSettings.AntiLagLevel), "On, level Anti-Lag");

    private const string FrameRateEvidence =
        "AMD says Frame Rate Target Control \"sets a user-defined target maximum frame rate in full-screen applications " +
        "to reduce GPU power consumption\", and gives no numbers of its own. A cap saves power and heat, and with a " +
        "FreeSync monitor a cap a few frames under the refresh rate keeps the game inside the monitor's variable refresh " +
        "range, which avoids tearing without VSync's extra lag. When it helps: a FreeSync monitor, a card running hot, or " +
        "a fullscreen game with no cap of its own. A cap below what the game could reach costs frames by design.";

    private static TweakDefinition MaxFrameRate(int fps, string forWhat) => Amd(
        $"gaming.amd-max-frame-rate-{fps}",
        $"Max frame rate: {fps} fps",
        $"Caps every fullscreen game at {fps} fps with AMD's Frame Rate Target Control, {forWhat}.",
        $"Turns on AMD's Frame Rate Target Control at {fps} fps, a cap the driver holds in fullscreen games however fast " +
        "they could run. With a FreeSync monitor, pick the cap just under its refresh rate: 117 for 120 Hz, 141 for 144 " +
        "Hz, 162 for 165 Hz and 237 for 240 Hz. 60 suits a 60 Hz screen, or saving power and heat.",
        FrameRateEvidence,
        [AdlxHeader],
        EvidenceTier.Situational,
        AmdAdlxSettings.FrameRateTargetControl, "Frame Rate Target Control", AmdAdlxSettings.Value(true, fps), $"On, {fps} fps");

    public static TweakDefinition MaxFrameRate60 { get; } = MaxFrameRate(60, "for a 60 Hz screen or less power and heat");
    public static TweakDefinition MaxFrameRate117 { get; } = MaxFrameRate(117, "just under a 120 Hz monitor's refresh rate");
    public static TweakDefinition MaxFrameRate141 { get; } = MaxFrameRate(141, "just under a 144 Hz monitor's refresh rate");
    public static TweakDefinition MaxFrameRate162 { get; } = MaxFrameRate(162, "just under a 165 Hz monitor's refresh rate");
    public static TweakDefinition MaxFrameRate237 { get; } = MaxFrameRate(237, "just under a 240 Hz monitor's refresh rate");

    /// <summary>A pick-one of common caps rather than a typed value: every option is an ordinary tweak with exact undo.</summary>
    public static ChoiceGroup MaxFrameRateChoice { get; } = new(
        "gaming.amd-max-frame-rate",
        "Max frame rate",
        "AMD's frame cap for every fullscreen game: with FreeSync, pick the one just under your refresh rate, such as 141 for 144 Hz.",
        "No cap",
        [
            new(MaxFrameRate60.Id, "60 fps"),
            new(MaxFrameRate117.Id, "117 fps"),
            new(MaxFrameRate141.Id, "141 fps"),
            new(MaxFrameRate162.Id, "162 fps"),
            new(MaxFrameRate237.Id, "237 fps"),
        ]);

    public static TweakDefinition EnhancedSyncOn { get; } = Amd(
        "gaming.amd-enhanced-sync-on",
        "Enhanced Sync: On",
        "Stops most tearing with less input lag than VSync, when a game runs faster than your monitor.",
        "Turns on Radeon Enhanced Sync, which shows the newest finished frame at each refresh instead of making the game " +
        "wait, as VSync does. AMD's driver can't have VSync (Wait for Vertical Refresh) on at the same time, so it " +
        "switches VSync off; undo lets it come back in the mode it had.",
        "AMD says Enhanced Sync shows each new frame in step with the monitor \"at a low latency, so no tearing is visible " +
        "between frames\", and, unlike VSync, it \"does not limit the frame rate at the display's refresh rate\". AMD " +
        "gives no numbers of its own. It only changes anything when a game runs faster than the monitor's refresh rate; " +
        "with a FreeSync monitor and a frame cap under the refresh rate, the monitor already stops tearing. When it " +
        "helps: fast games on a monitor without variable refresh, when tearing bothers you and VSync's lag does too.",
        [AdlxHeader],
        EvidenceTier.Situational,
        AmdAdlxSettings.EnhancedSync, "Radeon Enhanced Sync", AmdAdlxSettings.Value(true), "On");

    private const string VerticalSyncEvidence =
        "AMD says VSync \"synchronizes the transition to a new frame of animation with the display update so no tearing " +
        "is visible between frames\" and \"limits the frame rate at the display's refresh rate\", which is where its extra " +
        "input lag comes from. AMD gives no numbers of its own. When it helps: off for competitive games on a fast " +
        "monitor, on to stop tearing.";

    public static TweakDefinition VerticalSyncOff { get; } = Amd(
        "gaming.amd-vsync-off",
        "Vertical sync: Off",
        "Turns VSync off in every game, whatever the game's own setting, for the lowest input lag.",
        "Sets AMD's Wait for Vertical Refresh to \"Always off\", overriding each game's own VSync choice. Off gives the " +
        "lowest input lag; without FreeSync the picture can tear. Enhanced Sync, if it's on, stays on.",
        VerticalSyncEvidence,
        [AdlxHeader],
        EvidenceTier.Situational,
        AmdAdlxSettings.WaitForVerticalRefresh, "Wait for Vertical Refresh",
        AmdAdlxSettings.Value(false, AmdAdlxSettings.VsyncAlwaysOff), "Always off");

    public static TweakDefinition VerticalSyncOn { get; } = Amd(
        "gaming.amd-vsync-on",
        "Vertical sync: On",
        "Turns VSync on in every game, whatever the game's own setting, which stops tearing.",
        "Sets AMD's Wait for Vertical Refresh to \"Always on\", overriding each game's own VSync choice, so every frame " +
        "waits for the monitor. That stops tearing at a little more input lag. AMD's driver can't have Enhanced Sync on " +
        "at the same time, so it switches Enhanced Sync off.",
        VerticalSyncEvidence,
        [AdlxHeader],
        EvidenceTier.Situational,
        AmdAdlxSettings.WaitForVerticalRefresh, "Wait for Vertical Refresh",
        AmdAdlxSettings.Value(true, AmdAdlxSettings.VsyncAlwaysOn), "Always on");

    public static ChoiceGroup VerticalSyncChoice { get; } = new(
        "gaming.amd-vsync",
        "Vertical sync",
        "Overrides each game's VSync: Off gives the lowest input lag, and On stops tearing.",
        "Let the game decide",
        [new(VerticalSyncOff.Id, "Off"), new(VerticalSyncOn.Id, "On")]);

    /// <summary>A power and heat setting rather than a speed one: it lowers the frame rate on purpose.</summary>
    public static TweakDefinition ChillOn { get; } = Amd(
        "gaming.amd-chill-on",
        "Radeon Chill: On",
        "Lowers the frame rate while little moves on screen, for less power, heat and fan noise; it's not a speed setting.",
        "Turns on Radeon Chill, which lowers the frame rate while little moves in the game and raises it again as you " +
        "move, within the range set in AMD Software. It's a power and heat setting: games use less power and run cooler " +
        "and quieter, at a lower frame rate when the action is calm. AMD's driver can't have Anti-Lag or Radeon Boost on " +
        "at the same time, so it switches them off.",
        "AMD says Chill \"conserves GPU power and reduces heat by adjusting the FPS based on the intensity of in-game " +
        "movement\", and gives no numbers of its own. It saves power by showing fewer frames, so it never makes a game " +
        "faster. When it helps: a laptop or a small case running hot or loud, or slower games where saving power matters " +
        "more than the frame rate.",
        [AdlxHeader],
        EvidenceTier.Situational,
        AmdAdlxSettings.Chill, "Radeon Chill", AmdAdlxSettings.Value(true), "On") with { Purpose = TweakPurpose.PowerAndHeat };

    public static IReadOnlyList<TweakDefinition> All { get; } =
    [
        AntiLagOn,
        MaxFrameRate60, MaxFrameRate117, MaxFrameRate141, MaxFrameRate162, MaxFrameRate237,
        EnhancedSyncOn,
        VerticalSyncOff, VerticalSyncOn,
        ChillOn,
    ];

    public static IReadOnlyList<ChoiceGroup> Choices { get; } = [MaxFrameRateChoice, VerticalSyncChoice];

    private static TweakDefinition Amd(
        string id, string name, string summary, string whatItDoes, string evidence, IReadOnlyList<Source> sources, EvidenceTier tier,
        uint feature, string featureName, uint value, string valueName) => new(
        id,
        Sections.Gaming,
        name,
        whatItDoes + AllGames,
        evidence,
        sources,
        tier,
        Undo,
        [new DriverSettingStep(GpuVendor.Amd, feature, featureName, value, valueName)])
    {
        Summary = summary,
        Group = GpuDriverTweaks.Group,
        DriverVendor = GpuVendor.Amd,
        TakesEffect = TakesEffect.NextGameStart,
        Applicability = OnAmd,
    };
}
