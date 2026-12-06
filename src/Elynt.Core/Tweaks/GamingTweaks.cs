using Elynt.Core.Boot;
using Elynt.Core.Power;
using Elynt.Core.Registry;

namespace Elynt.Core.Tweaks;

public static class GamingTweaks
{
    private const string MouseKey = @"Control Panel\Mouse";

    public static TweakDefinition EnhancePointerPrecisionOff { get; } = new(
        Id: "gaming.enhance-pointer-precision-off",
        Section: Sections.Gaming,
        Name: "Turn off Enhance pointer precision",
        WhatItDoes:
            "Turns off Windows mouse acceleration, so the same hand movement always moves the cursor the same distance, " +
            "however fast you move. Games that use the Windows cursor get 1:1 aim. Games that read raw mouse input are " +
            "not affected either way. The desktop cursor may feel slower at first.",
        Evidence:
            "Microsoft documents that cursor messages (WM_MOUSEMOVE) have pointer acceleration applied while raw input " +
            "(WM_INPUT) has none. Acceleration depends on speed, so the same movement lands in different places, which " +
            "works against muscle memory. The benefit is consistent aim, not more FPS.",
        Sources:
        [
            new("Microsoft: Taking advantage of high-definition mouse movement",
                "https://learn.microsoft.com/en-us/windows/win32/dxtecharts/taking-advantage-of-high-dpi-mouse-movement"),
            new("How-To Geek: What is Enhance Pointer Precision in Windows?",
                "https://www.howtogeek.com/321763/what-is-enhance-pointer-precision-in-windows/"),
        ],
        Tier: EvidenceTier.Proven,
        Undo: "Puts back exactly the values that were there before. Windows' own defaults are 1, 6 and 10.",
        Steps:
        [
            new RegistryValueStep(new(RegistryRoot.CurrentUser, MouseKey, "MouseSpeed"), RegistryValue.String("0")),
            new RegistryValueStep(new(RegistryRoot.CurrentUser, MouseKey, "MouseThreshold1"), RegistryValue.String("0")),
            new RegistryValueStep(new(RegistryRoot.CurrentUser, MouseKey, "MouseThreshold2"), RegistryValue.String("0")),
        ],
        Refresh: SessionRefresh.MouseSettings)
    {
        Summary = "Stops Windows speeding the pointer up, so your aim matches how far your hand moves.",
        Reversibility = Reversibility.Reversible,
        Risks = RiskFlags.None,
        Applicability = Applicability.Always,
        // Instant, but the signed-in session must re-read the mouse settings, which a profile running in the
        // service can't do.
        ProfileEligible = false,
    };

    private static readonly Source X3dParking = new(
        "Hardware Busters: Ryzen 9 7950X3D core parking problem and solution",
        "https://hwbusters.com/cpu/amd-ryzen-9-7950x3d-core-parking-problem-solution/3/");

    private static readonly Source MicrosoftGamingOptions = new(
        "Microsoft Support: Options to optimize gaming performance in Windows 11 (as quoted by ElevenForum)",
        "https://www.elevenforum.com/t/options-to-optimize-gaming-performance-in-windows-11.9492/");

    /// <summary>Dual-CCD X3D CPUs park the non-cache CCD while a game runs; that needs Balanced, Game Mode and Game Bar.</summary>
    public static HardwareNote X3dCoreParking { get; } = new(
        HardwareTraits.DualCcdX3dCpu,
        "Your CPU is a dual-CCD Ryzen X3D. It keeps games on the 3D V-Cache cores by parking the other cores, and that " +
        "only works with the Balanced power plan, Game Mode on and Xbox Game Bar installed. Keep all three, or games " +
        "can lose performance.");

    public static TweakDefinition GameModeOn { get; } = new(
        Id: "gaming.game-mode-on",
        Section: Sections.Gaming,
        Name: "Keep Game Mode on",
        WhatItDoes:
            "Turns on Windows Game Mode (Settings > Gaming > Game Mode). While a game runs, Windows holds back Windows " +
            "Update installs and restart notifications and gives the game priority. It is on by default; this makes sure " +
            "it stays on.",
        Evidence:
            "Microsoft recommends Game Mode on for gaming. Independent results are mixed: a small 2026 MakeUseOf test " +
            "found slightly lower FPS with it on in two of three CPU-bound games and slightly higher in Warzone. On " +
            "dual-CCD Ryzen X3D CPUs it is part of the chain that keeps games on the V-Cache cores, so it matters there. " +
            "When it helps: X3D CPUs, and PCs where updates or notifications interrupt games. Measure if unsure.",
        Sources:
        [
            MicrosoftGamingOptions,
            new("MakeUseOf: I disabled Game Mode and gained back CPU performance",
                "https://www.makeuseof.com/disabled-game-mode-gained-back-cpu-performance-didnt-know-lost"),
            X3dParking,
        ],
        Tier: EvidenceTier.Situational,
        Undo: "Puts back exactly the value that was there before (or removes it if there wasn't one, which Windows reads as on).",
        Steps:
        [
            new RegistryValueStep(new(RegistryRoot.CurrentUser, @"Software\Microsoft\GameBar", "AutoGameModeEnabled"), RegistryValue.DWord(1)),
        ])
    {
        Summary = "Keeps Game Mode on, so Windows holds back update installs and restart notifications while you play.",
        ProfileEligible = true,
        HardwareNotes = [X3dCoreParking],
    };

