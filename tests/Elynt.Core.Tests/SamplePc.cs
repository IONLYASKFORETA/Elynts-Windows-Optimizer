using Elynt.Core.Apps;
using Elynt.Core.Bios;
using Elynt.Core.Checks;
using Elynt.Core.Connection;
using Elynt.Core.Drivers;
using Elynt.Core.Journal;
using Elynt.Core.Measuring;
using Elynt.Core.Profiles;
using Elynt.Core.Registry;
using Elynt.Core.Power;
using Elynt.Core.Sensors;
using Elynt.Core.Services;
using Elynt.Core.Startup;
using Elynt.Core.Tests.Checks;
using Elynt.Core.Tests.Connection;
using Elynt.Core.Tests.Measuring;
using Elynt.Core.Tests.Profiles;
using Elynt.Core.Tests.Services;
using Elynt.Core.Tests.Startup;
using Elynt.Core.Tuning;
using Elynt.Core.Tuning.Cpu;
using Elynt.Core.Tweaks;
using Microsoft.Extensions.Time.Testing;

namespace Elynt.Core.Tests;

/// <summary>
/// A made-up gaming PC on the test fakes, for the screenshot tour: Windows 11 Pro 24H2, an ASUS B650 board with a Ryzen 7
/// 7800X3D, 16 GB of DDR5, an RTX 3080 and an HDR monitor with FreeSync, with a few tweaks already on (one waiting for
/// a restart, one that Windows set by itself, so it is already set and its switch is locked, and one that can't be
/// undone), a power plan chosen in the app and a monthly update delay another tool set, so both pick-one rows have an
/// option on. Every list the app shows has at least two rows and every state a page handles has an example (drift, an
/// undone change, changes on three days, a driver backup, PC checks in every state, both tests run, an on-off test
/// part-way, a spot test finished and one part-way, restarts and sign-ins either side of yesterday's changes), so the
/// tour draws each row template and a binding error in any of them fails CI.
/// Nothing is real.
/// <see cref="SamplePcTests"/> keeps it that way.
/// </summary>
public static class SamplePc
{
    public const string User = "S-1-5-21-screenshots";

    /// <summary>What the sample PC's owner has switched on already, so Home and the sections have something to count.</summary>
    private static readonly string[] AlreadyOn =
    [
        "gaming.enhance-pointer-precision-off",
        "gaming.game-mode-on",
        "gaming.hags-on", // needs a restart
        "privacy.diagnostic-data-minimum",
        "privacy.tailored-experiences-off",
        "debloat.start-recommendations-off",
        "debloat.bing-in-start-search-off",
        "update.delivery-optimization-sharing-off",
    ];

    /// <summary>Switched on, then undone, so the Undo history has an undone row.</summary>
    public const string Undone = "debloat.lock-screen-tips-off";

    /// <summary>On, then set back by a pretend Windows update, so the Undo history has drift and an undo it refuses.</summary>
    public const string Drifted = "debloat.bing-in-start-search-off";

    /// <summary>Switched off on the Startup page, then switched back on by a pretend Steam update, so drift lists a startup item.</summary>
    public const string DriftedStartupItem = "run:HKCU:Steam";

    /// <summary>
    /// Turned on by Windows itself when the owner switched Auto HDR on, with no change of the app's own: already set,
    /// so Gaming shows its label and its locked switch.
    /// </summary>
    public const string SetByWindows = "gaming.windowed-games-optimizations-on";

    /// <summary>
    /// Confirmed and applied, though it can't be undone: Debloat &amp; Privacy shows its switch locked on, and the Undo
    /// history shows its row with no Undo button.
    /// </summary>
    public const string Destructive = "debloat.deprovision-preinstalled";

    /// <summary>Switched off on the Startup page yesterday, between restarts, so This PC on Results compares before and after it.</summary>
    public const string StartupItemOff = "run:HKCU:Discord";

    /// <summary>Switched on yesterday, between restarts, so This PC on Results compares before and after it.</summary>
    public const string EdgeInBackgroundOff = "debloat.edge-background-off";

    /// <summary>
    /// The changes made yesterday between restarts, which This PC's before-and-afters name: a startup app switched off,
    /// SysMain set to Manual, Edge kept from running in the background, and the change that can't be undone.
    /// </summary>
    public static readonly string[] ChangedBetweenRestarts =
        ["startup:" + StartupItemOff, ServiceChange.TweakIdFor("SysMain"), EdgeInBackgroundOff, Destructive];

    /// <summary>Chosen on Gaming's power plan row, so the row shows an option the app set, with the default still free.</summary>
    public const string ChosenPowerPlan = "gaming.high-performance-plan";

    /// <summary>
    /// Left behind by another tweak tool, with no change of the app's: Windows Update's delay row shows the option as
    /// already set, and its default can't undo it.
    /// </summary>
    public const string UpdateDelaySetElsewhere = "update.defer-quality-7";

    /// <summary>Already set for every game in NVIDIA's own app, so Gaming's graphics driver group has a locked switch.</summary>
    public static readonly string SetInNvidiaApp = GpuDriverTweaks.NvidiaHighestRefreshRate.Id;

    /// <summary>Low Latency Mode set for Fortnite alone, so its row sits under the per-game tweak with its labels.</summary>
    public static readonly string NvidiaForFortnite = GpuDriverTweaks.NvidiaLowLatencyForGame.IdFor(Fortnite);

    /// <summary>On, then switched off again in NVIDIA's own app, so drift lists a driver setting.</summary>
    public static readonly string DriftedDriverSetting = GpuDriverTweaks.NvidiaThreadedOptimizationOn.Id;

    /// <summary>
    /// Under an on-off test in The Witcher 3, part-way: its profile, made for the test, has switched the Ultimate
    /// Performance plan on in two play sessions and left it off in three, so the profile editor and Results draw its
    /// progress.
    /// </summary>
    public static readonly string OnOffTested = GamingTweaks.UltimatePerformancePlan.Id;

    /// <summary>The query the tour types into Apps' winget search.</summary>
    public const string AppSearch = "player";

    private const string DisplayClass = "{4d36e968-e325-11ce-bfc1-08002be10318}";
    private const string Fortnite = @"C:\Program Files\Epic Games\Fortnite\FortniteGame\Binaries\Win64\FortniteLauncher.exe";
    private const string Valorant = @"C:\Riot Games\VALORANT\live\VALORANT.exe";
    private const string Discord = @"C:\Users\aden\AppData\Local\Discord\app-1.0.9170\Discord.exe";
    private const string Steam = @"C:\Program Files (x86)\Steam\steam.exe";
    private const string OneDrive = @"C:\Users\aden\AppData\Local\Microsoft\OneDrive\OneDrive.exe";

    /// <summary>The processes OneDrive and Steam run as, beside the games.</summary>
    private const int OneDrivePid = 3001;
    private const int SteamPid = 3002;

    private const string ICue = @"C:\Program Files\Corsair\Corsair iCUE5 Software\iCUE.exe";
    private const int ICuePid = 3003;

    /// <summary>The other programs' processor use in every game: light, and Steam is the games' launcher.</summary>
    private static readonly ProgramCpu[] LightPrograms =
    [
        new(3000, 1, "Discord.exe", Discord, 1.6),
        new(OneDrivePid, 1, "OneDrive.exe", OneDrive, 2.1),
        new(SteamPid, 1, "steam.exe", Steam, 1.2),
    ];

    /// <summary>
    /// Records the sample PC's play sessions now, which the first <see cref="NewEngine"/> of a test run would otherwise
    /// do, so a test project can do it before any test's timeout starts.
    /// </summary>
    public static void RecordPlaySessions()
    {
        var scratch = Directory.CreateTempSubdirectory("elynt-sample-pc-");
        try
        {
            NewEngine(scratch.FullName);
        }
        finally
        {
            scratch.Delete(recursive: true);
        }
    }

