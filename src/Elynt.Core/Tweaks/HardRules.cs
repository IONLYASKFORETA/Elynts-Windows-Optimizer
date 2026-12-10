using System.Text.RegularExpressions;
using Elynt.Core.Registry;

namespace Elynt.Core.Tweaks;

/// <summary>
/// The never-touch rules from the spec. The Engine checks every step against them before applying, in every mode
/// including Advanced. Sources: research/anti-cheat-requirements.md (rows 7–9, 15–17), the spec's "Hard rules", and
/// gaming round 2's never-touch list (spec #103; #95 point 4: Spectre and Meltdown mitigations, exploit protection and
/// Control Flow Guard; #98 point 7: IPv6, Teredo, Wi-Fi AutoConfig, firewall rules that block servers or relays,
/// packet capture drivers).
/// </summary>
public static partial class HardRules
{
    /// <summary>BCD elements that weaken driver signing or turn on kernel debugging. Anti-cheats refuse to launch.</summary>
    private static readonly HashSet<string> ForbiddenBootElements = new(StringComparer.OrdinalIgnoreCase)
    {
        "testsigning", "nointegritychecks", "debug", "bootdebug", "debugtype", "debugport", "hypervisordebug",
    };

    /// <summary>Known-vulnerable or generic port/physical-memory drivers (CVE-2020-14979, CVE-2019-16098 and kin).</summary>
    private static readonly HashSet<string> VulnerableDrivers = new(StringComparer.OrdinalIgnoreCase)
    {
        "WinRing0.sys", "WinRing0x64.sys", "inpout32.sys", "inpoutx64.sys", "RTCore32.sys", "RTCore64.sys",
        "gdrv.sys", "DBUtil_2_3.sys", "AsIO.sys", "AsIO2.sys", "AsIO3.sys", "physmem.sys", "PhyMemx64.sys",
    };

    /// <summary>
    /// Services the app never changes, even in Advanced: anti-cheats, Windows Update core and boot-critical drivers.
    /// </summary>
    public static IReadOnlySet<string> ProtectedServices { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        // Anti-cheat
        "vgc", "vgk", "FACEIT", "FACEITService", "BEService", "BEDaisy", "EasyAntiCheat", "EasyAntiCheat_EOS",
        // Windows Update core
        "wuauserv", "UsoSvc", "WaaSMedicSvc", "TrustedInstaller", "BITS", "CryptSvc",
        // Boot-critical drivers
        "ACPI", "pci", "partmgr", "disk", "volmgr", "volmgrx", "volsnap", "mountmgr", "fvevol", "Ntfs", "storahci",
        "stornvme", "iaStorVD", "storport", "CNG", "ksecdd", "Wdf01000", "WdFilter", "WdBoot", "CI", "msrpc", "fltmgr",
        // Online play (see OnlinePlayServices)
        "WlanSvc", "iphlpsvc",
    };

    /// <summary>
    /// Protected services online play needs, with why. They are locked in every start type, so one another tool turned
    /// off shows as protected rather than as a service the app may switch.
    /// </summary>
    private static readonly Dictionary<string, string> OnlinePlayServices = new(StringComparer.OrdinalIgnoreCase)
    {
        ["WlanSvc"] = "WlanSvc is Wi-Fi AutoConfig: without it Wi-Fi can't connect, roam between access points or reconnect",
        ["iphlpsvc"] = "iphlpsvc is IP Helper, which runs Teredo: Xbox networking and party chat use Teredo to reach other players",
    };

    /// <summary>
    /// Packet capture drivers (Npcap, WinPcap, WinDivert), by file and by service name. Anti-cheats block some of them,
    /// and Windows' own network events and pktmon already see what the app needs without one.
    /// </summary>
    private static readonly HashSet<string> PacketCaptureDrivers = new(StringComparer.OrdinalIgnoreCase)
    {
        "npcap.sys", "npf.sys", "WinDivert.sys", "WinDivert32.sys", "WinDivert64.sys",
    };

    private static readonly HashSet<string> PacketCaptureServices = new(StringComparer.OrdinalIgnoreCase)
    {
        "npcap", "npcap_wifi", "npf",
    };