    /// <summary>DLSS Frame Generation on RTX 40/50 cards needs HAGS on.</summary>
    public static HardwareNote FrameGenerationNeedsHags { get; } = new(
        HardwareTraits.FrameGenerationGpu,
        "Your NVIDIA RTX 40 or 50 series card can use DLSS Frame Generation, which needs hardware-accelerated GPU " +
        "scheduling on. If you use Frame Generation, keep this on: with it off, games grey out the option.");

    public static HardwareNote LaptopPower { get; } = new(
        HardwareTraits.Laptop,
        "On a laptop this uses more power and makes more heat, so the battery drains faster. Consider it only while " +
        "plugged in.");

    public static TweakDefinition HardwareGpuSchedulingOn { get; } = new(
        Id: "gaming.hags-on",
        Section: Sections.Gaming,
        Name: "Turn on hardware-accelerated GPU scheduling (HAGS)",
        WhatItDoes:
            "Lets the graphics card schedule its own work instead of Windows doing it on the CPU (Settings > System > " +
            "Display > Graphics > Hardware-accelerated GPU scheduling). Takes effect after a restart.",
        Evidence:
            "Microsoft describes HAGS as cutting scheduling overhead, without promising more FPS. GamersNexus measured " +
            "differences mostly within 2%, with a small loss in one CPU-limited game. It is required for NVIDIA DLSS " +
            "Frame Generation. When it helps: RTX 40 and 50 series cards using Frame Generation. Otherwise it is " +
            "neutral; try it both ways if a game stutters.",
        Sources:
        [
            new("Microsoft DirectX blog: Hardware-accelerated GPU scheduling",
                "https://devblogs.microsoft.com/directx/hardware-accelerated-gpu-scheduling/"),
            new("GamersNexus: Hardware-accelerated GPU scheduling benchmarks",
                "https://gamersnexus.net/guides/3599-windows-10-hardware-accelerated-gpu-scheduling-benchmarks"),
            new("igor'sLAB: DLSS 3 Frame Generation needs HAGS",
                "https://www.igorslab.de/en/dlss-3-frame-generierung-in-windows-10-aktivieren/"),
        ],
        Tier: EvidenceTier.Situational,
        Undo: "Puts back exactly the value that was there before, then needs a restart.",
        Steps:
        [
            new RegistryValueStep(
                new(RegistryRoot.LocalMachine, @"SYSTEM\CurrentControlSet\Control\GraphicsDrivers", "HwSchMode"),
                RegistryValue.DWord(2)),
        ])
    {
        Summary = "Lets the graphics card schedule its own work instead of Windows doing it on the CPU.",
        Risks = RiskFlags.NeedsReboot,
        Applicability = new(RequiresAny: HardwareTraits.NvidiaGpu | HardwareTraits.AmdGpu | HardwareTraits.IntelGpu),
        HardwareNotes = [FrameGenerationNeedsHags],
    };

    public static TweakDefinition GlobalTimerResolution { get; } = new(
        Id: "gaming.global-timer-resolution",
        Section: Sections.Gaming,
        Name: "Make timer resolution requests system-wide",
        WhatItDoes:
            "Since Windows 10 2004, a program that asks for a finer timer (for example 1 ms or 0.5 ms) only gets it for " +
            "itself, and on Windows 11 loses it while its window is minimized or hidden. This puts back the older " +
            "behaviour: any request, from a game or a timer tool, applies to the whole PC. The app doesn't hold a timer " +
            "request itself. Takes effect after a restart.",
        Evidence:
            "Microsoft documents the per-process change in timeBeginPeriod. The measurable effect is how precisely " +
            "Sleep() wakes up, which matters for software frame limiters and some game loops; valleyofdoom's " +
            "MeasureSleep shows it. Microsoft says the registry value is for debugging, and no reputable benchmark " +
            "shows FPS gains. When it helps: frame limiters that rely on Sleep(), with a timer tool running. Most games " +
            "already raise their own timer.",
        Sources:
        [
            new("Microsoft: timeBeginPeriod function",
                "https://learn.microsoft.com/en-us/windows/win32/api/timeapi/nf-timeapi-timebeginperiod"),
            new("valleyofdoom: TimerResolution and MeasureSleep", "https://github.com/valleyofdoom/TimerResolution"),
        ],
        Tier: EvidenceTier.Situational,
        Undo: "Puts back exactly the value that was there before (normally it doesn't exist), then needs a restart.",
        Steps:
        [
            new RegistryValueStep(
                new(RegistryRoot.LocalMachine, @"SYSTEM\CurrentControlSet\Control\Session Manager\kernel", "GlobalTimerResolutionRequests"),
                RegistryValue.DWord(1)),
        ])
    {
        Summary = "Lets a finer timer that a game or timer tool asks for apply to the whole PC, as before Windows 10 2004.",
        Risks = RiskFlags.NeedsReboot,
        HardwareNotes = [LaptopPower],
    };

