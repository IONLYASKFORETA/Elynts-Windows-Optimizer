using Elynt.Core.Registry;

namespace Elynt.Core.Tweaks;

/// <summary>
/// Gaming's Network group (#92, #98): what the PC can do about its own end of the connection. Caps for its own
/// background transfers, Wi-Fi power saving, and the adapter and priority tweaks that are likely placebo. The app can
/// only fix the PC's end: the line, the router and the game's server are diagnosed by the connection check instead.
/// </summary>
public static class NetworkTweaks
{
    /// <summary>The header the group's rows sit under on Gaming. Its possible-placebo rows fold away with the rest.</summary>
    public const string NetworkGroup = "Network";

    private static readonly Source DeliveryOptimizationReference = new(
        "Microsoft: Delivery Optimization reference",
        "https://learn.microsoft.com/en-us/windows/deployment/do/waas-delivery-optimization-reference");

    public static TweakDefinition WifiMaximumPerformance { get; } = new(
        Id: "gaming.network.wifi-maximum-performance",
        Section: Sections.Gaming,
        Name: "Wi-Fi power saving: Maximum Performance",
        WhatItDoes:
            "Sets the active power plan's Wi-Fi power saving (Wireless Adapter Settings > Power Saving Mode) to Maximum " +
            "Performance, plugged in and on battery, so the Wi-Fi adapter doesn't nap between packets mid-match. It " +
            "takes effect straight away, so it can go in a game's profile and be on only while that game runs.",
        Evidence:
            "Situational. While a Wi-Fi adapter saves power, the router holds packets for it until it wakes, which " +
            "adds delay to what the game receives. Windows already uses Maximum Performance plugged in on its own " +
            "plans, so this mostly matters on a laptop on battery. It costs some battery life. A cable is still the " +
            "proven fix for Wi-Fi lag.",
        Sources:
        [
            new("Intel: Power management settings for Intel wireless adapters", "https://www.intel.com/content/www/us/en/support/articles/000005879.html"),
        ],
        Tier: EvidenceTier.Situational,
        Undo: "Puts back exactly the values that plan had before, plugged in and on battery.",
        Steps: [new Power.PowerSettingStep(Power.PowerSettings.WirelessAdapterSubgroup, Power.PowerSettings.WifiPowerSavingMode, "Wi-Fi power saving mode", 0)])
    {
        Summary = "Stops the Wi-Fi adapter napping between packets, plugged in and on battery.",
        Group = NetworkGroup,
        ProfileEligible = true,
        // Shown only on a PC with Wi-Fi: on a wired-only PC there is nothing to wake.
        Applicability = new(RequiresAll: HardwareTraits.WifiAdapter, Hide: true),
    };

    /// <summary>The share of the line, in percent, Windows Update's background downloads may use.</summary>
    public const int WindowsUpdateBackgroundPercent = 20;

