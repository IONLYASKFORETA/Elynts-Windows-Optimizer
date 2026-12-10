using Elynt.Core.Cleanup;
using Elynt.Core.Journal;
using Elynt.Core.Profiles;
using Elynt.Core.Repair;
using Elynt.Core.Safety;
using Elynt.Core.Setup;
using Elynt.Core.Tuning;
using Elynt.Core.Tuning.Cpu;
using Elynt.Core.Tweaks;
using Elynt.Service;
using Elynt.Windows;
using Serilog;

ServicePaths.EnsureCreated();

Log.Logger = new LoggerConfiguration()
    .MinimumLevel.Information()
    .WriteTo.File(
        Path.Combine(ServicePaths.Logs, "service-.log"),
        rollingInterval: RollingInterval.Day,
        retainedFileCountLimit: 14,
        fileSizeLimitBytes: 10 * 1024 * 1024,
        rollOnFileSizeLimit: true)
    .CreateLogger();

try
{
    // Never change anything on an OS the tweaks weren't written for.
    var support = OsSupport.Check(WindowsSystemInfo.Describe());
    if (!support.Supported)
    {
        Log.Fatal("Not starting: {Message}", support.Message);
        return 1;
    }

    var builder = Host.CreateApplicationBuilder(args);
    builder.Services.AddWindowsService(options => options.ServiceName = "ElyntOptimizer");
    builder.Services.AddSerilog();
    builder.Services.AddSingleton(Catalogue.Default);
    // Pipe commands and per-game profiles take turns in this one lane.
    builder.Services.AddSingleton<Elynt.Core.CommandLane>();
    builder.Services.AddSingleton(new ChangeJournal(new JsonFileJournalStore(ServicePaths.Journal)));
    builder.Services.AddSingleton(services => new SafetyNet(
        new WindowsRestorePoints(),
        new WindowsStoreBackups(ServicePaths.Backups),
        logger: services.GetRequiredService<ILogger<SafetyNet>>()));
    builder.Services.AddSingleton<IRepairLogStore>(new FileRepairLogStore(ServicePaths.RepairLogs));
    builder.Services.AddSingleton<ICleanupScheduleStore>(new JsonFileCleanupScheduleStore(ServicePaths.CleanupSchedule));
    builder.Services.AddSingleton<Elynt.Core.Drift.IDriftStore>(new Elynt.Core.Drift.JsonFileDriftStore(ServicePaths.Drift));
    builder.Services.AddSingleton(new TuningSafety(new JsonFileTuningStore(ServicePaths.Tuning)));
    builder.Services.AddSingleton<AdlxGpuTuning>();
    builder.Services.AddSingleton<IgclGpuTuning>();
    builder.Services.AddSingleton<NvmlLibrary>();
    builder.Services.AddSingleton<NvapiDrs>();
    // One per GPU vendor, shared by every connection and the per-game profiles, so each takes turns on its driver.
    builder.Services.AddSingleton<IReadOnlyList<Elynt.Core.Drivers.IDriverSettings>>(sp =>
    [
        new Elynt.Core.Drivers.NvidiaDriverSettings(sp.GetRequiredService<NvapiDrs>()),
        new Elynt.Core.Drivers.IntelDriverSettings(sp.GetRequiredService<IgclGpuTuning>()),
        // AMD's shares the tuning's ADLX session, which also counts ADLX's settings-changed events for live drift.
        new Elynt.Core.Drivers.AmdDriverSettings(sp.GetRequiredService<AdlxGpuTuning>()),
    ]);
    builder.Services.AddSingleton(sp => new GpuTuning(
        [
            sp.GetRequiredService<AdlxGpuTuning>(),
            sp.GetRequiredService<IgclGpuTuning>(),
            new NvidiaGpuTuning(sp.GetRequiredService<NvmlLibrary>()),
        ],
        sp.GetRequiredService<TuningSafety>(),
        logger: sp.GetRequiredService<ILogger<GpuTuning>>()));
    // CPU tuning reaches the CPU only through PawnIO, and only once the user has turned PawnIO on.
    builder.Services.AddSingleton(sp => new CpuTuning(
        new PawnIoCpuTuning(new WindowsPawnIo(new ProcessInstallerRunner(TimeSpan.FromMinutes(5))), Path.Combine(ServicePaths.PawnIo, "modules")),
        sp.GetRequiredService<TuningSafety>(),
        new JsonFileCpuProfileStore(ServicePaths.CpuProfile),
        new CpuStressTest(),
        new WindowsCpuStabilityEvents(),
        logger: sp.GetRequiredService<ILogger<CpuTuning>>()));
    // Before the pipe: hardware is recovered before any command arrives, and closed after the pipe stops.
    builder.Services.AddHostedService<TuningHost>();
    builder.Services.AddSingleton<IProfileStore>(new JsonFileProfileStore(ServicePaths.Profiles));
    builder.Services.AddSingleton<ProfileNotes>();
    builder.Services.AddSingleton<WindowsProcesses>();
    builder.Services.AddSingleton<WindowsTimerResolution>();
    builder.Services.AddSingleton<Elynt.Core.Measuring.ISessionStore>(new Elynt.Core.Measuring.JsonFileSessionStore(ServicePaths.Sessions));
    // The game being measured now: the session recorder feeds it, and each window's Engine streams it as the live readout.
    builder.Services.AddSingleton<Elynt.Core.Measuring.LiveFeed>();
    builder.Services.AddSingleton<Elynt.Core.Measuring.IFrameCapture>(sp => new PresentMonCapture(
        new Elynt.Core.Measuring.PresentMonTool(ServicePaths.BundledPresentMon, ServicePaths.PresentMon),
        sp.GetRequiredService<ILogger<PresentMonCapture>>()));
    // What every play session's connection check reads and pings: kernel network events, ICMP and the routing table.
    // Each window's Engine shares them too, for the connection tests the user starts and the Wi-Fi check.
    builder.Services.AddSingleton(sp => new Elynt.Core.Connection.NetworkAdapters(
        new KernelNetworkEvents(sp.GetRequiredService<ILogger<KernelNetworkEvents>>()), new WindowsPinger(), new WindowsNetworkInterfaces()));
    // What is sampled beside every play session, for the checks that run during a game and each minute's temperatures
    // and clocks: v1's sensor sources (best first), each GPU vendor's slowdown reasons and live PCIe link, Windows'
    // event 37, which graphics chip the game runs on, the power source, memory, and the other programs' processor use.
    // The counter readers are singletons so the host disposes their queries.
    builder.Services.AddSingleton<WindowsGameGpuUse>();
    builder.Services.AddSingleton<WindowsMemoryUse>();
    builder.Services.AddSingleton(sp => new Elynt.Core.Checks.PlayAdapters(
        [new NvmlSensors(sp.GetRequiredService<NvmlLibrary>()), new WindowsSensors()],
        [
            new Elynt.Core.Checks.NvidiaGpuSpeed(sp.GetRequiredService<NvmlLibrary>(), sp.GetRequiredService<NvapiDrs>()),
            sp.GetRequiredService<IgclGpuTuning>(),
            sp.GetRequiredService<AdlxGpuTuning>(),
        ],
        new WindowsCpuSpeedLimits())
    {
        GpuUse = sp.GetRequiredService<WindowsGameGpuUse>(),
        Power = new WindowsPowerState(),
        Memory = sp.GetRequiredService<WindowsMemoryUse>(),
        Programs = new WindowsProgramCpu(),
    });
    builder.Services.AddSingleton<Elynt.Core.Checks.IPlayCheckStore>(new Elynt.Core.Checks.JsonFilePlayCheckStore(ServicePaths.PlayChecks));
    // This PC's readings, whole-PC: the This PC host keeps them, and each window's Engine compares them.
    builder.Services.AddSingleton<Elynt.Core.Measuring.IThisPcStore>(new Elynt.Core.Measuring.JsonFileThisPcStore(ServicePaths.ThisPc));
    // Before the pipe: temporary changes left behind by a crash or reboot are undone before any command arrives.
    builder.Services.AddSingleton<ProfileHost>();
    builder.Services.AddHostedService(sp => sp.GetRequiredService<ProfileHost>());
    builder.Services.AddHostedService<EngineHost>();
    builder.Services.AddHostedService<WeeklyCleanupService>();
    builder.Services.AddHostedService<StandbyListCleanerHost>();
    builder.Services.AddHostedService<CpuReapplyHost>();
    builder.Services.AddHostedService<ThisPcHost>();

    builder.Build().Run();
    return 0;
}
catch (Exception ex)
{
    Log.Fatal(ex, "The service stopped unexpectedly");
    throw;
}
finally
{
    Log.CloseAndFlush();
}