    public static TweakDefinition WindowedGamesOptimizationsOn { get; } = new(
        Id: "gaming.windowed-games-optimizations-on",
        Section: Sections.Gaming,
        Name: "Keep Optimizations for windowed games on",
        WhatItDoes:
            "Turns on Settings > System > Display > Graphics > Optimizations for windowed games. Older DirectX 10 and 11 " +
            "games running windowed or borderless switch to the modern flip presentation model, which lowers latency and " +
            "lets them use variable refresh rate (G-SYNC, FreeSync) and Auto HDR. Other graphics settings stored next to " +
            "it are left as they are. Games pick it up the next time they start.",
        Evidence:
            "Microsoft lists lower frame latency plus Auto HDR and VRR support as the benefits, and turning on Auto HDR " +
            "forces this setting on. Where Windows stores it (SwapEffectUpgradeEnable in DirectXUserGlobalSettings) is " +
            "not documented by Microsoft; it is what the Settings switch writes on Windows 11. Rarely, one game " +
            "misbehaves with it; it can be turned off for just that game in the same Settings page.",
        Sources:
        [
            new("Microsoft Support: Optimizations for windowed games in Windows 11",
                "https://support.microsoft.com/en-us/topic/3f006843-2c7e-4ed0-9a5e-f9389e535952"),
            new("Microsoft DirectX blog: Updates in graphics and gaming", "https://devblogs.microsoft.com/directx/?p=5822"),
        ],
        Tier: EvidenceTier.Proven,
        Undo:
            "Puts back exactly the value that was there before. If you changed other graphics settings since, those are " +
            "kept and only this one goes back.",
        Steps:
        [
            new RegistryListItemStep(
                new(RegistryRoot.CurrentUser, @"Software\Microsoft\DirectX\UserGpuPreferences", "DirectXUserGlobalSettings"),
                RegistryListFormat.SemicolonPairs, "SwapEffectUpgradeEnable", "1"),
        ])
    {
        Summary = "Gives older windowed and borderless games lower latency, variable refresh rate and Auto HDR.",
    };

    private const string UserGpuPreferences = @"Software\Microsoft\DirectX\UserGpuPreferences";

    private static readonly RegistryLocation DirectXUserGlobalSettings =
        new(RegistryRoot.CurrentUser, UserGpuPreferences, "DirectXUserGlobalSettings");

    private static readonly Source GraphicsSettingsPage = new(
        "Microsoft DirectX blog: Navigating the redesigned Graphics settings page",
        "https://devblogs.microsoft.com/directx/navigating-the-redesigned-graphics-settings-page");

    public static TweakDefinition VariableRefreshRateOn { get; } = new(
        Id: "gaming.variable-refresh-rate-on",
        Section: Sections.Gaming,
        Name: "Turn on Windows' variable refresh rate",
        WhatItDoes:
            "Turns on Settings > System > Display > Graphics > Variable refresh rate. DirectX 11 games that run full " +
            "screen without their own variable refresh rate support then get it from Windows, so the screen waits for " +
            "each frame instead of tearing. Other graphics settings stored next to it are left as they are. Games pick " +
            "it up the next time they start.",
        Evidence:
            "Microsoft says the switch \"enables VRR support for DirectX 11 full screen games that do not support VRR " +
            "natively\", with FreeSync, G-SYNC and VESA Adaptive-Sync, and that it only appears with a VRR display. " +
            "When it helps: older DirectX 11 games played full screen on a VRR monitor. Games with their own VRR " +
            "support, DirectX 12 and Vulkan games, and windowed games aren't affected. It smooths the picture; it " +
            "doesn't raise FPS. Where Windows stores it (VRROptimizeEnable in DirectXUserGlobalSettings) comes from " +
            "community guides, not from Microsoft.",
        Sources:
        [
            GraphicsSettingsPage,
            new("ElevenForum: Enable or disable variable refresh rate for games in Windows 11",
                "https://www.elevenforum.com/t/enable-or-disable-variable-refresh-rate-for-games-in-windows-11.12052"),
        ],
        Tier: EvidenceTier.Situational,
        Undo:
            "Puts back exactly the value that was there before. If you changed other graphics settings since, those are " +
            "kept and only this one goes back.",
        Steps: [new RegistryListItemStep(DirectXUserGlobalSettings, RegistryListFormat.SemicolonPairs, "VRROptimizeEnable", "1")])
    {
        Summary = "Gives older DirectX 11 games without their own variable refresh rate support VRR from Windows.",
        Applicability = new(RequiresAll: HardwareTraits.VrrDisplay),
    };

    private const string AutoHdrWhatItDoes =
        "Auto HDR makes DirectX 11 and 12 games that were made for ordinary screens show in HDR, with brighter " +
        "highlights and richer colour. It changes how games look, not how fast they run, and it turns on Optimizations " +
        "for windowed games with it.";