    public static TweakDefinition WindowsUpdateDownloadCap { get; } = new(
        Id: "gaming.network.windows-update-download-cap",
        Section: Sections.Gaming,
        Name: "Cap Windows Update downloads",
        WhatItDoes:
            $"Limits the updates Windows downloads in the background to {WindowsUpdateBackgroundPercent}% of your " +
            "connection's measured speed (Delivery Optimization's background download limit), so a big update can't " +
            "fill your line while you play. Downloads you start yourself, such as from the Microsoft Store, aren't " +
            "limited. Windows' own Delivery Optimization settings page shows it as set by your organization while it's on.",
        Evidence:
            "Situational. A download that fills the line makes every game packet wait behind it at the router, which " +
            "shows up as lag and ping spikes; it only matters while Windows is downloading an update. Microsoft documents " +
            "this limit as a percentage of the bandwidth Delivery Optimization measures, so it suits any line speed. " +
            "Whether it slows a download that has already started isn't documented, so it is on the list of checks for " +
            "a real PC. Updates take longer to download while it's on.",
        Sources: [DeliveryOptimizationReference],
        Tier: EvidenceTier.Situational,
        Undo: "Puts back exactly the value that was there before; normally there is none, and Windows adjusts the speed by itself.",
        Steps:
        [
            new RegistryValueStep(
                new(RegistryRoot.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\DeliveryOptimization", "DOPercentageMaxBackgroundBandwidth"),
                RegistryValue.DWord(WindowsUpdateBackgroundPercent)),
        ])
    {
        Summary = "Stops Windows Update's background downloads filling your line while you play.",
        Group = NetworkGroup,
    };

    private const string OneDrivePolicies = @"SOFTWARE\Policies\Microsoft\OneDrive";

    /// <summary>OneDrive's upload cap, in KB/s: 2 Mbit/s, under the upload speed of most home lines.</summary>
    public const int OneDriveUploadKBps = 250;

    /// <summary>OneDrive's download cap, in KB/s: 20 Mbit/s.</summary>
    public const int OneDriveDownloadKBps = 2500;

    public static TweakDefinition OneDriveBandwidthCap { get; } = new(
        Id: "gaming.network.onedrive-bandwidth-cap",
        Section: Sections.Gaming,
        Name: "Cap OneDrive bandwidth",
        WhatItDoes:
            $"Limits OneDrive's uploads to {OneDriveUploadKBps} KB/s (2 Mbit/s) and its downloads to " +
            $"{OneDriveDownloadKBps} KB/s (20 Mbit/s), so a sync or a photo backup can't fill your line mid-match. " +
            "OneDrive reads these limits when it starts, so they apply once OneDrive restarts (or after you sign out " +
            "and back in). OneDrive's own network settings show them as set by your organization while it's on.",
        Evidence:
            "Situational. Home lines upload far slower than they download, so a OneDrive upload can fill the upload on " +
            "its own and every game packet waits behind it at the router; it only matters while OneDrive is syncing. " +
            "Microsoft documents these limits as OneDrive policies in KB/s. Syncing big files takes longer while it's " +
            "on. To stop OneDrive only while a game runs, close it in that game's profile instead.",
        Sources:
        [
            new("Microsoft: Use OneDrive policies to control sync settings", "https://learn.microsoft.com/en-us/sharepoint/use-group-policy"),
        ],
        Tier: EvidenceTier.Situational,
        Undo: "Puts back exactly the values that were there before (normally none: no limit), from when OneDrive next restarts.",
        Steps:
        [
            new RegistryValueStep(new(RegistryRoot.CurrentUser, OneDrivePolicies, "UploadBandwidthLimit"), RegistryValue.DWord(OneDriveUploadKBps)),
            new RegistryValueStep(new(RegistryRoot.CurrentUser, OneDrivePolicies, "DownloadBandwidthLimit"), RegistryValue.DWord(OneDriveDownloadKBps)),
        ])
    {
        Summary = "Limits OneDrive's uploads and downloads so a sync can't fill your line mid-match.",
        Group = NetworkGroup,
        TakesEffect = TakesEffect.OneDriveRestart,
        // Shown only where OneDrive is installed: its caps do nothing anywhere else.
        ForApp = AppRemovalTweaks.OneDrive,
        Applicability = new(Hide: true),
    };

    /// <summary>Each network adapter's settings: Device Manager's Advanced and Power Management tabs.</summary>
    private const string NetworkAdapters = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e972-e325-11ce-bfc1-08002be10318}\*";

    public static TweakDefinition EnergyEfficientEthernetOff { get; } = new(
        Id: "gaming.network.energy-efficient-ethernet-off",
        Section: Sections.Gaming,
        Name: "Turn off Energy Efficient Ethernet",
        WhatItDoes:
            "Sets the standard Energy Efficient Ethernet setting (*EEE) to Disabled on every wired adapter that has it " +
            "(Device Manager > adapter > Advanced), so the cable link never drops into low-power idle between packets. " +
            "Takes effect after a restart, when the adapter starts again.",
        Evidence:
            "Likely placebo for ping. The link wakes in microseconds, while internet ping is measured in milliseconds, " +
            "so the effect can't be seen. It is a real fix for a different problem: Dell documents Energy Efficient " +
            "Ethernet causing links that drop or renegotiate with some switches, fixed by turning it off. It costs a " +
            "little power. Because changing it restarts the adapter, it can't go in a game's profile.",
        Sources:
        [
            new("Intel: Other power options (Energy Efficient Ethernet)",
                "https://edc.intel.com/content/www/us/en/design/products/ethernet/adapters-and-devices-user-guide/other-power-options"),
            new("Dell: Troubleshooting Energy Efficient Ethernet (EEE) or Green Ethernet",
                "https://www.dell.com/support/kbdoc/en-us/000134483/ongelmien-ratkaiseminen-energiatehokas-ethernet-eee-or-green-ethernet?lang=en"),
            new("Microsoft: Set-NetAdapterAdvancedProperty (a change restarts the adapter)",
                "https://learn.microsoft.com/en-us/powershell/module/netadapter/set-netadapteradvancedproperty"),
        ],
        Tier: EvidenceTier.PossiblePlacebo,
        Undo: "Puts back exactly what each adapter had before, then needs a restart.",
        Steps: [new RegistryEachKeyStep(RegistryRoot.LocalMachine, NetworkAdapters, new RegistryKeyFilter("*EEE"), null, "*EEE", RegistryValue.String("0"))])
    {
        Summary = "Keeps wired network links from idling between packets, which can steady a link that keeps dropping.",
        Group = NetworkGroup,
        Risks = RiskFlags.NeedsReboot,
    };

