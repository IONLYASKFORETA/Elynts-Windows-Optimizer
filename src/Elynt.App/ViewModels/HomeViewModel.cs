using System.ComponentModel;
using System.Windows.Threading;
using Elynt.Core.Overview;
using Elynt.Core.Sensors;
using Elynt.Core.Tweaks;
using Serilog;

namespace Elynt.App.ViewModels;

/// <summary>
/// The Home page, from the top: the PC facts with live temperatures, four tiles, the newest result, what is worth a
/// look, what is waiting, and a card per section. Every action opens the page that deals with it.
/// </summary>
public sealed class HomeViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromSeconds(3) };
    private PcOverview? _overview;
    private SensorReport? _sensors;
    private DriftViewModel? _watchedDrift;
    private IReadOnlyList<WorthALookItem>? _findings;
    private IReadOnlyList<WorthALookItem> _testsNotRun = [];
    private NewestResult? _newestResult;
    private bool _active;
    private bool _refreshing;
    private bool _readingTemperatures;

    public HomeViewModel(MainViewModel main)
    {
        _main = main;
        _tick.Tick += async (_, _) => await RefreshTemperaturesAsync();
        _main.PropertyChanged += async (_, e) =>
        {
            if (e.PropertyName != nameof(MainViewModel.IsConnected))
                return;
            OnPropertyChanged(nameof(IsConnected));
            if (_main.IsConnected)
                await ReadCleanupScheduleAsync();
        };
    }

    /// <summary>
    /// Whether Home is on screen. While it is, the temperatures refresh every few seconds. Becoming active also asks
    /// for the overview again, which the service answers from what it already read unless a change was made since, so
    /// the counts include what changed on other pages without reading every tweak again.
    /// </summary>
    public bool Active
    {
        get => _active;
        set
        {
            if (!Set(ref _active, value))
                return;
            if (value)
            {
                _tick.Start();
                _ = RefreshAsync();
            }
            else
            {
                _tick.Stop();
            }
        }
    }

    public bool IsConnected => _main.IsConnected;

    // ---- This PC ----

    /// <summary>The card's heading: the CPU, which says most about the PC.</summary>
    public string Heading => _overview is null ? "Reading this PC…" : _overview.Hardware.Cpu ?? "This PC";

    /// <summary>The board, graphics, memory and Windows, one line each. Parts that couldn't be read are left out.</summary>
    public IReadOnlyList<Spec> Specs
    {
        get
        {
            if (_overview is not { Hardware: var pc, Windows: var windows })
                return [];
            var specs = new List<Spec>();
            if (pc.Board is { } board)
                specs.Add(new("Board", board));
            if (pc.Gpus.Count > 0)
                specs.Add(new(pc.Gpus.Count == 1 ? "Graphics" : "GPUs", string.Join(", ", pc.Gpus)));
            if (pc.MemoryMb is { } mb)
                specs.Add(new("Memory", $"{mb / 1024.0:0.#} GB"));
            specs.Add(new("Windows", WindowsText(windows)));
            return specs;
        }
    }

    private static string WindowsText(WindowsRelease windows)
    {
        var edition = windows.Edition == WindowsEdition.Unknown ? "Windows 11" : $"Windows 11 {windows.Edition}";
        var version = windows.Version is { } name ? $" {name}" : "";
        return $"{edition}{version}, build {windows.Build}";
    }

    /// <summary>
    /// The CPU's and each GPU's temperature. Without PawnIO the CPU reading, if any, is Windows' thermal zone, which
    /// is often the motherboard's, so it is called "CPU area".
    /// </summary>
    public IReadOnlyList<Spec> Temperatures
    {
        get
        {
            if (_sensors is null)
                return [];
            var readings = new List<Spec>();
            if (_sensors.Sensors.FirstOrDefault(s => s.Id == SensorIds.CpuTemperature) is { } cpu)
                readings.Add(new(_sensors.FromPawnIo ? "CPU" : "CPU area", Degrees(cpu.Value)));
            // A card's own temperature is "<card>.temperature"; other readings (hotspot, memory) aren't another GPU.
            var gpus = _sensors.Sensors
                .Where(s => s.Kind == SensorKind.Temperature && s.Id != SensorIds.CpuTemperature && s.Id.EndsWith(".temperature", StringComparison.Ordinal))
                .ToList();
            for (var i = 0; i < gpus.Count; i++)
                readings.Add(new(gpus.Count == 1 ? "GPU" : $"GPU {i + 1}", Degrees(gpus[i].Value)));
            return readings;
        }
    }

    private static string Degrees(double celsius) => $"{celsius:0} °C";

    public bool HasTemperatures => Temperatures.Count > 0;

    /// <summary>Without PawnIO: how to get the CPU's own temperature, worded as on the Overclocking page.</summary>
    public string? TemperatureNote => _sensors?.Note;

    public bool HasTemperatureNote => !string.IsNullOrEmpty(TemperatureNote);

    public bool HasNoTemperatures => !HasTemperatures && !HasTemperatureNote;

    // ---- Tiles ----

    public int TweaksOn => _overview?.TweaksOn ?? 0;

    public string TweaksOnCaption => $"tweaks on, of {_overview?.TweaksApplicable ?? 0} that fit this PC";

    public int RestartsWaiting => _overview?.PendingReboots ?? 0;

    public string RestartsCaption => RestartsWaiting == 1 ? "change waiting for a restart" : "changes waiting for a restart";

    private bool DriversChecked => _main.Drivers?.Checked == true;

    public int DriverUpdates => _main.Drivers?.UpdatesFound ?? 0;

    /// <summary>The number of driver updates found at the last check, or a dash before the first check.</summary>
    public string DriverUpdatesText => DriversChecked ? DriverUpdates.ToString() : "–";

    public string DriverUpdatesCaption =>
        !DriversChecked ? "drivers not checked yet" :
        DriverUpdates == 1 ? "driver update found at the last check" : "driver updates found at the last check";

    /// <summary>
    /// The PC checks' findings, each as a Worth a look item, or null until the PC checks have run. The PC checks page
    /// fills this in: from then on the third tile counts findings instead of driver updates, and each finding is listed
    /// first under Worth a look.
    /// </summary>
    public IReadOnlyList<WorthALookItem>? Findings
    {
        get => _findings;
        set
        {
            if (!Set(ref _findings, value))
                return;
            OnPropertyChanged(nameof(FindingsCount));
            OnPropertyChanged(nameof(FindingsCaption));
            OnPropertyChanged(nameof(ShowsFindings));
            OnPropertyChanged(nameof(ShowsDriversTile));
            OnPropertyChanged(nameof(Worth));
        }
    }

    /// <summary>The third tile counts findings once the PC checks have run; until then it shows the drivers.</summary>
    public bool ShowsFindings => Findings is not null;

    public bool ShowsDriversTile => !ShowsFindings;

    public int FindingsCount => Findings?.Count ?? 0;

    public string FindingsCaption => FindingsCount == 1 ? "finding on PC checks" : "findings on PC checks";

    /// <summary>Changes something else undid (a Windows update, an app's own update), from the drift check at sign-in.</summary>
    public int DriftFound => _main.Drift?.Items.Count ?? 0;

    public string DriftCaption => DriftFound == 1 ? "change undone outside the app" : "changes undone outside the app";

    // ---- Newest result ----

    /// <summary>The newest result, or null until there is one. The Results page fills this in; the card shows only then.</summary>
    public NewestResult? NewestResult
    {
        get => _newestResult;
        set
        {
            if (Set(ref _newestResult, value))
                OnPropertyChanged(nameof(HasNewestResult));
        }
    }

    public bool HasNewestResult => NewestResult is not null;

    // ---- Worth a look ----

    /// <summary>
    /// The PC checks' tests not yet run, as Worth a look items, listed after the checks Home runs itself (drivers,
    /// cleanup). The PC checks page fills this in; empty until then.
    /// </summary>
    public IReadOnlyList<WorthALookItem> TestsNotRun
    {
        get => _testsNotRun;
        set
        {
            if (Set(ref _testsNotRun, value))
                OnPropertyChanged(nameof(Worth));
        }
    }

    /// <summary>What is worth doing next, from what the window already loaded. A list, never a score or a count.</summary>
    public WorthALookList Worth => _overview is null
        ? WorthALookList.Empty
        : WorthALook.Build(
            _main.TweakViews,
            driversNotChecked: _main.Drivers is { HasProblem: false, Checked: false },
            gpu: _main.Drivers?.FirstGpu,
            cleanupNotRun: _main.Cleanup is { BytesToClean: null, BytesFreed: null, WeeklyEnabled: false },
            findings: Findings,
            testsNotRun: TestsNotRun);

    // ---- Waiting ----

    /// <summary>What needs the user: a restart to finish changes, or a page that deals with it.</summary>
    public IReadOnlyList<WaitingItem> Waiting
    {
        get
        {
            var waiting = new List<WaitingItem>();
            if (RestartsWaiting > 0)
                waiting.Add(new(RestartText, null));
            if (DriverUpdates > 0)
                waiting.Add(new(DriverUpdates == 1 ? "A newer driver is available" : $"{DriverUpdates} newer drivers are available", Sections.Drivers));
            if (DriftFound > 0)
                waiting.Add(new(DriftFound == 1
                    ? "1 change was undone outside the app"
                    : $"{DriftFound} changes were undone outside the app", MainViewModel.UndoHistory));
            return waiting;
        }
    }

    private string RestartText => RestartsWaiting == 1
        ? "1 change takes effect after a restart"
        : $"{RestartsWaiting} changes take effect after a restart";

    public bool HasWaiting => Waiting.Count > 0;

    public bool NothingWaiting => !HasWaiting;

    // ---- Sections ----

    /// <summary>A card per section with a useful line, in sidebar order. Empty until the overview arrives.</summary>
    public IReadOnlyList<SectionCard> SectionCards =>
        _overview is null ? [] : ViewModels.SectionCards.Of(_overview.Sections, Tools());

    /// <summary>What each page of tools last loaded, for its card: nothing here reads the PC again.</summary>
    private ToolFacts Tools()
    {
        var repairs = _main.AllRepairTools;
        var installed = _main.AppsManager?.InstalledApps;
        var startup = _main.Startup.Items;
        var gpus = _main.Gpu?.Gpus;
        return new ToolFacts
        {
            RepairTools = repairs.Count(t => !t.View.IsFollowUp),
            RepairRunning = repairs.FirstOrDefault(t => t.IsRunning)?.Name,
            // Every PC has some app installed, so an empty list hasn't been read yet.
            AppUpdates = installed is { Count: > 0 } ? installed.Count(a => a.CanUpdate) : null,
            StartupItemsOn = startup.Count > 0 ? startup.Count(i => i.IsOn) : null,
            Drivers = _main.Drivers is { } drivers ? new DriverFacts(drivers.HasProblem, drivers.Checked, drivers.UpdatesFound) : null,
            BytesToClean = _main.Cleanup.BytesToClean,
            BytesFreed = _main.Cleanup.BytesFreed,
            WeeklyCleanup = _main.Cleanup.WeeklyEnabled,
            TunableGpus = gpus?.Count ?? 0,
            GpusAtDefaults = gpus?.All(g => g.AtDefaults) ?? true,
            CpuTuning = _main.Cpu?.Available == true,
        };
    }

    // ---- Actions ----

    public void Open(string page) => _main.SelectedPage = page;

    /// <summary>A Worth a look item's button: opens its page with its row selected, then starts what the page's own button would.</summary>
    public async Task OpenAsync(WorthALookItem item)
    {
        _main.Open(item.Opens);
        switch (item.Starts)
        {
            case WorthALookStart.DriverCheck when _main.Drivers is { } drivers:
                await drivers.CheckAllAsync();
                break;
            case WorthALookStart.CleanupScan:
                await _main.Cleanup.ScanAsync();
                break;
        }
    }

    /// <summary>"Restart now…": the driver install's restart prompt, which asks first and has "Later" as the default.</summary>
    public void RestartNow() => _main.AskToRestart("Restart to finish your changes", $"{RestartText}.");

    /// <summary>Forgets the service's figures when the connection drops, so nothing old shows as current.</summary>
    public void Clear()
    {
        _overview = null;
        _sensors = null;
        OnPropertyChanged(string.Empty);
    }

    /// <summary>Asks for the overview and the temperatures, and re-reads what the other pages last loaded.</summary>
    public async Task RefreshAsync()
    {
        WatchDrift();
        if (_refreshing || _main.Client is not { } client)
        {
            OnPropertyChanged(string.Empty);
            return;
        }
        _refreshing = true;
        try
        {
            _overview = await client.GetPcOverviewAsync();
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Couldn't read the PC overview");
        }
        finally
        {
            _refreshing = false;
        }
        OnPropertyChanged(string.Empty);
        await RefreshTemperaturesAsync();
    }

    /// <summary>Whether weekly cleaning is on decides whether Cleanup is worth a look, so it is read once on connecting.</summary>
    private async Task ReadCleanupScheduleAsync()
    {
        await _main.Cleanup.OnShownAsync();
        OnPropertyChanged(nameof(Worth));
        OnPropertyChanged(nameof(SectionCards));
    }

    private async Task RefreshTemperaturesAsync()
    {
        if (_readingTemperatures || _main.Client is not { } client)
            return;
        _readingTemperatures = true;
        try
        {
            _sensors = await client.GetSensorsAsync();
            OnPropertyChanged(nameof(Temperatures));
            OnPropertyChanged(nameof(HasTemperatures));
            OnPropertyChanged(nameof(TemperatureNote));
            OnPropertyChanged(nameof(HasTemperatureNote));
            OnPropertyChanged(nameof(HasNoTemperatures));
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "Refreshing the Home page's temperatures failed");
        }
        finally
        {
            _readingTemperatures = false;
        }
    }

    /// <summary>The drift check runs after the window connects, while Home is showing, so its result is followed live.</summary>
    private void WatchDrift()
    {
        if (_main.Drift is not { } drift || drift == _watchedDrift)
            return;
        _watchedDrift = drift;
        drift.PropertyChanged += OnDriftChanged;
    }

    private void OnDriftChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(DriftViewModel.HasDrift))
            return;
        OnPropertyChanged(nameof(DriftFound));
        OnPropertyChanged(nameof(DriftCaption));
        OnPropertyChanged(nameof(Waiting));
        OnPropertyChanged(nameof(HasWaiting));
        OnPropertyChanged(nameof(NothingWaiting));
    }

    /// <summary>One line of the This PC card: a part and what it is, or a temperature.</summary>
    public sealed record Spec(string Label, string Value);

    /// <summary>Something waiting for the user.</summary>
    /// <param name="Page">The page that deals with it, or null for changes waiting for a restart, which offer "Restart now…".</param>
    public sealed record WaitingItem(string Text, string? Page)
    {
        public bool OffersRestart => Page is null;

        public bool OpensPage => Page is not null;
    }
}

/// <summary>The newest result for Home's card: the game, its verdict and one line, with "Open Results".</summary>
/// <param name="Game">The game, or "This PC".</param>
/// <param name="Verdict">The verdict's words, such as "Better".</param>
/// <param name="Line">One line on what changed, such as "1% lows 141 → 153 fps after 3 changes, over 23 play sessions."</param>
/// <param name="Opens">The Results page, with the game selected.</param>
public sealed record NewestResult(string Game, string Verdict, string Line, PageTarget Opens);