    private const string AutoHdrEvidence =
        "Microsoft says Auto HDR \"automatically upgrades the rendering of color in existing DirectX 10 thru DirectX 12 " +
        "games\" on an HDR display. It is extra work for the graphics card after each frame, so it may cost a little " +
        "FPS; no measurement was found. In Windows 11 24H2 it made some games crash or show wrong colours until a fix " +
        "in early 2025, so keep Windows updated. When it helps: an HDR display and games with no HDR of their own, if " +
        "you like the look. Where Windows stores it (AutoHDREnable in DirectX's graphics settings) comes from " +
        "community guides, not from Microsoft.";

    private static readonly IReadOnlyList<Source> AutoHdrSources =
    [
        GraphicsSettingsPage,
        new("Microsoft Support: Optimizations for windowed games in Windows 11",
            "https://support.microsoft.com/en-us/topic/3f006843-2c7e-4ed0-9a5e-f9389e535952"),
        new("PCWorld: Windows 11's Auto HDR works again",
            "https://www.pcworld.com/article/2593590/windows-11s-auto-hdr-works-again-but-you-have-to-manually-update-first.html"),
    ];

    public static TweakDefinition AutoHdrOn { get; } = new(
        Id: "gaming.auto-hdr-on",
        Section: Sections.Gaming,
        Name: "Turn on Auto HDR for all games",
        WhatItDoes:
            AutoHdrWhatItDoes + " This turns on Settings > System > Display > HDR > Auto HDR for every game. Other " +
            "graphics settings stored next to it are left as they are. Games pick it up the next time they start.",
        Evidence: AutoHdrEvidence,
        Sources: AutoHdrSources,
        Tier: EvidenceTier.Situational,
        Undo:
            "Puts back exactly the value that was there before. If you changed other graphics settings since, those are " +
            "kept and only this one goes back.",
        Steps: [new RegistryListItemStep(DirectXUserGlobalSettings, RegistryListFormat.SemicolonPairs, "AutoHDREnable", "1")])
    {
        Summary = "Shows games made for ordinary screens in HDR on an HDR display: a picture setting, not a speed one.",
        Purpose = TweakPurpose.Picture,
        Applicability = new(RequiresAll: HardwareTraits.HdrDisplay),
    };

    public static TweakDefinition IdleGameFullSpeedOnBattery { get; } = new(
        Id: "gaming.idle-game-full-speed-on-battery",
        Section: Sections.Gaming,
        Name: "Keep an idle game at full speed on battery",
        WhatItDoes:
            "On battery, Windows lowers a game in front to a slower, power-saving class when you haven't touched the " +
            "keyboard or mouse for a while, such as during a cutscene or an in-game benchmark. This stops it doing that. " +
            "Takes effect after a restart.",
        Evidence:
            "Microsoft documents that \"Windows may lower the QoS policy of a foreground application to Medium QoS after " +
            "a period of user inactivity\" on battery, and that it \"should be disabled when testing on battery (for " +
            "example, running performance benchmarks)\". It arrived in Windows 11 24H2 in 2025. Whether controller " +
            "input counts as you being there isn't documented. When it helps: laptops and handhelds playing on battery, " +
            "in cutscenes, benchmarks and controller play. It uses more battery. Whether it needs the restart is " +
            "checked on a real PC before it reaches the stable channel.",
        Sources:
        [
            new("Microsoft: Quality of Service", "https://learn.microsoft.com/en-us/windows/win32/procthread/quality-of-service"),
        ],
        Tier: EvidenceTier.Situational,
        Undo: "Puts back exactly the value that was there before (normally it doesn't exist), then needs a restart.",
        Steps:
        [
            new RegistryValueStep(
                new(RegistryRoot.LocalMachine, @"SYSTEM\CurrentControlSet\Control\Power\PowerThrottling", "DisableUserPresenceQos"),
                RegistryValue.DWord(1)),
        ])
    {
        Summary = "Stops Windows slowing a game on battery when you haven't touched the keyboard or mouse for a while.",
        Risks = RiskFlags.NeedsReboot,
        Applicability = new(RequiresAny: HardwareTraits.Laptop | HardwareTraits.Handheld),
    };

    public static TweakDefinition CommunicationsDuckingOff { get; } = new(
        Id: "gaming.communications-ducking-off",
        Section: Sections.Gaming,
        Name: "Stop Windows lowering game sound during voice chat",
        WhatItDoes:
            "Sets the Sound control panel's Communications tab to \"Do nothing\". By default, when Windows sees a voice " +
            "call starting (Discord, in-game voice), it turns every other sound down by 80%, the game included. With " +
            "this, the game keeps its volume. It applies to the next call.",
        Evidence:
            "This is about hearing the game, not FPS. Windows' default reduces other sounds by 80% when it detects " +
            "communications audio; \"Do nothing\" is the Communications tab's own choice (UserDuckingPreference 3). " +
            "When it helps: anyone using voice chat while they play.",
        Sources:
        [
            new("Wisechecker: Disable communications ducking in Windows 11",
                "https://wisechecker.com/disable-communications-ducking-globally-windows-11/"),
            new("Winhance docs: Sound settings", "https://winhance.net/docs/features/optimizations/sound.html"),
        ],
        Tier: EvidenceTier.Situational,
        Undo: "Puts back exactly the choice that was there before (normally none, which Windows reads as reduce by 80%).",
        Steps:
        [
            new RegistryValueStep(new(RegistryRoot.CurrentUser, @"Software\Microsoft\Multimedia\Audio", "UserDuckingPreference"), RegistryValue.DWord(3)),
        ])
    {
        Summary = "Keeps game sound at full volume when voice chat starts, instead of Windows turning it down by 80%.",
    };