    public static TweakDefinition AdapterPowerOffAllowedOff { get; } = new(
        Id: "gaming.network.adapter-power-off-allowed-off",
        Section: Sections.Gaming,
        Name: "Untick \"Allow the computer to turn off this device to save power\"",
        WhatItDoes:
            "Sets PnPCapabilities to 24 on every network adapter, which unticks \"Allow the computer to turn off this " +
            "device to save power\" on its Power Management tab in Device Manager, so Windows never powers the adapter " +
            "down. Takes effect after a restart.",
        Evidence:
            "Likely placebo for ping. Microsoft explains this setting lets Windows power the adapter down when the PC " +
            "sleeps or the link is idle, not how fast packets move while a game is running. It can help when the " +
            "network drops after the PC wakes from sleep, which is a different fix. The adapter can no longer wake " +
            "the PC from sleep, and it uses a little more power.",
        Sources:
        [
            new("Microsoft: Power management on network adapters",
                "https://learn.microsoft.com/en-us/troubleshoot/windows-client/networking/power-management-on-network-adapter"),
        ],
        Tier: EvidenceTier.PossiblePlacebo,
        Undo: "Puts back exactly what each adapter had before (normally no value, so Windows may turn it off again), then needs a restart.",
        Steps:
        [
            new RegistryEachKeyStep(
                RegistryRoot.LocalMachine, NetworkAdapters, new RegistryKeyFilter("NetCfgInstanceId"), null, "PnPCapabilities", RegistryValue.DWord(24)),
        ])
    {
        Summary = "Stops Windows powering network adapters down to save power, which matters after sleep rather than in a match.",
        Group = NetworkGroup,
        Risks = RiskFlags.NeedsReboot,
    };

    /// <summary>DSCP 46, Expedited Forwarding: the class meant for traffic that can't wait, such as voice and games.</summary>
    public const int ExpeditedForwarding = 46;

    public static PerGameTweak GameTrafficPriority { get; } = new(
        new TweakDefinition(
            Id: "gaming.network.game-traffic-priority",
            Section: Sections.Gaming,
            Name: "Mark a game's traffic as high priority (QoS DSCP)",
            WhatItDoes:
                "Adds a Windows QoS policy that marks everything one game sends with DSCP 46 (Expedited Forwarding), the " +
                "priority class meant for traffic that can't wait. Choose the game's .exe. A router that sorts traffic " +
                "by these marks can send the game's packets first; the marks change nothing on the PC itself.",
            Evidence:
                "Likely placebo on most home setups. Most home routers ignore DSCP marks unless they run Smart Queue " +
                "Management with priority classes, and internet providers often clear or rewrite them along the way " +
                "(a 2017 measurement study found marks rewritten on many paths). It can help where your own router " +
                "honours the marks, and Wi-Fi can give marked packets a better turn on the air. Whether Windows puts " +
                "the marks on a home PC's packets at all is still to be checked on a real PC.",
            Sources:
            [
                new("Microsoft: New-NetQosPolicy", "https://learn.microsoft.com/en-us/powershell/module/netqos/new-netqospolicy"),
                new("TMA 2017: A measurement study of DSCP rewriting on internet paths", "https://dl.ifip.org/db/conf/tma/tma2017/mnm2017_paper13.pdf"),
                new("RFC 8325: Mapping DSCP to Wi-Fi priority queues", "https://www.rfc-editor.org/rfc/rfc8325"),
            ],
            Tier: EvidenceTier.PossiblePlacebo,
            Undo: "Removes the app's QoS policy for that game. Any policy you made yourself is left alone.",
            Steps: [])
        {
            Summary = "Marks one game's packets as high priority, which most home routers and providers ignore.",
            Group = NetworkGroup,
        },
        exePath => [new Qos.QosPolicyStep(new(PriorityPolicyName(exePath), exePath, Dscp: ExpeditedForwarding), Qos.QosStore.Persistent)]);