    private static bool IsPacketCaptureDriver(string file)
    {
        var name = Path.GetFileName(file.Replace('\\', '/'));
        return PacketCaptureDrivers.Contains(name) ||
               name.StartsWith("WinDivert", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".sys", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Why the app never changes this service or driver, or null when it may. WinDivert's services carry its version.</summary>
    private static string? ServiceViolation(string name) =>
        OnlinePlayServices.TryGetValue(name, out var why) ? why
        : PacketCaptureServices.Contains(name) || name.StartsWith("WinDivert", StringComparison.OrdinalIgnoreCase)
            ? $"{name} is a packet capture driver, which the app never installs, starts or changes"
        : ProtectedServices.Contains(name) ? $"{name} is a protected service (anti-cheat, Windows Update or boot-critical)"
        : null;

    /// <summary>
    /// Anti-cheat programs and the programs behind the anti-cheat services above, by .exe. A per-game profile never
    /// closes them or lowers their priority: a game whose anti-cheat stops responding is kicked or won't start.
    /// </summary>
    public static IReadOnlySet<string> AntiCheatPrograms { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        // Riot Vanguard
        "vgc.exe", "vgtray.exe",
        // FACEIT
        "FACEIT.exe", "FACEITService.exe",
        // BattlEye
        "BEService.exe", "BEService_x64.exe",
        // Easy Anti-Cheat, and the launcher it starts protected games through
        "EasyAntiCheat.exe", "EasyAntiCheat_EOS.exe", "EasyAntiCheat_launcher.exe", "start_protected_game.exe",
        // EA Javelin
        "EAAntiCheat.GameService.exe", "EAAntiCheat.Installer.exe",
        // PunkBuster
        "PnkBstrA.exe", "PnkBstrB.exe",
        // Tencent ACE
        "SGuard64.exe", "SGuardSvc64.exe",
    };

    /// <summary>Whether the .exe is an anti-cheat program (see <see cref="AntiCheatPrograms"/>).</summary>
    public static bool IsAntiCheat(string exePath) => AntiCheatPrograms.Contains(Path.GetFileName(exePath.Replace('\\', '/')));

    private static readonly string[] UserFolders =
    [
        "Documents", "Downloads", "Desktop", "Pictures", "Music", "Videos", "Saved Games", "Favorites", "Contacts",
    ];

    /// <summary>Why this change is never allowed, or null when it may go ahead.</summary>
    public static string? Violation(ChangeTarget target) => target switch
    {
        BootSettingTarget boot => BootViolation(boot),
        RegistryTarget registry => RegistryViolation(registry),
        RegistryPatternTarget pattern => RegistryViolation(new RegistryTarget(pattern.Pattern, pattern.Desired)),
        ServiceTarget service when ServiceViolation(service.ServiceName) is { } why => why,
        DriverTarget driver when VulnerableDrivers.Contains(Path.GetFileName(driver.DriverFile.Replace('\\', '/'))) =>
            $"{driver.DriverFile} is a known-vulnerable driver that anti-cheats and Windows block",
        DriverTarget driver when IsPacketCaptureDriver(driver.DriverFile) =>
            $"{Path.GetFileName(driver.DriverFile.Replace('\\', '/'))} is a packet capture driver, which the app never installs: " +
            "anti-cheats block some, and Windows' own network events already show what the app needs",
        // Blocking a server's or relay's addresses to "pick" a server can break matchmaking, and no publisher documents it.
        FirewallRuleTarget { Action: FirewallAction.Block, RemoteAddresses: { } addresses } when !IsAnyAddress(addresses) =>
            FirewallBlockReason,
        FileTarget file when IsUserFolder(file.Path) => "user folders and game saves are never touched",
        PackageTarget package when IsEdge(package.PackageName) => "Edge and WebView2 are never removed",
        ProcessTarget process when IsInWindowsFolder(process.ExePath) =>
            $"{Path.GetFileName(process.ExePath.Replace('\\', '/'))} is part of Windows, so it is never closed or slowed",
        ProcessTarget process when IsAntiCheat(process.ExePath) =>
            $"{Path.GetFileName(process.ExePath.Replace('\\', '/'))} is anti-cheat, so it is never closed or slowed",
        // A send-rate limit slows the program it matches, so the same programs are left alone (a profile's upload cap).
        QosPolicyTarget { Policy.ThrottleBitsPerSecond: not null } qos when IsInWindowsFolder(qos.Policy.App) =>
            $"{Path.GetFileName(qos.Policy.App.Replace('\\', '/'))} is part of Windows, so its uploads are never capped",
        QosPolicyTarget { Policy.ThrottleBitsPerSecond: not null } qos when IsAntiCheat(qos.Policy.App) =>
            $"{Path.GetFileName(qos.Policy.App.Replace('\\', '/'))} is anti-cheat, so its uploads are never capped",
        ScanExclusionTarget exclusion => ExclusionViolation(exclusion.Folder),
        UpdatePauseTarget pause when pause.Days is < 1 or > UpdateControl.UpdatePauseStep.MaxDays =>
            $"updates are paused at most {UpdateControl.UpdatePauseStep.MaxDays} days (Windows' own limit), never blocked",
        _ => null,
    };

    /// <summary>The Windows folder (usually C:\Windows); C:\Windows where .NET doesn't know one (tests off Windows).</summary>
    public static string WindowsFolder { get; } =
        Environment.GetFolderPath(Environment.SpecialFolder.Windows) is { Length: > 0 } folder ? folder : @"C:\Windows";

    /// <summary>Whether the path is inside the Windows folder.</summary>
    public static bool IsInWindowsFolder(string path) =>
        path.Replace('/', '\\').StartsWith(WindowsFolder.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Defender exclusions are only for one game's own folder. A whole drive, Windows, the shared program folders,
    /// a user profile, user folders or temp folders would leave the places malware lands unscanned.
    /// </summary>
    private static string? ExclusionViolation(string folder)
    {
        var path = folder.Replace('/', '\\').TrimEnd('\\');
        var parts = path.Split('\\');
        if (!DriveLetter().IsMatch(parts[0]) || parts.Any(p => p is "" or "." or ".."))
            return "Defender exclusions must be a full folder path";
        if (parts.Length == 1)
            return "a whole drive is never excluded from Defender scans";
        if (parts[1].Equals("Windows", StringComparison.OrdinalIgnoreCase))
            return "Windows' own folders are never excluded from Defender scans";
        if (parts.Length == 2 && SharedRoots.Contains(parts[1]))
            return $"{path} is shared by every program, so it is never excluded from Defender scans";
        if (parts[1].Equals("Users", StringComparison.OrdinalIgnoreCase) &&
            (parts.Length <= 3 || IsUserFolder(path) || path.Contains(@"\AppData\Local\Temp", StringComparison.OrdinalIgnoreCase)))
            return "user profiles, user folders and temp folders are never excluded from Defender scans";
        return null;
    }

    private static readonly HashSet<string> SharedRoots = new(StringComparer.OrdinalIgnoreCase)
    {
        "Program Files", "Program Files (x86)", "ProgramData", "Users",
    };

    [GeneratedRegex(@"^[A-Za-z]:$")]
    private static partial Regex DriveLetter();

    /// <summary>
    /// The rules above, plus the ones that need to look at the PC: a driver whose current start type is Boot is
    /// boot-critical, whatever its name.
    /// </summary>
    public static string? Violation(ChangeTarget target, Services.IServiceManager? services)
    {
        if (Violation(target) is { } violation)
            return violation;

        var name = target switch
        {
            ServiceTarget service => service.ServiceName,
            RegistryTarget { Location.Root: RegistryRoot.LocalMachine } registry when
                ServiceKey().Match(registry.Location.KeyPath) is { Success: true } key => key.Groups["name"].Value,
            RegistryPatternTarget { Pattern.Root: RegistryRoot.LocalMachine } pattern when
                ServiceKey().Match(pattern.Pattern.KeyPath) is { Success: true } key => key.Groups["name"].Value,
            _ => null,
        };
        if (name is null || services is null)
            return null;

        Services.ServiceInfo? current;
        try
        {
            current = services.Find(name);
        }
        catch (Exception ex)
        {
            // Not knowing is treated as protected: a boot driver set wrong stops Windows from starting.
            return $"couldn't check whether {name} is a boot driver ({ex.Message})";
        }
        return current?.Config.Start == ServiceStart.Boot
            ? $"{name} is a boot driver: Windows can't start without it"
            : null;
    }

    private static string? BootViolation(BootSettingTarget boot)
    {
        if (ForbiddenBootElements.Contains(boot.Element) && boot.Value is not null)
            return $"the boot setting {boot.Element} turns off driver signing or turns on kernel debugging";
        if (boot.Element.Equals("loadoptions", StringComparison.OrdinalIgnoreCase) &&
            boot.Value?.Contains("INTEGRITY_CHECKS", StringComparison.OrdinalIgnoreCase) == true)
            return "load options that turn off driver integrity checks";
        if (boot.Element.Equals("nx", StringComparison.OrdinalIgnoreCase) &&
            boot.Value?.Equals("AlwaysOff", StringComparison.OrdinalIgnoreCase) == true)
            return ExploitProtectionReason;
        return null;
    }

    private const string ExploitProtectionReason =
        "exploit protection and Control Flow Guard are never turned off or changed: no test shows games gaining from it, " +
        "it lowers the PC's security, and Riot Vanguard won't start without them (VAN 9002)";

    private const string SpectreReason =
        "Spectre and Meltdown protections are never turned off or changed: no reputable test shows games gaining from " +
        "it, and it reopens attacks on the PC";

    private const string FirewallBlockReason =
        "firewall rules that block game servers or relays are never added: they can break matchmaking, and no game " +
        "publisher supports them";

    /// <summary>The firewall's own words for any remote address.</summary>
    private static bool IsAnyAddress(string addresses) =>
        string.IsNullOrWhiteSpace(addresses) || addresses.Trim().Equals("*", StringComparison.Ordinal) ||
        addresses.Trim().Equals("Any", StringComparison.OrdinalIgnoreCase);

    /// <summary>Memory Management values behind Spectre and Meltdown protections (Microsoft KB4073119).</summary>
    private static readonly HashSet<string> SpectreValues = new(StringComparer.OrdinalIgnoreCase)
    {
        "FeatureSettings", "FeatureSettingsOverride", "FeatureSettingsOverrideMask",
    };

    /// <summary>
    /// Session Manager\kernel values for exploit protection for the whole PC: the system mitigations Windows Security
    /// sets (Control Flow Guard, DEP, ASLR and the rest) and SEHOP.
    /// </summary>
    private static readonly HashSet<string> KernelMitigationValues = new(StringComparer.OrdinalIgnoreCase)
    {
        "MitigationOptions", "MitigationAuditOptions", "DisableExceptionChainValidation", "KernelSEHOPEnabled",
    };

    /// <summary>Exploit protection for one program, which Windows Security keeps in its Image File Execution Options key.</summary>
    private static readonly HashSet<string> ProgramMitigationValues = new(StringComparer.OrdinalIgnoreCase)
    {
        "MitigationOptions", "MitigationAuditOptions",
    };

    private const string ExploitProtectionPolicy = @"SOFTWARE\Policies\Microsoft\Windows Defender ExploitGuard\Exploit Protection";

    private const string TeredoPolicy = @"SOFTWARE\Policies\Microsoft\Windows\TCPIP\v6Transition";

    private static readonly string[] FirewallRuleKeys =
    [
        @"SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy\FirewallRules",
        @"SOFTWARE\Policies\Microsoft\WindowsFirewall\FirewallRules",
    ];

    /// <summary>
    /// IPv6's DisabledComponents bits (Microsoft's IPv6 guidance): 0x01 every tunnel, Teredo included; 0x02 6to4;
    /// 0x04 ISATAP; 0x08 Teredo; 0x10 every other interface; 0x20 only prefers IPv4, which turns nothing off.
    /// </summary>
    private static string? Ipv6Violation(RegistryValue desired)
    {
        const uint PreferIpv4 = 0x20, AllTunnels = 0x01, Teredo = 0x08, TunnelBits = 0x0F;
        if (desired is not { Kind: RegistryValueKind.DWord, Data.Length: 4 })
            return Ipv6Reason;
        var off = BitConverter.ToUInt32(desired.Data) & ~PreferIpv4;
        if (off == 0)
            return null;
        return (off & ~TunnelBits) == 0 && (off & (AllTunnels | Teredo)) != 0
            ? "Teredo is never turned off: Xbox networking and party chat use it to reach other players"
            : Ipv6Reason;
    }

    private const string Ipv6Reason =
        "IPv6 and its parts are never turned off: Microsoft advises against it, as some Windows features stop working";

    /// <summary>A firewall rule as Windows keeps it in the registry ("v2.31|Action=Block|RA4=...|"), checked as one added through the firewall.</summary>
    private static string? FirewallRuleViolation(RegistryValue desired)
    {
        if (desired.Kind is not (RegistryValueKind.String or RegistryValueKind.ExpandString))
            return null;
        var fields = System.Text.Encoding.Unicode.GetString(desired.Data).TrimEnd('\0').Split('|')
            .Select(field => field.Split('=', 2))
            .Where(pair => pair.Length == 2)
            .ToLookup(pair => pair[0], pair => pair[1], StringComparer.OrdinalIgnoreCase);
        var blocks = fields["Action"].Any(action => action.Equals("Block", StringComparison.OrdinalIgnoreCase));
        var remote = fields["RA4"].Concat(fields["RA6"]).Concat(fields["RA42"]).Concat(fields["RA62"]);
        return blocks && remote.Any(addresses => !IsAnyAddress(addresses)) ? FirewallBlockReason : null;
    }

    private static string? RegistryViolation(RegistryTarget registry)
    {
        var location = registry.Location;
        if (!location.IsMachineWide)
            return null;
        var key = location.KeyPath.TrimEnd('\\');

        var service = ServiceKey().Match(key);
        // A pattern's * stands for every service, protected ones included.
        if (service.Success && service.Groups["name"].Value.Contains('*'))
            return "a pattern over every service would change protected services (anti-cheat, Windows Update or boot-critical) too";
        if (service.Success && ServiceViolation(service.Groups["name"].Value) is { } serviceViolation)
            return serviceViolation;
        if (service.Success && service.Groups["name"].Value.Equals("Tcpip6", StringComparison.OrdinalIgnoreCase) &&
            key.EndsWith(@"\Tcpip6\Parameters", StringComparison.OrdinalIgnoreCase) &&
            location.ValueName.Equals("DisabledComponents", StringComparison.OrdinalIgnoreCase))
            return Ipv6Violation(registry.Desired);

        if (ControlKey().Match(key) is { Success: true } control)
        {
            var rest = control.Groups["rest"].Value;
            if (rest.Equals(@"Session Manager\Memory Management", StringComparison.OrdinalIgnoreCase))
            {
                if (location.ValueName.StartsWith("VerifyDriver", StringComparison.OrdinalIgnoreCase))
                    return "Driver Verifier is never turned on";
                if (SpectreValues.Contains(location.ValueName))
                    return SpectreReason;
                // MoveImages 0 turns ASLR off for every program.
                if (location.ValueName.Equals("MoveImages", StringComparison.OrdinalIgnoreCase))
                    return ExploitProtectionReason;
            }
            if (rest.Equals(@"Session Manager\kernel", StringComparison.OrdinalIgnoreCase) && KernelMitigationValues.Contains(location.ValueName))
                return ExploitProtectionReason;
        }

        if (ImageFileExecutionOptions.IsProgramKey(key))
        {
            if (ProgramMitigationValues.Contains(location.ValueName))
                return ExploitProtectionReason;
            if (location.ValueName.Equals("Debugger", StringComparison.OrdinalIgnoreCase))
                return "a program is never set to start under a debugger: anti-cheats treat it as tampering";
        }

        if (key.Equals(ExploitProtectionPolicy, StringComparison.OrdinalIgnoreCase))
            return ExploitProtectionReason;

        if (key.Equals(TeredoPolicy, StringComparison.OrdinalIgnoreCase) &&
            location.ValueName.Equals("Teredo_State", StringComparison.OrdinalIgnoreCase) &&
            registry.Desired.Kind is RegistryValueKind.String or RegistryValueKind.ExpandString &&
            System.Text.Encoding.Unicode.GetString(registry.Desired.Data).TrimEnd('\0').Trim().Equals("Disabled", StringComparison.OrdinalIgnoreCase))
            return "Teredo is never turned off: Xbox networking and party chat use it to reach other players";

        if (FirewallRuleKeys.Any(rules => key.Equals(rules, StringComparison.OrdinalIgnoreCase)) &&
            FirewallRuleViolation(registry.Desired) is { } firewall)
            return firewall;

        if (key.Equals(WindowsUpdatePolicies, StringComparison.OrdinalIgnoreCase) &&
            location.ValueName.Equals("DeferQualityUpdatesPeriodInDays", StringComparison.OrdinalIgnoreCase) &&
            registry.Desired is { Kind: RegistryValueKind.DWord, Data.Length: 4 } days && BitConverter.ToUInt32(days.Data) > 30)
            return "quality updates are deferred at most 30 days, never blocked";

        if (BlocksUpdates(key, location.ValueName, registry.Desired))
            return "Windows Update is never blocked or cut off";

        if (PauseViolation(key, location.ValueName, registry.Desired) is { } pause)
            return pause;

        return null;
    }

    private const string WindowsUpdatePolicies = @"SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate";

    /// <summary>Policies (key\value) that stop updates arriving at all when set to anything but 0.</summary>
    private static readonly HashSet<string> UpdateBlockingPolicies = new(StringComparer.OrdinalIgnoreCase)
    {
        WindowsUpdatePolicies + @"\AU\NoAutoUpdate",
        WindowsUpdatePolicies + @"\AU\UseWUServer",
        WindowsUpdatePolicies + @"\DisableWindowsUpdateAccess",
        WindowsUpdatePolicies + @"\DoNotConnectToWindowsUpdateInternetLocations",
    };

    /// <summary>
    /// The Settings app's pause values. A fixed end date can't be bounded from today, so quality-update pause dates
    /// are written only through <see cref="UpdatePauseTarget"/>, at most 35 days ahead; raising Windows' own pause
    /// limit is refused outright.
    /// </summary>
    private static string? PauseViolation(string key, string valueName, RegistryValue desired)
    {
        if (!key.Equals(UpdateControl.UpdatePauseStep.UxSettings, StringComparison.OrdinalIgnoreCase))
            return null;
        if (valueName.Equals("FlightSettingsMaxPauseDays", StringComparison.OrdinalIgnoreCase) &&
            !(desired is { Kind: RegistryValueKind.DWord, Data.Length: 4 } days && BitConverter.ToUInt32(desired.Data) <= UpdateControl.UpdatePauseStep.MaxDays))
            return $"Windows' pause limit is never raised past {UpdateControl.UpdatePauseStep.MaxDays} days";
        return QualityPauseValues.Contains(valueName)
            ? $"quality updates are paused only through the app's pause control, at most {UpdateControl.UpdatePauseStep.MaxDays} days, never blocked"
            : null;
    }

    private static readonly HashSet<string> QualityPauseValues = new(StringComparer.OrdinalIgnoreCase)
    {
        "PauseQualityUpdatesStartTime", "PauseQualityUpdatesEndTime", "PauseUpdatesStartTime", "PauseUpdatesExpiryTime",
    };

    private static bool BlocksUpdates(string key, string valueName, RegistryValue desired)
    {
        var dword = desired is { Kind: RegistryValueKind.DWord, Data.Length: 4 } ? BitConverter.ToUInt32(desired.Data) : (uint?)null;
        if (UpdateBlockingPolicies.Contains($@"{key}\{valueName}"))
            return dword != 0;
        // AUOptions 1 means "never check for updates".
        return key.Equals(WindowsUpdatePolicies + @"\AU", StringComparison.OrdinalIgnoreCase) &&
               valueName.Equals("AUOptions", StringComparison.OrdinalIgnoreCase) &&
               dword is not (2 or 3 or 4 or 5 or 7);
    }

    /// <summary>
    /// The Users folder, a profile itself, or anything in a profile outside AppData (Documents, Downloads, Desktop,
    /// Pictures, OneDrive, Saved Games and any folder the user made there). Only AppData holds app caches.
    /// </summary>
    private static bool IsUserFolder(string path)
    {
        var normal = path.Replace('/', '\\').TrimEnd('\\');
        if (UsersFolder().IsMatch(normal))
            return true;
        var match = UserProfile().Match(normal);
        if (!match.Success)
            return false;
        if (!match.Groups["first"].Success)
            return true;
        var first = match.Groups["first"].Value;
        return UserFolders.Any(f => f.Equals(first, StringComparison.OrdinalIgnoreCase)) ||
               first.StartsWith("OneDrive", StringComparison.OrdinalIgnoreCase) ||
               !first.Equals("AppData", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsEdge(string package) =>
        package.Contains("MicrosoftEdge", StringComparison.OrdinalIgnoreCase) ||
        package.Contains("EdgeWebView", StringComparison.OrdinalIgnoreCase) ||
        // winget ids: Microsoft.Edge, Microsoft.Edge.Beta/.Dev, Microsoft.EdgeWebView2Runtime; ARP ids name it with a space.
        package.StartsWith("Microsoft.Edge", StringComparison.OrdinalIgnoreCase) ||
        package.Contains("Microsoft Edge", StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex(@"^SYSTEM\\(CurrentControlSet|ControlSet\d{3})\\Services\\(?<name>[^\\]+)", RegexOptions.IgnoreCase)]
    private static partial Regex ServiceKey();

    [GeneratedRegex(@"^SYSTEM\\(CurrentControlSet|ControlSet\d{3})\\Control\\(?<rest>.+)$", RegexOptions.IgnoreCase)]
    private static partial Regex ControlKey();

    [GeneratedRegex(@"^[A-Za-z]:\\Users\\[^\\]+(\\(?<first>[^\\]+))?", RegexOptions.IgnoreCase)]
    private static partial Regex UserProfile();

    [GeneratedRegex(@"^[A-Za-z]:\\Users$", RegexOptions.IgnoreCase)]
    private static partial Regex UsersFolder();
}