    /// <summary>The "hotkey active" bit of Sticky Keys' and Filter Keys' flags (SKF_HOTKEYACTIVE, FKF_HOTKEYACTIVE).</summary>
    private const uint ShortcutFlag = 0x4;

    public static TweakDefinition AccessibilityShortcutsOff { get; } = new(
        Id: "gaming.accessibility-shortcuts-off",
        Section: Sections.Gaming,
        Name: "Turn off the Sticky Keys and Filter Keys shortcuts",
        WhatItDoes:
            "Stops pressing Shift five times from opening the Sticky Keys prompt, and holding right Shift for eight " +
            "seconds from opening the Filter Keys one. Either prompt pulls you out of a full-screen game. Sticky Keys " +
            "and Filter Keys themselves, and their other settings, stay as they are, so you can still switch them on in " +
            "Settings > Accessibility > Keyboard. It takes effect at once.",
        Evidence:
            "It fixes a real interruption in games that use Shift a lot, and has no effect on FPS. Microsoft documents " +
            "each shortcut as one bit of the feature's settings (SKF_HOTKEYACTIVE and FKF_HOTKEYACTIVE); only that bit " +
            "changes. When it helps: anyone who holds or taps Shift in games.",
        Sources:
        [
            new("Microsoft: STICKYKEYS structure", "https://learn.microsoft.com/en-us/windows/win32/api/winuser/ns-winuser-stickykeys"),
            new("Microsoft: FILTERKEYS structure", "https://learn.microsoft.com/en-us/windows/win32/api/winuser/ns-winuser-filterkeys"),
        ],
        Tier: EvidenceTier.Proven,
        Undo:
            "Puts back exactly the values that were there before. If you changed other accessibility settings since, " +
            "those are kept and only the shortcuts come back.",
        Steps:
        [
            // Windows' defaults when the values are missing: 510 and 126, both with the shortcut on.
            new RegistryFlagStep(new(RegistryRoot.CurrentUser, @"Control Panel\Accessibility\StickyKeys", "Flags"), ShortcutFlag, On: false, WindowsDefault: 510),
            new RegistryFlagStep(new(RegistryRoot.CurrentUser, @"Control Panel\Accessibility\Keyboard Response", "Flags"), ShortcutFlag, On: false, WindowsDefault: 126),
        ],
        Refresh: SessionRefresh.AccessibilityShortcuts)
    {
        Summary = "Stops the Sticky Keys and Filter Keys prompts popping up and pulling you out of a game when you hold Shift.",
    };

    public static TweakDefinition MultiplaneOverlayOff { get; } = new(
        Id: "gaming.multiplane-overlay-off",
        Section: Sections.Gaming,
        Name: "Turn off multiplane overlay",
        WhatItDoes:
            "Turns off multiplane overlay (MPO), the display hardware feature Windows uses to put windows, video and the " +
            "desktop on screen without the graphics card redrawing them. Only for flicker, black or white screens, or " +
            "desktop and browser stutter, often with more than one monitor. It is a fix, not a speed tweak: the " +
            "graphics card does that work again, which costs a little power. Takes effect after a restart.",
        Evidence:
            "Microsoft documents MPO as composing the screen in display hardware \"without having to involve the CPU or " +
            "use up other system resources\". Reports of flicker and black screens with it go back to 2021, when NVIDIA " +
            "shipped its own fix. No source claims an FPS gain. Users report that this value (DisableOverlays) works on " +
            "current Windows 11 and that NVIDIA's older one no longer does; one says it broke variable refresh rate. " +
            "When it helps: only on a PC with those display problems. It is checked on a real PC before it reaches the " +
            "stable channel.",
        Sources:
        [
            new("Microsoft: Multiplane overlay support",
                "https://learn.microsoft.com/en-us/windows-hardware/drivers/display/multiplane-overlay-support"),
            new("Neowin: Microsoft, AMD and NVIDIA are all sleeping on Windows 11 MPO display issues",
                "https://www.neowin.net/amp/microsoft-amd-nvidia-are-all-sleeping-on-windows-11-mpo-display-issues/"),
            new("Guru3D forums: Disabling MPO in 2025", "https://forums.guru3d.com/goto/post?id=6305178"),
        ],
        Tier: EvidenceTier.Situational,
        Undo: "Puts back exactly the value that was there before (normally it doesn't exist), then needs a restart.",
        Steps:
        [
            new RegistryValueStep(
                new(RegistryRoot.LocalMachine, @"SYSTEM\CurrentControlSet\Control\GraphicsDrivers", "DisableOverlays"),
                RegistryValue.DWord(1)),
        ])
    {
        Summary = "A fix for flicker, black screens or desktop stutter, not a speed tweak: turns off multiplane overlay.",
        Purpose = TweakPurpose.Fix,
        Risks = RiskFlags.NeedsReboot,
    };