    /// <summary>
    /// The app's QoS policy name for one game: the .exe's name, for anyone reading Windows' list, and a short hash of its
    /// full path, so two games whose .exe is named alike get a policy each.
    /// </summary>
    private static string PriorityPolicyName(string exePath)
    {
        var hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(exePath.ToUpperInvariant()));
        return $"Elynt game priority {exePath[(exePath.LastIndexOf('\\') + 1)..]} {Convert.ToHexString(hash, 0, 4)}";
    }

    /// <summary>The group's per-game tweaks, listed after its other rows.</summary>
    public static IReadOnlyList<PerGameTweak> PerGame { get; } = [GameTrafficPriority];

    /// <summary>What other programs' downloads need set by hand: the app can't safely write their own settings.</summary>
    public static Advice OtherDownloadsAdvice { get; } = new(
        Id: "gaming.network.other-downloads",
        Section: Sections.Gaming,
        Title: "Keep other downloads out of your matches",
        Text:
            "Launchers keep their download limits in their own settings, which the app doesn't change, so set these by " +
            "hand. Steam: Settings > Downloads, untick \"Allow downloads during gameplay\" so Steam pauses its downloads " +
            "while a game runs. Epic Games Launcher: Settings, tick \"Throttle downloads\" and set a speed. Battle.net: " +
            "Settings > Downloads, set a download bandwidth limit, and leave Battle.net running, because its games need " +
            "it. A metered connection (Settings > Network & internet > your network > Metered connection) makes Windows " +
            "Update download only priority updates and OneDrive pause, but other apps hold back too, so it suits a " +
            "capped data plan more than gaming.",
        Sources:
        [
            new("Steam Support: Downloads settings", "https://help.steampowered.com/en/faqs/view/71AB-698D-57EB-178C"),
            new("Epic Games: How to throttle downloads in the Epic Games Launcher", "https://www.epicgames.com/help/epic-games-store-c-202300000001639/a202300000015320"),
            new("Blizzard: Battle.net download settings", "https://support.blizzard.com/en/article/43662"),
            new("Microsoft: Metered connections in Windows", "https://support.microsoft.com/en-us/windows/metered-connections-in-windows-7b33928f-a144-b265-97b6-f2e95a87c408"),
        ])
    {
        Group = NetworkGroup,
    };

    /// <summary>Where games show their own network numbers: the app never reads a game, so it points the way instead.</summary>
    public static Advice GameNetworkStatsAdvice { get; } = new(
        Id: "gaming.network.game-network-stats",
        Section: Sections.Gaming,
        Title: "Compare with your game's own network stats",
        Text:
            "Many games can show their own ping and packet loss. The app never reads them, because it never touches a " +
            "game, but you can turn them on to compare with its connection check. Counter-Strike 2: Settings > Game > " +
            "Telemetry shows ping, packet loss and jitter. Valorant: Settings > Video > Stats shows network round-trip " +
            "time and packet loss. Overwatch 2: press Ctrl+Shift+N for the network graph. Fortnite: turn on Net Debug " +
            "Stats in Settings, as Epic's help page shows.",
        Sources:
        [
            new("Epic Games: Checking for packet loss in Fortnite",
                "https://www.epicgames.com/help/fortnite-battle-royale-c-202300000001636/technical-support-c-202300000001719/fortnite-a202300000012783"),
            new("GameRiv: Counter-Strike 2's telemetry settings (community guide)",
                "https://gameriv.com/counter-strike-2s-new-telemetry-settings-will-give-you-all-the-benefits-from-csgos-net_graph-1/"),
            new("ProSettings: How to show FPS and ping in Valorant (community guide)", "https://prosettings.net/blog/how-to-show-fps-and-ping-in-valorant"),
            new("CyberPost: Ctrl+Shift+N in Overwatch 2 (community guide)", "https://cyberpost.co/what-is-ctrl-shift-n-in-overwatch-2/"),
        ])
    {
        Group = NetworkGroup,
    };

    /// <summary>The group's notes, under its header on Gaming.</summary>
    public static IReadOnlyList<Advice> Advice { get; } = [OtherDownloadsAdvice, GameNetworkStatsAdvice];

    /// <summary>In the order the group lists them.</summary>
    public static IReadOnlyList<TweakDefinition> All { get; } =
        [WifiMaximumPerformance, WindowsUpdateDownloadCap, OneDriveBandwidthCap, EnergyEfficientEthernetOff, AdapterPowerOffAllowedOff];
}