    /// <param name="scratch">A folder the sample PC may write to (driver backups and downloads); the caller deletes it.</param>
    /// <param name="repair">The PC the repair tools run on, for a caller that holds a run part-way; else one that runs each at once.</param>
    public static Engine NewEngine(string scratch, FakeRepairSystem? repair = null)
    {
        var registry = new FakeRegistry();
        var apps = new FakeRemovableApps();
        // What a fresh Windows install provisions for every new account, for the destructive tweak to remove.
        foreach (var app in AppRemovalTweaks.Preinstalled.Prepend(AppRemovalTweaks.Copilot))
            apps.Provision(app.PackageName);
        // OneDrive is installed, so Gaming's Network group offers its cap.
        apps.Install(AppRemovalTweaks.OneDrive.PackageName);
        var (gpuTuning, cpuTuning, nvml) = Tuning();
        var games = Games();
        var clock = new EarlierClock();
        var nvidia = new FakeNvidiaDrs();
        var power = new FakePowerPlans();
        var live = new LiveFeed();
        var profiles = new InMemoryProfileStore();
        var sessions = new InMemorySessionStore();
        var thisPc = new InMemoryThisPcStore();
        var now = DateTimeOffset.Now;
        var engine = new Engine(
            Catalogue.Default,
            new SystemAdapters(
                registry,
                // An HDR monitor with FreeSync, where Auto HDR is on from Settings and variable refresh rate is off. 16 GB,
                // so Gaming advises Xbox mode. Wi-Fi as well as its cable, so Network offers Wi-Fi power saving.
                new FakeSystemInfo
                {
                    OsBuild = "26100.4652",
                    Hardware = HardwareTraits.NvidiaGpu | HardwareTraits.AmdCpu | HardwareTraits.HdrDisplay | HardwareTraits.VrrDisplay
                        | HardwareTraits.LowMemory | HardwareTraits.WifiAdapter,
                },
                new FakeHardwareInfo { Snapshot = Hardware },
                Packages(),
                repair ?? new FakeRepairSystem(),
                Drivers: Drivers(scratch),
                Games: games,
                Cleanup: Cleanup())
            {
                Clock = clock,
                Boot = new FakeBootConfig(),
                Power = power,
                Disks = Disks(),
                Network = Network(),
                // Kernel events with nothing scripted: VALORANT plays now, so the driver latency test wouldn't run anyway.
                KernelLatency = new FakeKernelLatencyEvents(),
                // The RTX 3080's Resizable BAR (can't tell on NVIDIA) and its slot, held back to PCIe 3.0.
                GpuLinks = [new NvidiaGpuLinks(nvml)],
                Services = Services(),
                Startup = Startup(),
                BootEvents = Boots(now),
                PnpDevices = new FakeDevices(),
                ScanExclusions = new FakeScanExclusions(),
                DefenderState = new FakeDefenderState(),
                Apps = apps,
                Features = new FakeOptionalFeatures(),
                // Memory compression on, as Windows ships it, so its placebo tweak shows as off.
                MemoryCompression = new FakeMemoryCompression(),
                DriverCleaning = DriverCleaning(scratch),
                DriverSettings = [new NvidiaDriverSettings(nvidia)],
                // No PawnIO, so the CPU's own temperature is missing and Home says how to get it.
                Sensors =
                [
                    new FakeSensorSource("NVIDIA NVML",
                        new SensorReading("nvidia0.temperature", "NVIDIA GeForce RTX 3080 temperature", SensorKind.Temperature, 47, "°C"),
                        new SensorReading("nvidia0.clock", "NVIDIA GeForce RTX 3080 clock", SensorKind.Clock, 1710, "MHz"),
                        new SensorReading("nvidia0.power", "NVIDIA GeForce RTX 3080 power", SensorKind.Power, 38.5, "W"),
                        new SensorReading("nvidia0.load", "NVIDIA GeForce RTX 3080 load", SensorKind.Load, 4, "%")),
                    new FakeSensorSource("Windows",
                        new SensorReading(SensorIds.CpuLoad, "CPU load", SensorKind.Load, 6.5, "%"),
                        new SensorReading(SensorIds.CpuClock, "CPU clock", SensorKind.Clock, 4825, "MHz")),
                ],
            },
            new ChangeJournal(new InMemoryJournalStore()),
            User,
            gpuTuning: gpuTuning,
            cpuTuning: cpuTuning,
            sessions: sessions,
            live: live,
            testResults: TestsRun(),
            profiles: profiles,
            thisPc: thisPc);

        // Changes from four days ago, yesterday and today, so the Undo history groups its rows under each day.
        clock.Back = TimeSpan.FromDays(4);
        foreach (var id in AlreadyOn.Take(2))
            Check(engine.Apply(id).Succeeded, $"turning on {id}");
        clock.Back = TimeSpan.FromDays(1);
        Check(engine.Apply(Undone).Succeeded && engine.UndoTweak(Undone).Succeeded, $"turning {Undone} on and off");
        Check(engine.Apply(Destructive, new ApplyOptions(ConfirmDestructive: true)).Succeeded, $"confirming and applying {Destructive}");
        // Startup, Services and Debloat changes between restarts, for This PC. SysMain is also a service the app
        // changed, so its row on the Services tab shows Undo.
        Check(engine.SetStartupItemEnabled(StartupItemOff, enabled: false).Succeeded, $"switching off {StartupItemOff}");
        Check(engine.SetServiceStart("SysMain", ServiceStart.Manual).Succeeded, "setting SysMain to Manual");
        Check(engine.Apply(EdgeInBackgroundOff).Succeeded, $"turning on {EdgeInBackgroundOff}");
        clock.Back = TimeSpan.Zero;
        foreach (var id in AlreadyOn.Skip(2))
            Check(engine.Apply(id).Succeeded, $"turning on {id}");
        // What a Windows update does: writes its own value over each of the tweak's registry values.
        foreach (var step in Catalogue.Default.Get(Drifted).Steps.OfType<RegistryValueStep>())
            registry.SetValue(step.Location, RegistryValue.DWord(0));
        // What Steam's own update does: switches it back on with Task Manager's switch.
        Check(engine.SetStartupItemEnabled(DriftedStartupItem, enabled: false).Succeeded, $"switching off {DriftedStartupItem}");
        registry.SetValue(
            new RegistryLocation(RegistryRoot.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run", "Steam"),
            new RegistryValue(RegistryValueKind.Binary, [0x02, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0]));
        // What Windows writes when Auto HDR is switched on in Settings: windowed games optimizations come on with it.
        foreach (var step in Catalogue.Default.Get(SetByWindows).Steps.OfType<RegistryListItemStep>())
            registry.SetValue(step.Location, RegistryValue.String("SwapEffectUpgradeEnable=1;AutoHDREnable=1;"));
        Check(engine.Choose(GamingTweaks.PowerPlanChoice.Id, ChosenPowerPlan).Succeeded, $"choosing {ChosenPowerPlan}");
        // Every plan lets the processor reach full speed, as Windows' own plans do, so the power check is OK, and saves
        // Wi-Fi power on battery, as they do too, so Network's Wi-Fi row is off.
        foreach (var plan in power.Plans)
        {
            power.SetSetting(plan, PowerSettings.ProcessorSubgroup, PowerSettings.MaxProcessorState, PowerSource.Ac, 100);
            power.SetSetting(plan, PowerSettings.WirelessAdapterSubgroup, PowerSettings.WifiPowerSavingMode, PowerSource.Dc, 2);
        }
        // What another tweak tool left behind: the delay's own policy values, written straight to the registry.
        foreach (var step in Catalogue.Default.Get(UpdateDelaySetElsewhere).Steps.OfType<RegistryValueStep>())
            registry.SetValue(step.Location, step.Desired);
        // What the owner set in NVIDIA's own app: one setting for every game, and one the app set it switched back.
        foreach (var step in Catalogue.Default.Get(SetInNvidiaApp).Steps.OfType<DriverSettingStep>())
            nvidia.SetInNvidiaApp(step.Setting, step.Value);
        Check(engine.Apply(NvidiaForFortnite).Succeeded, $"turning on {NvidiaForFortnite}");
        Check(engine.Apply(DriftedDriverSetting).Succeeded, $"turning on {DriftedDriverSetting}");
        foreach (var step in Catalogue.Default.Get(DriftedDriverSetting).Steps.OfType<DriverSettingStep>())
            nvidia.SetInNvidiaApp(step.Setting, step.Value + 1);

        Check(engine.AddGame(Valorant).Succeeded, "adding VALORANT by its .exe");
        Check(engine.SaveProfile(new GameProfile(Fortnite)
        {
            // A power plan, so the editor's pick-one choice shows one chosen.
            TweakIds = [GamingTweaks.HighPerformancePlan.Id, GamingTweaks.GameModeOn.Id],
            AppsToClose = [Discord, Steam],
            Priority = GamePriority.High,
            RaiseTimerResolution = true,
            // The gentler options, so the editor shows them ticked. The 7800X3D has one CCD, so no core choice.
            LowerBackgroundPriority = true,
            KeepOutOfEfficiencyMode = true,
            // OneDrive's uploads capped, so the editor draws its CAP UPLOADS row and the cap's list.
            UploadCap = new UploadCap(OneDrive, 1_000_000),
        }).Succeeded, "saving Fortnite's profile");
        // A clean from when the PC had an AMD card, so Drivers has a backup to restore.
        Check(engine.CleanDrivers(new DriverCleanRequest(GpuVendor.Amd)).Succeeded, "cleaning the old AMD drivers");
        PlayGames(engine, games, live, nvml, profiles);
        KeepSpotTests(sessions);
        KeepSignIns(engine, thisPc, now);
        DismissChecks(engine);
        return engine;
    }

    /// <summary>
    /// The starts of Windows This PC compares, from hours ago: six real restarts in the days before yesterday's changes
    /// (after the gaming changes of four days ago) and six since, then each sign-in's background load. Boot time fell from
    /// about 41 s to 33 s, and 38 fewer programs run with less memory in use, so both are "Better". A start from Fast
    /// Startup on each side and a restart that finished an update are left out of boot time.
    /// </summary>
    private static readonly (double HoursAgo, BootKind Kind, double Seconds, int Programs, double MemoryGb, double CpuPercent)[] Starts =
    [
        (91, BootKind.Restart, 40.8, 213, 6.1, 2.1),
        (85, BootKind.FastStartup, 9.6, 212, 6.2, 2.4),
        (79, BootKind.Restart, 41.6, 211, 6.0, 2.3),
        (67, BootKind.Restart, 40.4, 212, 6.2, 1.9),
        (61, BootKind.AfterUpdate, 96.2, 216, 6.0, 1.8),
        (55, BootKind.Restart, 41.9, 214, 6.1, 2.0),
        (43, BootKind.Restart, 40.7, 210, 6.1, 2.2),
        (31, BootKind.Restart, 41.1, 212, 6.0, 2.1),
        // Yesterday's changes, 24 hours ago.
        (22, BootKind.Restart, 33.4, 175, 4.9, 2.0),
        (18, BootKind.Restart, 32.8, 173, 5.0, 1.9),
        (16, BootKind.FastStartup, 8.9, 174, 4.8, 2.0),
        (14, BootKind.Restart, 34.1, 176, 4.8, 2.2),
        (10, BootKind.Restart, 33.0, 172, 4.9, 2.1),
        (6, BootKind.Restart, 33.7, 174, 4.9, 1.8),
        (2, BootKind.Restart, 32.6, 175, 5.0, 2.0),
    ];

    /// <summary>Windows' log of each start on the sample PC, read by the Engine as the service would.</summary>
    private static FakeBootEvents Boots(DateTimeOffset now)
    {
        var log = new FakeBootEvents();
        foreach (var start in Starts)
        {
            var at = now.AddHours(-start.HoursAgo);
            _ = start.Kind switch
            {
                BootKind.FastStartup => log.FastStartup(at, start.Seconds),
                BootKind.AfterUpdate => log.AfterUpdate(at, start.Seconds),
                _ => log.Restart(at, start.Seconds),
            };
        }
        return log;
    }

    /// <summary>
    /// The background load after each start's sign-in, a minute after the desktop showed, kept as the service keeps it
    /// with the Windows build and graphics driver it reads, which the Engine tags the starts with as it reads the log.
    /// The service reads each over minutes of real time, so these are written straight to the store.
    /// </summary>
    private static void KeepSignIns(Engine engine, InMemoryThisPcStore store, DateTimeOffset now)
    {
        engine.RecordBoots();
        var tagged = store.Load().Boots.FirstOrDefault() ?? throw new InvalidOperationException("The sample PC's restarts weren't read.");
        store.Update(book => book with
        {
            SignIns = [.. Starts.Select(start => new SignInReading(
                now.AddHours(-start.HoursAgo).AddSeconds(start.Seconds + 60),
                start.Programs, start.MemoryGb, start.CpuPercent, tagged.OsBuild, tagged.GpuDriver))],
        });
    }

    /// <summary>
    /// The monitors the window reads: the LG at 60 Hz of its 165 on the graphics card (the main display), a Dell on the
    /// motherboard's port, and a USB display Windows lists no modes for at its resolution, on a chip it doesn't name.
    /// </summary>
    public static FakeDisplays Displays() => new FakeDisplays()
        .Monitor("LG 27GL850", 60, [60, 120, 144, 165])
        .Monitor("Dell P2419H", 60, [60], chip: FakeDisplays.ProcessorGraphics, width: 1920, height: 1080)
        .Monitor("ASUS ZenScreen MB16AC", 60, [], onUnknownChip: true, width: 1366, height: 768);

    /// <summary>The Windows SSD with room, and a nearly full hard drive holding The Witcher 3.</summary>
    private static FakeDisks Disks() => new FakeDisks()
        .Drive(@"C:", DriveMedia.Ssd, freePercent: 18, windows: true)
        .Drive(@"D:", DriveMedia.HardDrive, freePercent: 7, totalGb: 2000);

    /// <summary>
    /// The checks the owner marked as on purpose, so PC checks has a Dismissed section: the Dell on the motherboard,
    /// and the nearly full hard drive. Found stays with the LG's refresh rate, variable refresh rate, the RTX 3080's slot
    /// at PCIe 3.0 (with its BIOS guide), the RTX 3080 throttling from heat and iCUE keeping the processor busy in the
    /// last game (VALORANT, today), and The Witcher 3 on the hard drive. Can't tell: the USB display twice, the RTX 3080's
    /// Resizable BAR, and the memory channels, whose slot names name none. In the last game the processor kept its speed,
    /// the card its PCIe link, the PC its power and memory to spare: OK rows that run during a game.
    /// </summary>
    private static void DismissChecks(Engine engine)
    {
        var checks = engine.ListChecks(Displays().Readings()).Checks;
        var secondMonitor = checks.Single(c => c.CheckId == CheckCatalogue.MonitorCable.Id && c.State == CheckState.Found);
        var fullDrive = checks.Single(c => c.CheckId == CheckCatalogue.FreeSpace.Id && c.State == CheckState.Found);
        Check(engine.DismissCheck(secondMonitor.Key).Succeeded, "dismissing the second monitor on the motherboard");
        Check(engine.DismissCheck(fullDrive.Key).Succeeded, "dismissing the nearly full hard drive");
    }

    /// <summary>The capture's reason for VALORANT's newest session, which an anti-cheat stopped.</summary>
    public const string StoppedCapture =
        "PresentMon stopped while the game was still running, so an anti-cheat or another capture tool may have stopped it.";

    /// <summary>The changes made between the sample PC's play sessions, which every game's before-and-after names.</summary>
    public static readonly string[] ChangedBetweenSessions = [GpuDriverTweaks.NvidiaLowLatencyOn.Id, GamingTweaks.MultiplaneOverlayOff.Id];

    /// <summary>The .exes Counter-Strike 2 and The Witcher 3 run as.</summary>
    private const string Cs2 = @"C:\Program Files (x86)\Steam\steamapps\common\Counter-Strike Global Offensive\game\bin\win64\cs2.exe";
    private const string Witcher3 = @"D:\GOG Games\The Witcher 3 Wild Hunt\bin\x64\witcher3.exe";

    /// <summary>
    /// The servers the online games play on, in the address ranges kept for examples, and the PC's router and ISP.
    /// Fortnite's connection is steady, VALORANT's spikes at its server only, and Counter-Strike 2 plays through a
    /// Valve relay that doesn't answer ping, so the last router before it stands in.
    /// </summary>
    private static readonly Dictionary<string, string> Servers = new()
    {
        [Fortnite] = "203.0.113.30",
        [Cs2] = "203.0.113.40",
        [Valorant] = "203.0.113.7",
    };

    private const string Router = "192.168.1.1";
    private const string Isp = "198.51.100.1";
    private const string LastRouter = "198.51.100.17";

    /// <summary>Where Check my connection and the bufferbloat test look for the ISP's first router.</summary>
    private const string Internet = "8.8.8.8";

    /// <summary>
    /// What PC checks reads of the network: the cable carries the internet traffic, with a Wi-Fi adapter beside it not
    /// connected, so the Wi-Fi or a cable check is OK; and the router and the ISP answer as in the games' pings.
    /// </summary>
    private static NetworkAdapters Network() => new(
        new FakeNetworkEvents(),
        new FakePinger().Route(Internet, Router, Isp, "198.51.100.9").Answers(Router, 1).Answers(Isp, 9),
        new FakeNetworkInterfaces(Router)
            .Adapter("Realtek PCIe 2.5GbE Family Controller", NetworkMedium.Ethernet, connected: true, internet: true)
            .Adapter("Intel(R) Wi-Fi 6E AX211 160MHz", NetworkMedium.WiFi));

    /// <summary>
    /// Three of the four tests the user starts, run two hours ago: the mouse polling test finding the gaming mouse at
    /// 1000 Hz, Check my connection steady, and the bufferbloat test finding 61 ms of bufferbloat, so the detail pane
    /// draws the router advice. The driver latency test hasn't run, so its card and Home say so (the tour shows
    /// <see cref="DriverLatencyTested"/> on its card instead). They run once per test run, through the Engine's own
    /// commands on a fake clock, and each build gets a copy, as the service keeps them for every account.
    /// </summary>
    private static ITestResultStore TestsRun()
    {
        var store = new InMemoryTestResultStore();
        store.Update(_ => Tested.Value);
        return store;
    }

    private static readonly Lazy<TestResults> Tested = new(() => Task.Run(RunTestsAsync).GetAwaiter().GetResult());

    private static async Task<TestResults> RunTestsAsync()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.Now.AddHours(-2));
        var store = new InMemoryTestResultStore();
        var network = Network();
        var engine = new Engine(
            Catalogue.Default,
            new SystemAdapters(new FakeRegistry(), new FakeSystemInfo()) { Network = network },
            new ChangeJournal(new InMemoryJournalStore()),
            User,
            clock: clock,
            testResults: store);
        var connection = engine.RunConnectionTestAsync();
        clock.Advance(TimeSpan.FromSeconds(10));
        await connection;
        // The ISP at 9 ms while the line is quiet, then at 70 ms for half of each speed test's minute.
        ((FakePinger)network.Pinger).Answers(Isp, [.. Enumerable.Repeat<double?>(9, 40), .. Enumerable.Repeat<double?>(70, 30)]);
        var bufferbloat = engine.RunBufferbloatTestAsync();
        clock.Advance(TimeSpan.FromSeconds(70));
        await bufferbloat;
        // As the window measures it: two seconds of circles with the gaming mouse.
        engine.SaveMousePolling(new MousePollingResult(clock.GetUtcNow(), [new MouseRate(Mouse, 1000, 1994)]));
        return store.Load();
    }

    /// <summary>The sample PC's mouse, as Windows names it.</summary>
    public const string Mouse = "Logitech G502 HERO Gaming Mouse";

    /// <summary>
    /// A driver latency test on this PC, not kept: the RTX 3080's driver held up the processor for 1.25 ms, past 1 ms
    /// twice, with the network, storage, driver framework and sound drivers well under. The tour shows it on the test's
    /// card, which the sample PC otherwise has not run. Traced once per test run, through the Engine's own command over
    /// scripted kernel events on a fake clock.
    /// </summary>
    public static DriverLatencyResult DriverLatencyTested => DriverLatencyRun.Value;

    private static readonly Lazy<DriverLatencyResult> DriverLatencyRun = new(() => Task.Run(TraceDriversAsync).GetAwaiter().GetResult());

    private static async Task<DriverLatencyResult> TraceDriversAsync()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.Now.AddHours(-1));
        var kernel = new FakeKernelLatencyEvents();
        var engine = new Engine(
            Catalogue.Default,
            new SystemAdapters(new FakeRegistry(), new FakeSystemInfo()) { KernelLatency = kernel },
            new ChangeJournal(new InMemoryJournalStore()),
            User,
            clock: clock);
        var running = engine.RunDriverLatencyTestAsync();
        const string nvidia = "NVIDIA Windows Kernel Mode Driver";
        kernel.Play(
        [
            .. Enumerable.Range(0, 600).Select(i => FakeKernelLatencyEvents.Dpc("nvlddmkm.sys", 60 + i % 140, nvidia)),
            .. Enumerable.Range(0, 12).Select(i => FakeKernelLatencyEvents.Dpc("nvlddmkm.sys", 520 + 30 * i, nvidia)),
            FakeKernelLatencyEvents.Dpc("nvlddmkm.sys", 1_080, nvidia),
            FakeKernelLatencyEvents.Dpc("nvlddmkm.sys", 1_250, nvidia),
            .. Enumerable.Range(0, 300).Select(i => FakeKernelLatencyEvents.Isr("nvlddmkm.sys", 20 + i % 70, nvidia)),
            .. Enumerable.Range(0, 900).Select(i => FakeKernelLatencyEvents.Dpc("ndis.sys", 15 + i % 296, "NDIS 6.30 driver")),
            .. Enumerable.Range(0, 400).Select(i => FakeKernelLatencyEvents.Dpc("storport.sys", 10 + i % 201, "Microsoft Storage Port Driver")),
            .. Enumerable.Range(0, 200).Select(i => FakeKernelLatencyEvents.Dpc("Wdf01000.sys", 8 + i % 173, "Kernel Mode Driver Framework Runtime")),
            .. Enumerable.Range(0, 150).Select(i => FakeKernelLatencyEvents.Isr("RTKVHD64.sys", 12 + i % 109, "Realtek(r) High Definition Audio Function Driver")),
            .. Enumerable.Range(0, 212).Select(_ => FakeKernelLatencyEvents.HardFault()),
        ]);
        clock.Advance(TimeSpan.FromSeconds(DriverLatencySeconds));
        return await running;
    }

    private const int DriverLatencySeconds = 60;

    /// <summary>The system-wide timer resolution, which VALORANT's spot test waits for the owner to switch on and restart for.</summary>
    public static readonly string SpotTestedPartWay = GamingTweaks.GlobalTimerResolution.Id;

    /// <summary>The Ultimate Performance power plan, which Counter-Strike 2's finished spot test found better.</summary>
    public static readonly string SpotTestedFinished = GamingTweaks.UltimatePerformancePlan.Id;

    /// <summary>Where Steam keeps Counter-Strike 2, which is the game's id.</summary>
    private const string Cs2Folder = @"C:\Program Files (x86)\Steam\steamapps\common\Counter-Strike Global Offensive";

    /// <summary>
    /// Two spot tests for Results: Counter-Strike 2's of the Ultimate Performance power plan, finished two days ago and
    /// "Better", and VALORANT's of system-wide timer resolution, part-way now, its three runs before the change done (the
    /// second far off the others, so "Run again" shows) and the owner's change and restart next. Each build gets a copy,
    /// moved to its own "now". They are run on their own, so neither game gains a play session from them and the games'
    /// before-and-afters stay as they are.
    /// </summary>
    private static void KeepSpotTests(InMemorySessionStore sessions)
    {
        var (now, tests) = SpotTestsRun.Value;
        var moved = DateTimeOffset.Now - now;
        sessions.Save(User, sessions.Load(User) with
        {
            SpotTests = [.. tests.Select(test => test with
            {
                StartedAt = test.StartedAt + moved,
                EndedAt = test.EndedAt + moved,
                Runs = [.. test.Runs.Select(run => run with { RanAt = run.RanAt + moved })],
            })],
        });
    }

    private static readonly Lazy<(DateTimeOffset Now, IReadOnlyList<SpotTest> Tests)> SpotTestsRun =
        new(() => Task.Run(RunSpotTestsAsync).GetAwaiter().GetResult());

    /// <summary>
    /// Runs the two spot tests once per test run, through the Engine's own commands, over frames scripted for the session
    /// recorder on a fake clock, as <see cref="RunTestsAsync"/> does the tests the user starts.
    /// </summary>
    private static async Task<(DateTimeOffset Now, IReadOnlyList<SpotTest> Tests)> RunSpotTestsAsync()
    {
        var now = DateTimeOffset.Now;
        var clock = new FakeTimeProvider(now.AddHours(-50));
        var sessions = new InMemorySessionStore();
        var live = new LiveFeed();
        var events = new FakeProcessEvents();
        var capture = new FakeFrameCapture();
        var engine = new Engine(
            Catalogue.Default,
            new SystemAdapters(new FakeRegistry(), new FakeSystemInfo { OsBuild = "26100.4652" }, Games: Games()) { Power = new FakePowerPlans() },
            new ChangeJournal(new InMemoryJournalStore()),
            User,
            clock: clock,
            sessions: sessions,
            live: live);
        Check(engine.AddGame(Valorant).Succeeded, "adding VALORANT for its spot test");
        // Never disposed, which would end the game left running at the end.
        _ = new SessionRecorder(events, capture, _ => engine, clock, live: live);

        // Counter-Strike 2: about 8% faster with the plan on, every run.
        events.Start(1, Cs2, User);
        Check(engine.StartSpotTest(Cs2Folder, SpotTestedFinished).Succeeded, "starting Counter-Strike 2's spot test");
        foreach (var (fps, lows) in new[] { (104, 71), (100, 68), (108, 74), (101, 69), (110, 75), (99, 68), (109, 74) })
            await RunAsync(fps, lows);
        events.Exit(1);

        // VALORANT, a few minutes ago: three runs before the change, the second 10% slower than the others.
        clock.Advance(now.AddMinutes(-6) - clock.GetUtcNow());
        events.Start(2, Valorant, User);
        Check(engine.StartSpotTest(Valorant, SpotTestedPartWay).Succeeded, "starting VALORANT's spot test");
        foreach (var (fps, lows) in new[] { (236, 160), (212, 150), (238, 161) })
            await RunAsync(fps, lows);
        return (now, sessions.Load(User).SpotTests);

        // One press of the hotkey: a minute in the spot, one frame in 50 slow, then a few seconds back to it.
        async Task RunAsync(double fps, double lows)
        {
            var running = engine.RunSpotTestAsync();
            capture.Play(FakeFrameCapture.Steady(fps, Engine.SpotRunLength, (i, f) =>
                i % 50 == 25 ? f with { FrameTimeMs = 1000 / lows, DisplayedTimeMs = 1000 / lows } : f));
            clock.Advance(Engine.SpotRunLength);
            var ran = await running;
            Check(ran.Succeeded, $"a spot test run ({ran.Message})");
            clock.Advance(TimeSpan.FromSeconds(20));
        }
    }

    /// <summary>The router at 1 ms on its cable, the ISP at 9 ms, and each server's pings, round and round.</summary>
    private static FakePinger Pings()
    {
        var pings = new FakePinger().Answers(Router, 1).Answers(Isp, 9)
            .Answers(Servers[Fortnite], 28, 27, 29, 28)
            .Answers(Servers[Cs2], [null])
            .Answers(LastRouter, 31, 30, 32, 31);
        foreach (var server in Servers.Values)
            pings.Route(server, Router, Isp, "198.51.100.9", LastRouter);
        return SpikyServer(pings);
    }

    /// <summary>
    /// VALORANT's server from its first ping: every fifth one is 20 ms late, and one in 25 is lost. Scripted again for
    /// the game running now, so its live readout is the same whether or not this build recorded the earlier sessions.
    /// </summary>
    private static FakePinger SpikyServer(FakePinger pings) =>
        pings.Answers(Servers[Valorant], 34, 33, 35, 34, 55, 34, 33, 35, 34, 56, 34, 33, 35, 34, 54, 34, 33, 35, 34, 55, 34, 33, null, 34, 54);

    /// <summary>
    /// Play sessions for Results, recorded by the real session recorder from scripted frames over the past few days, with
    /// two changes made between them: Fortnite's 1% lows rose ("Better"), Counter-Strike 2's average FPS fell ("Worse",
    /// with the RTX 3080 running slower and hotter after the changes, so its report shows possible throttling),
    /// VALORANT has one session since ("Not enough play yet"), and The Witcher 3 updated with the changes ("Started again
    /// after an update"), where an on-off test has since had two sessions with its change on and three with it off.
    /// Then Fortnite yesterday, GPU-bound, and VALORANT today, a capture that stopped early while the
    /// RTX 3080 throttled from heat, OneDrive uploaded 1.2 GB and iCUE held 6% of the processor (three in-game findings,
    /// with a tray note for the heat had anyone been asking). Every game is sampled as it runs, so each measured minute
    /// keeps its temperatures and clocks; the PC is plugged in, with memory to spare and light background programs.
    /// Times are from now, so the window says "Yesterday" and "Today". VALORANT is running again now, "Playing now" with
    /// one second of play and the connection check's first quarter-minute in its live readout, while Steam downloads at
    /// 12 MB a second, which holds still so the shots stay the same. Each online game's sessions have their connection
    /// check (The Witcher 3 plays offline), from scripted network events and pings.
    ///
    /// Cutting a million scripted frames into minutes takes most of a second, the same every time, and many tests build
    /// a sample PC. So the first build in a test run keeps the sessions the recorder saved, and later builds save copies
    /// of them, moved to their own "now", at the same points among the changes. The Engine tags each one as it is saved,
    /// so the before-and-afters come out the same. Builds that start while the first is still recording wait for it
    /// rather than all recording at once, which on a small CI machine made each one take many seconds.
    /// </summary>
    private static void PlayGames(Engine engine, FakeGameSources games, LiveFeed live, FakeNvml nvml, IProfileStore profiles)
    {
        if (Volatile.Read(ref _recorded) is null)
        {
            lock (Recording)
            {
                if (_recorded is null)
                {
                    PlayGames(engine, games, live, nvml, profiles, recorded: null);
                    return;
                }
            }
        }
        PlayGames(engine, games, live, nvml, profiles, _recorded);
    }

    private static readonly Lock Recording = new();

    private static void PlayGames(
        Engine engine, FakeGameSources games, LiveFeed live, FakeNvml nvml, IProfileStore profiles, RecordedSessions? recorded)
    {
        var events = new FakeProcessEvents();
        // What is sampled beside each game: the RTX 3080 hard at work, through NVML and v1's sensor source, and the
        // processor busy at a steady clock. The card goes back to idle once the games are played.
        var card = nvml[0];
        var idle = card.Readings;
        var gpuSensors = new FakeSensorSource("NVIDIA NVML");
        var cpuSensors = new FakeSensorSource("Windows",
            new SensorReading(SensorIds.CpuLoad, "CPU load", SensorKind.Load, 38, "%"),
            new SensorReading(SensorIds.CpuClock, "CPU clock", SensorKind.Clock, 4950, "MHz"));
        // Plugged in, memory to spare, and the other programs light: Discord, OneDrive, and Steam (a launcher, which
        // doesn't count).
        var programs = new FakeProgramCpu();
        programs.Programs.AddRange(LightPrograms);
        var sampled = new PlayAdapters([gpuSensors, cpuSensors], [new NvidiaGpuSpeed(nvml)], new FakeCpuSpeedLimits())
        {
            Power = new FakePowerState(),
            Memory = new FakeMemoryUse { Now = new MemoryReading(LoadPercent: 68, CommittedBytes: 17_400L << 20, CommitLimitBytes: 27L << 30, PageReadsPerSecond: 4) },
            Programs = programs,
        };
        var capture = new FakeFrameCapture();
        // OneDrive and Steam run beside the games, named as Windows names them.
        var packets = new FakeNetworkEvents().Runs(OneDrivePid, OneDrive, "Microsoft OneDrive").Runs(SteamPid, Steam, "Steam");
        var pings = Pings();
        var now = DateTimeOffset.Now;
        // Its timers run the connection check's pings as the clock moves on.
        var clock = new FakeTimeProvider(now.AddDays(-6));
        var keeping = recorded is null ? new KeepingSessions(engine) : null;
        var played = 0;
        // Never disposed, which would end the game left running at the end.
        _ = new SessionRecorder(events, capture, _ => keeping ?? (IRecordingEngine)engine, clock, live: live,
            network: new NetworkAdapters(packets, pings, new FakeNetworkInterfaces(Router)), play: sampled);
        var pid = 4000;
        games.Version(Fortnite, "5.4.39.0").Version(Cs2, "1.40.8.1").Version(Valorant, "10.2.0.3118").Version(Witcher3, "4.0.4.65");

        // Fortnite, Counter-Strike 2, VALORANT and The Witcher 3 in turn, a few times each before the changes: enough
        // play (3 sessions and 20 minutes) before them for a verdict, but for The Witcher 3, which updates with them.
        Gpu(68, 1935);
        foreach (var (fortnite, cs2, valorant, witcher) in new[] { (120, 101, 120, 60), (118, 102, 119, 61), (121, 100, 121, 59), (119, 101, 120, 0) })
        {
            Play(Fortnite, Played(fortnite, 80 + fortnite % 2));
            Play(Cs2, Played(cs2, 70 + cs2 % 2));
            Play(Valorant, Played(valorant, 90 + valorant % 2));
            if (witcher > 0)
                Play(Witcher3, Played(witcher, 42 + witcher % 2, minutes: 3));
        }

        foreach (var id in ChangedBetweenSessions)
            Check(engine.Apply(id).Succeeded, $"turning on {id} between play sessions");
        games.Version(Witcher3, "4.0.4.71");

        // After them: Fortnite's 1% lows up, Counter-Strike 2's average FPS down (the card slower and hotter in it), one
        // VALORANT session and one Witcher 3.
        foreach (var (fortnite, cs2) in new[] { (120, 93), (119, 94), (121, 92), (118, 93) })
        {
            Play(Fortnite, Played(fortnite, 92 + fortnite % 2));
            Gpu(79, 1800);
            Play(Cs2, Played(cs2, 69 + cs2 % 2));
            Gpu(68, 1935);
            if (fortnite == 120)
            {
                Play(Valorant, Played(120, 91, minutes: 3));
                Play(Witcher3, Played(60, 42, minutes: 3));
            }
            else if (fortnite == 121)
            {
                // The Witcher 3's on-off test, part-way: on in two sessions and off in three, its 1% lows a little up
                // with it on. Played before Counter-Strike 2's last session, so the games stay in the same order.
                Check(engine.StartOnOffTest(Witcher3, OnOffTested).Succeeded, $"starting an on-off test of {OnOffTested}");
                foreach (var on in new[] { false, true, false, false, true })
                    Play(Witcher3, Played(60, on ? 44 : 42, minutes: 3), TimeSpan.FromHours(1.5), onOff: on);
            }
        }

        // Yesterday Fortnite was GPU-bound, with stutters; today VALORANT's capture stopped early.
        clock.Advance(now.AddHours(-27) - clock.GetUtcNow());
        Play(Fortnite, [.. FakeFrameCapture.Steady(25, TimeSpan.FromMinutes(2)), .. FakeFrameCapture.Steady(144, TimeSpan.FromMinutes(4), (i, f) =>
            Slow(i % 700 == 350 ? 40 : i % 50 == 25 ? 9.5 : null,
                f with { GpuBusyMs = f.FrameTimeMs * 0.97, CpuBusyMs = 4.1, InputLagMs = i % 60 == 0 ? 25 : null }))], TimeSpan.FromHours(26));
        Gpu(86, 1650, NvmlClocksEvent.SwPowerCap | NvmlClocksEvent.SwThermalSlowdown);
        // OneDrive uploaded 1.2 GB during it: its report names the upload and PC checks finds it. Corsair's iCUE held a
        // steady 6% of the processor all the while: PC checks finds that too.
        Play(Valorant, [.. FakeFrameCapture.Steady(25, TimeSpan.FromMinutes(2)), .. FakeFrameCapture.Steady(240, TimeSpan.FromMinutes(1))], TimeSpan.Zero, StoppedCapture,
            during: () =>
            {
                packets.Play(FakeNetworkEvents.Transfer(OneDrivePid, PacketDirection.Sent, 1229L << 20, clock.GetUtcNow(), TimeSpan.FromMilliseconds(1)));
                programs.Programs.Add(new ProgramCpu(ICuePid, 1, "iCUE.exe", ICue, 6.4));
            });
        card.Readings = idle;
        card.ClocksEventReasons = null;
        programs.Programs.RemoveAll(p => p.ProcessId == ICuePid);

        if (keeping is not null && keeping.Saved.Count == played)
            Volatile.Write(ref _recorded, new RecordedSessions(now, keeping.Saved));

        // Running now: 236 frames over a second, one of them a 14 ms hitch.
        capture.Next([.. Enumerable.Repeat(new FrameRow(4.2, DisplayedTimeMs: 4.2, PresentMode: "Hardware: Independent Flip", FrameType: "Application"), 235),
            new FrameRow(14, DisplayedTimeMs: 14, PresentMode: "Hardware: Independent Flip", FrameType: "Application")]);
        SpikyServer(pings);
        events.Start(++pid, Valorant, User);
        Online(Valorant);
        // Steam downloads an update at 12 MB a second all the while, so the live readout names it.
        for (var second = 0; second < 15; second++)
        {
            packets.Play(FakeNetworkEvents.Transfer(SteamPid, PacketDirection.Received, 12L << 20, clock.GetUtcNow(), TimeSpan.FromMilliseconds(1)));
            clock.Advance(TimeSpan.FromSeconds(1));
        }

        // Minutes of play: the CPU the limit, now and then a stutter, and clicks for the input lag.
        static IEnumerable<FrameRow> Played(double fps, double lows, int minutes = 5) => FakeFrameCapture.Session(fps, lows, TimeSpan.FromMinutes(minutes), (i, f) =>
            Slow(i % 900 == 450 ? 40 : null, f with { GpuBusyMs = f.FrameTimeMs * 0.6, CpuBusyMs = 5.4, InputLagMs = i % 60 == 0 ? 20 + fps % 3 : null }));

        // The RTX 3080 at full load at a temperature and clock, held at its power limit as every card is, or slowing too.
        void Gpu(int temperature, int clock, ulong reasons = NvmlClocksEvent.SwPowerCap)
        {
            card.Readings = new NvmlReadings(TemperatureC: temperature, GraphicsClockMHz: clock, UtilizationPercent: 97);
            card.ClocksEventReasons = reasons;
            gpuSensors.Readings =
            [
                new("nvidia0.temperature", $"{card.Name} temperature", SensorKind.Temperature, temperature, "°C"),
                new("nvidia0.clock", $"{card.Name} clock", SensorKind.Clock, clock, "MHz"),
                new("nvidia0.load", $"{card.Name} load", SensorKind.Load, 97, "%"),
            ];
        }

        // During: what else happens on the PC while the game runs. With onOff, the game's on-off test drew the change on
        // or off for the session.
        void Play(string exe, IEnumerable<FrameRow> frames, TimeSpan? breakAfter = null, string? stopsEarly = null, Action? during = null,
            bool? onOff = null)
        {
            played++;
            if (recorded is not null)
            {
                var (session, frameTimes, readings) = recorded.Sessions[played - 1];
                var moved = now - recorded.Now;
                if (onOff is { } drawn)
                    Draw(drawn, session.StartedAt + moved);
                engine.SavePlaySession(session with { StartedAt = session.StartedAt + moved, EndedAt = session.EndedAt + moved }, frameTimes,
                    readings is null ? null : readings with { StartedAt = readings.StartedAt + moved, EndedAt = readings.EndedAt + moved });
                return;
            }
            var rows = frames.ToList();
            capture.Next(rows, stopsEarly);
            if (onOff is { } on)
                Draw(on, clock.GetUtcNow());
            events.Start(++pid, exe, User);
            Online(exe);
            during?.Invoke();
            clock.Advance(TimeSpan.FromMilliseconds(rows.Sum(f => f.FrameTimeMs)));
            events.Exit(pid);
            clock.Advance(breakAfter ?? TimeSpan.FromHours(4));
        }

        // An online game swaps packets with its server from the start, 50 a second for the first 6 seconds.
        void Online(string exe)
        {
            if (Servers.TryGetValue(exe, out var server))
                packets.Play(FakeNetworkEvents.Traffic(pid, server, 300, clock.GetUtcNow(), TimeSpan.FromMilliseconds(20)));
        }

        static FrameRow Slow(double? ms, FrameRow frame) => ms is { } slow ? frame with { FrameTimeMs = slow, DisplayedTimeMs = slow } : frame;

        // What the profile runner keeps as the game's profile starts: the on-off test's draw for the session. The tour
        // has no runner, and the side is scripted rather than drawn at random, so the pictures are the same every time.
        void Draw(bool on, DateTimeOffset at) => profiles.Save(User, [.. profiles.Load(User)
            .Select(p => p.OnOffTest is { } test ? p with { OnOffTest = test with { Draw = new OnOffDraw(on, at) } } : p)]);
    }

    /// <summary>The play sessions the first sample PC of a test run saved, untagged, and the "now" they were played to.</summary>
    private static RecordedSessions? _recorded;

    private sealed record RecordedSessions(
        DateTimeOffset Now, IReadOnlyList<(PlaySession Session, IReadOnlyList<float> FrameTimes, PlayReadings? Readings)> Sessions);

    /// <summary>Saves each finished session to the Engine, keeping a copy of what the recorder handed over.</summary>
    private sealed class KeepingSessions(Engine engine) : IRecordingEngine
    {
        public List<(PlaySession Session, IReadOnlyList<float> FrameTimes, PlayReadings? Readings)> Saved { get; } = [];

        public MeasuredGame? MeasuredGameFor(string exePath) => engine.MeasuredGameFor(exePath);

        public void SavePlaySession(PlaySession session, IReadOnlyList<float> frameTimesMs, PlayReadings? play = null)
        {
            Saved.Add((session, [.. frameTimesMs], play));
            engine.SavePlaySession(session, frameTimesMs, play);
        }
    }

    private static void Check(bool succeeded, string what)
    {
        if (!succeeded)
            throw new InvalidOperationException($"The sample PC failed at {what}.");
    }

    /// <summary>The real time, moved back while NewEngine writes the earlier days' changes.</summary>
    private sealed class EarlierClock : TimeProvider
    {
        public TimeSpan Back { get; set; }

        public override DateTimeOffset GetUtcNow() => System.GetUtcNow() - Back;
    }

    /// <summary>
    /// The RTX 3080 through NVML and the 7800X3D, both on defaults. The real app reaches the CPU only through PawnIO,
    /// which this PC hasn't turned on (for Home's hint); here the CPU answers anyway, so Overclocking draws both
    /// panels' sliders. Nothing disposes these services: the tour never changes a setting, so no countdown ever runs.
    /// </summary>
    private static (GpuTuning Gpu, CpuTuning Cpu, FakeNvml Nvml) Tuning()
    {
        var safety = new TuningSafety(new InMemoryTuningStore());
        var session = safety.BeginSession();

        var nvml = new FakeNvml();
        var card = nvml.Add("NVIDIA GeForce RTX 3080");
        card.Readings = new NvmlReadings(
            TemperatureC: 47, GraphicsClockMHz: 1710, MemoryClockMHz: 9501, PowerMilliwatts: 38_500, UtilizationPercent: 4, FanPercent: 30);
        // A PCIe 4.0 card in a slot set to PCIe 3.0, its live link at that, with the classic 256 MB window into its 10 GB.
        card.PcieLinks = new NvmlPcieLinks(GpuMaxGeneration: 4, MaxGeneration: 3, MaxWidth: 16);
        card.CurrentPcieLink = (3, 16);
        card.Bar1 = new NvmlBar1(256L << 20, 10L << 30);
        var gpu = new GpuTuning([new NvidiaGpuTuning(nvml)], safety);
        gpu.RecoverAtStartup(session);

        var processor = FakeCpu.Raphael7800X3D();
        var cpu = new CpuTuning(processor, safety, new InMemoryCpuProfileStore(), processor, processor);
        cpu.RecoverAtStartup(session);
        return (gpu, cpu, nvml);
    }

    private static readonly HardwareSnapshot Hardware = new(
        "ASUSTeK COMPUTER INC.", "ROG STRIX B650E-F GAMING WIFI", "AMD Ryzen 7 7800X3D 8-Core Processor",
        [
            // Slot names with no channel in them, so PC checks can't tell the memory channels.
            new MemoryModule(MemoryType.Ddr5, RatedMts: 4800, ConfiguredMts: 6000) { SizeMb = 8192, DeviceLocator = "DIMM 1", BankLocator = "BANK 0" },
            new MemoryModule(MemoryType.Ddr5, RatedMts: 4800, ConfiguredMts: 6000) { SizeMb = 8192, DeviceLocator = "DIMM 2", BankLocator = "BANK 1" },
        ],
        ReadoutState.Unknown);

    /// <summary>
    /// The GPU and AMD's chipset driver, with lookups that find a newer Game Ready driver (591.86 over 591.74, no Studio
    /// driver) and the chipset driver already the newest, so a check shows both outcomes. The tour never installs.
    /// </summary>
    private static DriverAdapters Drivers(string scratch)
    {
        var inventory = new FakeDriverInventory
        {
            Adapters = [new DisplayAdapter("NVIDIA GeForce RTX 3080", @"PCI\VEN_10DE&DEV_2206&SUBSYS_38971462", "32.0.15.9174")],
        };
        inventory.ChipsetVersions[GpuVendor.Amd] = "6.10.17.152";
        var nvidia = new FakeDriverSource();
        nvidia.Offers[DriverBranch.GameReady] = new("591.86", DriverBranch.GameReady,
            new Uri("https://us.download.nvidia.com/Windows/591.86/591.86-desktop-win10-win11-64bit-international-dch-whql.exe"));
        var chipset = new FakeDriverSource(GpuVendor.Amd, DriverKind.Chipset, "https://www.amd.com/en/support/download/drivers.html");
        chipset.Offers[DriverBranch.GameReady] = new("6.10.17.152", DriverBranch.GameReady,
            new Uri("https://drivers.amd.com/drivers/amd_chipset_software_6.10.17.152.exe"));
        return new DriverAdapters(
            inventory, [nvidia, chipset], Path.Combine(scratch, "downloads"),
            new FakeDownloader(), new FakeSignatureVerifier(), new FakeInstallerRunner());
    }

    /// <summary>Two storage and Wi-Fi drivers that anti-cheat refuses, and an old AMD card's drivers to clean (see NewEngine).</summary>
    private static DriverCleaningAdapters DriverCleaning(string scratch)
    {
        var store = new FakeDriverStore();
        store.Installed.AddRange(
        [
            new("oem12.inf", "nv_dispi.inf", "NVIDIA", DisplayClass, "32.0.15.9174"),
            new("oem7.inf", "nv_dispi.inf", "NVIDIA", DisplayClass, "32.0.15.6094"),
            new("oem3.inf", "u0403541.inf", "Advanced Micro Devices, Inc.", DisplayClass, "32.0.11037.1004"),
            new("oem4.inf", "u0398863.inf", "Advanced Micro Devices, Inc.", DisplayClass, "31.0.24033.1003"),
        ]);
        var kernel = new FakeKernelDrivers();
        kernel.Drivers.AddRange([new("amd_sata", "1.2.1.401"), new("mtkwl6ex", "3.3.0.908")]);
        return new DriverCleaningAdapters(
            store, kernel, Path.Combine(scratch, "driver-backups"), new FakeDduSource(), Path.Combine(scratch, "ddu"),
            new FakeDownloader(), new FakeSignatureVerifier { Result = new(true, "Wagnardsoft") }, new FakeDduRunner());
    }

    /// <summary>Apps winget lists as installed (two with updates), and players its search finds outside the catalogue.</summary>
    private static FakePackageManager Packages()
    {
        var packages = new FakePackageManager();
        packages.Installed.AddRange(
        [
            new InstalledPackage("Valve.Steam", "Steam", "2.10.91.91", null, "winget"),
            new InstalledPackage("Discord.Discord", "Discord", "1.0.9170", "1.0.9175", "winget"),
            new InstalledPackage("Mozilla.Firefox", "Mozilla Firefox", "131.0", "132.0.1", "winget"),
            new InstalledPackage("7zip.7zip", "7-Zip", "24.08", null, "winget"),
        ]);
        packages.Community.AddRange(
        [
            new PackageInfo("VideoLAN.VLC", "VLC media player", "3.0.21"),
            new PackageInfo("Daum.PotPlayer", "PotPlayer", "250226"),
            new PackageInfo("MPC-BE.MPC-BE", "MPC-BE player", "1.8.3"),
        ]);
        return packages;
    }

    /// <summary>A Steam game, an Epic one, a GOG one, and VALORANT added by its .exe (see NewEngine).</summary>
    private static FakeGameSources Games() => new FakeGameSources()
        .Key(@"SOFTWARE\WOW6432Node\Valve\Steam", ("InstallPath", @"C:\Program Files (x86)\Steam"))
        .File(@"C:\Program Files (x86)\Steam\steamapps\libraryfolders.vdf", """
            "libraryfolders"
            {
            	"0"
            	{
            		"path"		"C:\\Program Files (x86)\\Steam"
            		"apps" { "730" "1" }
            	}
            }
            """)
        .File(@"C:\Program Files (x86)\Steam\steamapps\appmanifest_730.acf", """
            "AppState"
            {
            	"appid"		"730"
            	"name"		"Counter-Strike 2"
            	"installdir"		"Counter-Strike Global Offensive"
            }
            """)
        .Directory(@"C:\Program Files (x86)\Steam\steamapps\common\Counter-Strike Global Offensive")
        .File(@"C:\ProgramData\Epic\EpicGamesLauncher\Data\Manifests\A1.item", """
            { "DisplayName": "Fortnite", "AppName": "Fortnite", "InstallLocation": "C:\\Program Files\\Epic Games\\Fortnite",
              "LaunchExecutable": "FortniteGame/Binaries/Win64/FortniteLauncher.exe", "bIsIncompleteInstall": false }
            """)
        .Directory(@"C:\Program Files\Epic Games\Fortnite")
        .Key(@"SOFTWARE\WOW6432Node\GOG.com\Games\1207658924",
            ("gameName", "The Witcher 3: Wild Hunt"), ("path", @"D:\GOG Games\The Witcher 3 Wild Hunt"),
            ("exe", @"D:\GOG Games\The Witcher 3 Wild Hunt\bin\x64\witcher3.exe"))
        .Directory(@"D:\GOG Games\The Witcher 3 Wild Hunt")
        .File(Valorant);

    /// <summary>Something to find in most cleanup categories, including Windows.old (which can't be undone) and a file in use.</summary>
    private static FakeCleanupSystem Cleanup()
    {
        const long Mb = 1024 * 1024;
        var pc = new FakeCleanupSystem();
        pc.AddFile(@"C:\Windows\Temp\MpCmdRun.log", 48 * Mb);
        pc.AddFile($@"{FakeCleanupSystem.Profile}\AppData\Local\Temp\chrome_installer.log", 312 * Mb);
        pc.AddFile($@"{FakeCleanupSystem.Profile}\AppData\Local\Temp\locked.tmp", 6 * Mb, inUse: true);
        pc.AddFile(@"C:\Windows\SoftwareDistribution\Download\4f2a\windows11.0-kb5044284-x64.cab", 1240 * Mb);
        pc.AddFile($@"{FakeCleanupSystem.Profile}\AppData\Local\NVIDIA\DXCache\a1b2c3.nvph", 640 * Mb);
        pc.AddFile($@"{FakeCleanupSystem.Profile}\AppData\Local\D3DSCache\5e1f\data.bin", 210 * Mb);
        pc.AddFile($@"{FakeCleanupSystem.Profile}\AppData\Local\Microsoft\Windows\Explorer\thumbcache_256.db", 96 * Mb);
        pc.AddFile(@"C:\Windows.old\Windows\System32\ntoskrnl.exe", 18_400 * Mb);
        pc.AddFile($@"C:\$Recycle.Bin\{User}\$R1A2B3C.zip", 730 * Mb);
        return pc;
    }

    /// <summary>
    /// Reviewed services, one locked for anti-cheat, one Windows Update core, one locked for online play (Wi-Fi
    /// AutoConfig), and a driver.
    /// </summary>
    private static FakeServiceManager Services() => new FakeServiceManager()
        .Add("SysMain", ServiceStart.Automatic, displayName: "SysMain")
        .Add("WlanSvc", ServiceStart.Automatic, displayName: "WLAN AutoConfig")
        .Add("Spooler", ServiceStart.Automatic, displayName: "Print Spooler")
        .Add("WerSvc", ServiceStart.Manual, displayName: "Windows Error Reporting Service")
        .Add("wuauserv", ServiceStart.Manual, displayName: "Windows Update")
        .Add("vgc", ServiceStart.Manual, displayName: "vgc")
        .Add("AdobeARMservice", ServiceStart.Automatic, displayName: "Adobe Acrobat Update Service")
        .Add("RTCore64", ServiceStart.System, ServiceKind.Driver, "RTCore64");

    /// <summary>Run keys, a Startup folder shortcut, a Store app and a scheduled task, with publishers and sign-in costs.</summary>
    private static StartupAdapters Startup()
    {
        const string Nvidia = @"C:\Program Files\NVIDIA Corporation\NVIDIA app\CEF\NVIDIA app.exe";
        const string Updater = @"C:\Program Files (x86)\Google\GoogleUpdater\updater.exe";
        const string Spotify = @"C:\Users\aden\AppData\Roaming\Spotify\Spotify.exe";
        var sources = new FakeStartupSources();
        sources.Run.Add(new RunValue(RunKey.CurrentUser, "Discord", $"\"{Discord}\" --processStart Discord.exe", Discord));
        sources.Run.Add(new RunValue(RunKey.CurrentUser, "Steam", $"\"{Steam}\" -silent", Steam));
        sources.Run.Add(new RunValue(RunKey.LocalMachine, "NvBackend", $"\"{Nvidia}\" --minimized", Nvidia));
        sources.Files.Add(new StartupFile(StartupFolder.User, "Spotify.lnk",
            @"C:\Users\aden\AppData\Roaming\Microsoft\Windows\Start Menu\Programs\Startup\Spotify.lnk", Spotify));
        sources.Store.Add(new StoreStartupTask("Microsoft.WindowsTerminal_8wekyb3d8bbwe", "StartTerminalOnLoginTask", "Terminal",
            "Microsoft Corporation", EnabledByDefault: false, @"C:\Program Files\WindowsApps\Microsoft.WindowsTerminal\WindowsTerminal.exe"));
        var tasks = new FakeScheduledTasks();
        tasks.Tasks.Add(new ScheduledTaskInfo(@"\GoogleSystem\GoogleUpdater\GoogleUpdaterTaskSystem", true, true,
            "Google LLC", $"\"{Updater}\" --wake --system", Updater));
        var signatures = new FakeFileSignatures();
        signatures.Files[Discord] = new FileSignature(SignatureStatus.Signed, "Discord Inc.");
        signatures.Files[Steam] = new FileSignature(SignatureStatus.Signed, "Valve Corp.");
        signatures.Files[Nvidia] = new FileSignature(SignatureStatus.Signed, "NVIDIA Corporation");
        signatures.Files[Updater] = new FileSignature(SignatureStatus.Signed, "Google LLC");
        var impact = new FakeStartupImpactLog();
        impact.Measurements.Add(new StartupMeasurement(Discord, TimeSpan.FromMilliseconds(1500), 48_000_000));
        impact.Measurements.Add(new StartupMeasurement(Steam, TimeSpan.FromMilliseconds(2400), 96_000_000));
        impact.Measurements.Add(new StartupMeasurement(Nvidia, TimeSpan.FromMilliseconds(380), 12_000_000));
        return new StartupAdapters(sources, tasks, signatures, impact);
    }
}