    public static TweakDefinition UsePlatformClockRemoved { get; } = new(
        Id: "gaming.useplatformclock-removed",
        Section: Sections.Gaming,
        Name: "Remove a forced useplatformclock",
        WhatItDoes:
            "Removes the useplatformclock boot setting that some \"optimizer\" guides tell you to set. With it removed, " +
            "Windows goes back to choosing its own timer, which on modern PCs is the fast TSC instead of the slower HPET. " +
            "Shows as on when the setting isn't forced, which is the Windows default. Takes effect after a restart.",
        Evidence:
            "Microsoft documents that when QueryPerformanceCounter has to use HPET or the ACPI timer, every call needs a " +
            "system call and costs about 0.8 to 1 microseconds, while the TSC costs tens of cycles. Games call it many " +
            "times per frame. BCDEdit's own documentation says useplatformclock is for debugging only. The benefit is " +
            "putting the default back, not a gain beyond it.",
        Sources:
        [
            new("Microsoft: Acquiring high-resolution time stamps",
                "https://learn.microsoft.com/en-us/windows/win32/sysinfo/acquiring-high-resolution-time-stamps"),
            new("Microsoft: BCDEdit /set", "https://learn.microsoft.com/en-us/windows-hardware/drivers/devtest/bcdedit--set"),
        ],
        Tier: EvidenceTier.Proven,
        Undo: "Sets useplatformclock back to exactly the value it had before, then needs a restart.",
        Steps: [new BootSettingStep("useplatformclock", null)])
    {
        Summary = "Removes a boot setting some guides force, so Windows goes back to choosing its own faster timer.",
        Risks = RiskFlags.NeedsReboot,
    };

    private static readonly Source UltimatePerformanceAnnouncement = new(
        "Windows blog: Ultimate Performance power plan (as quoted by winhelponline)",
        "https://www.winhelponline.com/blog/what-is-ultimate-performance-plan-in-windows-10-power-options/");

    private const string PowerPlanEvidence =
        "No reputable, methodical Windows 11 benchmark shows a consistent FPS gain over Balanced on modern CPUs; the " +
        "possible gain is in 1% lows on some desktops, because cores don't drop to low clocks between frames. It costs " +
        "idle power and heat. On dual-CCD Ryzen X3D CPUs it makes games slower, because core parking needs Balanced. " +
        "When it helps: desktops with stutter you can measure. Measure 1% lows before and after.";

    private const string PlanHidesPowerModes =
        "Windows' power modes only exist on the Balanced plan, so power mode Best performance stops applying while this " +
        "plan is on.";

    public static TweakDefinition HighPerformancePlan { get; } = new(
        Id: "gaming.high-performance-plan",
        Section: Sections.Gaming,
        Name: "Use the High performance power plan",
        WhatItDoes:
            "Switches to Windows' High performance power plan, which keeps the CPU at higher clocks and stops it saving " +
            "power as aggressively between bursts of work. " + PlanHidesPowerModes,
        Evidence: PowerPlanEvidence,
        Sources:
        [
            new("Microsoft: Powercfg command-line options",
                "https://learn.microsoft.com/en-us/windows-hardware/design/device-experiences/powercfg-command-line-options"),
            X3dParking,
        ],
        Tier: EvidenceTier.Situational,
        Undo: "Switches back to exactly the plan that was active before.",
        Steps: [new PowerPlanStep(PowerPlans.HighPerformance, "High performance")])
    {
        Summary = "Switches to the High performance power plan, which keeps the CPU at higher clocks between bursts of work.",
        ProfileEligible = true,
        HardwareNotes = [X3dCoreParking, LaptopPower],
    };

    public static TweakDefinition UltimatePerformancePlan { get; } = new(
        Id: "gaming.ultimate-performance-plan",
        Section: Sections.Gaming,
        Name: "Use the Ultimate Performance power plan",
        WhatItDoes:
            "Adds Windows' hidden Ultimate Performance plan and switches to it. It goes further than High performance, " +
            "removing the small delays of fine-grained power management. Microsoft made it for workstations, not games. " +
            PlanHidesPowerModes,
        Evidence: PowerPlanEvidence,
        Sources:
        [
            UltimatePerformanceAnnouncement,
            new("Microsoft: Powercfg command-line options",
                "https://learn.microsoft.com/en-us/windows-hardware/design/device-experiences/powercfg-command-line-options"),
            X3dParking,
        ],
        Tier: EvidenceTier.Situational,
        Undo: "Switches back to exactly the plan that was active before, and deletes the plan the app added.",
        Steps:
        [
            new PowerPlanStep(PowerPlans.ElyntUltimatePerformance, "Ultimate Performance", PowerPlans.UltimatePerformanceTemplate),
        ])
    {
        Summary = "Adds Windows' hidden Ultimate Performance power plan, made for workstations, and switches to it.",
        ProfileEligible = true,
        HardwareNotes = [X3dCoreParking, LaptopPower],
    };

    /// <summary>Only one power plan can be active, so the two plans are one pick-one row.</summary>
    public static ChoiceGroup PowerPlanChoice { get; } = new(
        Id: "gaming.power-plan",
        Name: "Power plan",
        Summary: "Which plan Windows runs. High performance keeps the CPU at full speed sooner.",
        DefaultLabel: "Windows default",
        Options: [new(HighPerformancePlan.Id, "High performance"), new(UltimatePerformancePlan.Id, "Ultimate")]);

    public static TweakDefinition BestPerformancePowerMode { get; } = new(
        Id: "gaming.best-performance-power-mode",
        Section: Sections.Gaming,
        Name: "Power mode: Best performance",
        WhatItDoes:
            "Sets Windows' power mode (Settings > System > Power & battery > Power mode) to Best performance, plugged in " +
            "and on battery, on top of the Balanced plan. Windows stops power throttling for every app and favours speed " +
            "over saving power; on a laptop the maker can raise its own power limits with it. It takes effect at once. " +
            "The plan stays Balanced, so Ryzen X3D core parking keeps working. Power modes only exist on the Balanced " +
            "plan: with the power plan set to High performance or Ultimate, this doesn't apply.",
        Evidence:
            "Microsoft documents the power slider as overlays on the Balanced plan, and says that in Best performance " +
            "all apps are opted out of power throttling. No reputable FPS test was found, and on laptops the effect " +
            "depends on each maker's settings. When it helps: laptops, and desktops on the Balanced plan, in CPU-limited " +
            "games. It costs battery and heat. A game held back by the graphics card won't gain. Microsoft documents no " +
            "supported way for an app to set it, so it is checked on a real PC before it reaches the stable channel.",
        Sources:
        [
            new("Microsoft: Customize the Windows performance power slider",
                "https://learn.microsoft.com/en-us/windows-hardware/customize/desktop/customize-power-slider"),
            new("Windows blog: Introducing Power Throttling",
                "https://blogs.windows.com/windowsexperience/2017/04/18/introducing-power-throttling/"),
        ],
        Tier: EvidenceTier.Situational,
        Undo: "Puts back exactly the power mode that was set before, plugged in and on battery.",
        Steps: [new PowerModeStep(PowerModes.BestPerformance)])
    {
        Summary = "Sets Windows' power slider to its top setting while keeping the Balanced plan; takes effect at once.",
        ProfileEligible = true,
        HardwareNotes = [LaptopPower],
    };

    public static PerGameTweak FullscreenOptimizationsOff { get; } = new(
        new TweakDefinition(
            Id: "gaming.fullscreen-optimizations-off",
            Section: Sections.Gaming,
            Name: "Turn off fullscreen optimizations for a game",
            WhatItDoes:
                "Ticks \"Disable fullscreen optimizations\" on one game's Compatibility tab, so that game runs in true " +
                "exclusive fullscreen instead of Windows' optimized borderless mode. Choose the game's .exe; any other " +
                "compatibility settings on it are kept. You lose fast Alt+Tab and some overlays in that game.",
            Evidence:
                "Microsoft's telemetry shows fullscreen optimizations perform as well as or better than exclusive " +
                "fullscreen for almost all users, and Microsoft advises turning them off only for a specific game that " +
                "shows lower performance or input lag with them. When it helps: one game that stutters or feels laggy " +
                "in fullscreen. Never as a global setting.",
            Sources:
            [
                new("Microsoft DirectX blog: Demystifying fullscreen optimizations",
                    "https://devblogs.microsoft.com/directx/demystifying-full-screen-optimizations"),
            ],
            Tier: EvidenceTier.Situational,
            Undo:
                "Puts back exactly what the game's compatibility settings were. If you changed other compatibility " +
                "settings since, those are kept.",
            Steps: [])
        {
            Summary = "Runs one game in true exclusive fullscreen instead of Windows' optimized borderless mode.",
        },
        exePath =>
        [
            new RegistryListItemStep(
                new(RegistryRoot.CurrentUser, @"Software\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Layers", exePath),
                RegistryListFormat.CompatibilityLayers, "DISABLEDXMAXIMIZEDWINDOWEDMODE", null),
        ]);

    /// <summary>
    /// One game's graphics settings: Windows keeps them in a value named after the game's .exe, as a list of items
    /// (GPU choice, Auto HDR), so each per-game tweak sets only its own item.
    /// </summary>
    private static RegistryLocation GameGraphicsSettings(string exePath) => new(RegistryRoot.CurrentUser, UserGpuPreferences, exePath);

    public static PerGameTweak GpuPreferenceHighPerformance { get; } = new(
        new TweakDefinition(
            Id: "gaming.gpu-preference-high-performance",
            Section: Sections.Gaming,
            Name: "Run a game on the graphics card",
            WhatItDoes:
                "Sets one game's choice in Settings > System > Display > Graphics to \"High performance\", so Windows " +
                "runs it on the graphics card instead of the integrated graphics. Choose the game's .exe; its other " +
                "graphics settings are kept. The game picks it up the next time it starts.",
            Evidence:
                "On a PC with two GPUs, Windows decides which one each game runs on, and NVIDIA says Windows' choice " +
                "overrides the NVIDIA Control Panel. Windows sometimes leaves a game on the integrated graphics, which is " +
                "many times slower. The value follows DirectX's documented GPU preference, where 2 means high " +
                "performance. When it helps: laptops with integrated and dedicated graphics, and desktops with two " +
                "GPUs, for a game that runs on the wrong one. With one GPU it does nothing.",
            Sources:
            [
                GraphicsSettingsPage,
                new("NVIDIA Control Panel help: Setting the preferred graphics processor",
                    "https://www.nvidia.com/content/Control-Panel-Help/vLatest/en-us/mergedProjects/nv3d/Setting_the_preferred_graphics_processor.htm"),
                new("Microsoft: DXGI_GPU_PREFERENCE",
                    "https://learn.microsoft.com/en-us/windows/win32/api/dxgi1_6/ne-dxgi1_6-dxgi_gpu_preference"),
            ],
            Tier: EvidenceTier.Proven,
            Undo:
                "Puts back exactly the GPU choice the game had (usually \"Let Windows decide\"). Its other graphics " +
                "settings are kept.",
            Steps: [])
        {
            Summary = "Makes Windows run the games you pick on the graphics card, not the integrated graphics.",
            Applicability = new(RequiresAll: HardwareTraits.MultipleGpus),
        },
        exePath => [new RegistryListItemStep(GameGraphicsSettings(exePath), RegistryListFormat.SemicolonPairs, "GpuPreference", "2")]);

    public static PerGameTweak AutoHdrForGame { get; } = new(
        new TweakDefinition(
            Id: "gaming.auto-hdr-for-game",
            Section: Sections.Gaming,
            Name: "Turn on Auto HDR for a game",
            WhatItDoes:
                AutoHdrWhatItDoes + " This turns it on for one game in Settings > System > Display > Graphics. Choose " +
                "the game's .exe; its other graphics settings are kept. The game picks it up the next time it starts.",
            Evidence: AutoHdrEvidence + " Which value Windows writes for one game is not confirmed yet.",
            Sources: AutoHdrSources,
            Tier: EvidenceTier.Situational,
            Undo: "Puts back exactly the Auto HDR choice the game had. Its other graphics settings are kept.",
            Steps: [])
        {
            Summary = "Shows one game in HDR on an HDR display: a picture setting, not a speed one.",
            Purpose = TweakPurpose.Picture,
            Applicability = new(RequiresAll: HardwareTraits.HdrDisplay),
        },
        exePath => [new RegistryListItemStep(GameGraphicsSettings(exePath), RegistryListFormat.SemicolonPairs, "AutoHDREnable", "1")]);

    /// <summary>Tweaks applied one game at a time.</summary>
    public static IReadOnlyList<PerGameTweak> PerGame { get; } = [FullscreenOptimizationsOff, GpuPreferenceHighPerformance, AutoHdrForGame];

    /// <summary>Windows has no documented switch for Xbox mode, so the app can only point to it (#95).</summary>
    public static Advice XboxModeAdvice { get; } = new(
        Id: "gaming.xbox-mode",
        Section: Sections.Gaming,
        Title: "Try Xbox mode",
        Text:
            "Xbox mode is Windows' full-screen Xbox home for games. It shows your library and recent games and keeps " +
            "background apps and notifications out of the way, which leaves a little more memory and CPU for the game. " +
            "On a handheld or a PC with 16 GB of memory or less, that can matter. Turn it on from the Xbox app or the " +
            "Game Bar (press Windows + G). The app can't switch it for you: Windows has no documented way to.",
        Sources:
        [
            new("Windows blog: Xbox mode rolls out to Windows 11 PCs (30 April 2026)",
                "https://blogs.windows.com/windowsexperience/2026/04/30/windows-11-pc-gamers-xbox-mode-rolls-out-and-rog-xbox-ally-updates-include-auto-sr-preview/"),
            new("ASUS ROG: How to enable Xbox mode to reduce RAM usage",
                "https://rog.asus.com/me-en/articles/guides/how-to-enable-xbox-mode-to-reduce-ram-usage-when-gaming-on-windows/"),
        ])
    {
        Applicability = new(RequiresAny: HardwareTraits.Handheld | HardwareTraits.LowMemory),
    };

    /// <summary>The Gaming page's advice, in the order it shows.</summary>
    public static IReadOnlyList<Advice> Advice { get; } = [XboxModeAdvice];

    public static IReadOnlyList<TweakDefinition> All { get; } =
    [
        WindowedGamesOptimizationsOn, EnhancePointerPrecisionOff, UsePlatformClockRemoved, HighPerformancePlan,
        UltimatePerformancePlan, BestPerformancePowerMode, GlobalTimerResolution, HardwareGpuSchedulingOn, GameModeOn,
        VariableRefreshRateOn, AutoHdrOn, IdleGameFullSpeedOnBattery, CommunicationsDuckingOff, AccessibilityShortcutsOff,
        MultiplaneOverlayOff,
    ];
}
