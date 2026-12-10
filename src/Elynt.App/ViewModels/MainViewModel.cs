using System.Collections.ObjectModel;
using System.Globalization;
using Elynt.App.Theme;
using Elynt.Core;
using Elynt.Core.Apps;
using Elynt.Core.Checks;
using Elynt.Core.Drivers;
using Elynt.Core.Ipc;
using Elynt.Core.Repair;
using Elynt.Core.Tweaks;
using Elynt.Core.Updates;
using Elynt.Windows;
using Serilog;

namespace Elynt.App.ViewModels;

/// <param name="confirmDestructive">
/// Asks the user, separately from flipping the switch, to confirm a change that can't be undone.
/// </param>
/// <param name="askToRestart">
/// Asks, with a title and what is waiting, whether to restart Windows now, and restarts on Yes: after a driver install
/// that needs it, and from Home's "Restart now…".
/// </param>
/// <param name="pickGame">Asks the user for a game's .exe, or returns null when they cancel.</param>
/// <param name="confirmWarning">
/// Shows a tweak's warning (e.g. OneDrive's cloud-only files) and asks the user to confirm it before applying.
/// </param>
/// <param name="displays">The monitors on this desktop, for PC checks. The real ones unless the screenshot tour swaps them.</param>
/// <param name="mice">Every mouse's reports, which PC checks' mouse polling test listens to through the window.</param>
/// <param name="spotTest">The hotkey that starts each spot test run on Results, and its sounds, through the window.</param>
/// <param name="serviceSetup">Checks and sets up the background service. The real one unless the screenshot tour swaps it.</param>
public sealed class MainViewModel(
    Func<TweakView, bool> confirmDestructive,
    Action<string, string> askToRestart,
    Func<string?> pickGame,
    Func<TweakView, bool>? confirmWarning = null,
    IDisplays? displays = null,
    IMouseInput? mice = null,
    ISpotTestHotkey? spotTest = null,
    IServiceSetup? serviceSetup = null) : ObservableObject
{
    private StartupPageViewModel? _startup;

    public const string Home = "Home";
    public const string PerGameProfiles = "Per-game profiles";
    public const string ResultsPage = ResultsPageViewModel.Page;
    public const string PcChecksPage = PcChecksPageViewModel.Page;
    public const string UndoHistory = "Undo history";
    public const string Settings = "Settings";

    // Long jobs (repairs, cleanup, driver installs…) go over the client's own long-job connection, so switches keep working meanwhile.
    private EnginePipeClient? _client;
    private IReadOnlyList<TweakItemViewModel> _allTweaks = [];
    private IReadOnlyList<RepairToolItemViewModel> _allRepairTools = [];
    private RepairToolItemViewModel? _selectedRepairTool;
    private string _selectedPage = Home;
    private TweakItemViewModel? _selectedTweak;
    private bool _isConnected;
    private bool _isConnecting;
    private string? _refusal;
    private string? _historyMessage;
    private bool _isRestoring;
    private readonly AppUpdater _updater = new();
    private string? _updateReady;
    private bool _isInstalling;
    private string? _installStatus;
    private BiosPageViewModel? _bios;
    private WindowsUpdatePageViewModel? _windowsUpdate;
    private DriversPageViewModel? _drivers;
    private GpuTuningPageViewModel? _gpu;
    private SensorsPageViewModel? _sensors;
    private CpuTuningPageViewModel? _cpu;

    /// <summary>Every page in sidebar order: Home (the page the app opens on), the PLAY, WINDOWS and TOOLS groups, then the undo history and Settings.</summary>
    public IReadOnlyList<string> Pages { get; } = Sidebar.Pages;

    /// <summary>
    /// The selected page when the sidebar's groups list it, else null. The sidebar's groups and its pinned footer are
    /// two lists, so each shows the selection only when it holds the page.
    /// </summary>
    public string? SelectedGroupedPage
    {
        get => Sidebar.GroupedPages.Contains(SelectedPage) ? SelectedPage : null;
        set
        {
            if (value is not null)
                SelectedPage = value;
        }
    }

    /// <summary>The selected page when it is one of the footer's (Undo history, Settings), else null.</summary>
    public string? SelectedFooterPage
    {
        get => Sidebar.FooterPages.Contains(SelectedPage) ? SelectedPage : null;
        set
        {
            if (value is not null)
                SelectedPage = value;
        }
    }

    private SidebarSearchViewModel? _search;

    /// <summary>The search box at the top of the sidebar, which opens a tweak, repair tool or app on its page.</summary>
    public SidebarSearchViewModel Search => _search ??= new SidebarSearchViewModel(() => IsConnected ? _client : null, Open);

    /// <summary>A BIOS guide <see cref="Open"/> unfolded, for the Overclocking page to scroll to.</summary>
    public event Action<BiosPageViewModel.GuideItem>? GuideOpened;

    /// <summary>
    /// Opens a page with one of its rows selected: a search result, or a tweak, repair tool, app, PC check, BIOS guide or
    /// game on Results that another page or a tray note links to. A row the page doesn't list leaves the page's own
    /// selection, except a game on Results, which is selected once Results has read it.
    /// </summary>
    public void Open(PageTarget target)
    {
        // Switching pages selects the page's first row, so the target's row is selected after.
        SelectedPage = target.Page;
        if (target.RowId is not { } id)
            return;
        if (IsTweakPage && Tweaks.FirstOrDefault(t => t.Lists(id)) is { } tweak)
            SelectedTweak = tweak;
        else if (IsRepairPage && RepairTools.FirstOrDefault(t => t.View.Id == id) is { } tool)
            SelectedRepairTool = tool;
        else if (IsAppsPage)
            Catalogue.Select(id);
        else if (IsPcChecksPage)
            _ = PcChecks.SelectAsync(id);
        else if (IsResultsPage)
            Results.Select(id);
        else if (IsBiosPage && Bios!.Unfold(id) is { } guide)
            GuideOpened?.Invoke(guide);
    }

    private HomeViewModel? _home;

    /// <summary>The Home page: the PC overview, temperatures, what is waiting and a card per section.</summary>
    public HomeViewModel HomePage => _home ??= new HomeViewModel(this);

    public bool IsHomePage => SelectedPage == Home;

    public ObservableCollection<TweakItemViewModel> Tweaks { get; } = [];

    /// <summary>The Undo history page: every change the app made for this user, newest first, by day, with its filter.</summary>
    public HistoryListViewModel History { get; } = new();

    /// <summary>
    /// Every long job running (repairs, cleanups, driver and app installs…): the sidebar's dots and the taskbar button,
    /// so a job keeps showing after the user leaves its page.
    /// </summary>
    public LongJobs Jobs { get; } = new();

    private AppCatalogueViewModel? _catalogue;

    /// <summary>The Apps page's Catalogue tab: the app catalogue, its filter, what is installed and the install count.</summary>
    public AppCatalogueViewModel Catalogue => _catalogue ??= new(Jobs);

    public bool IsAppsPage => SelectedPage == Sections.Apps;

    /// <summary>The Apps page's search, installed apps (updates and uninstalls) and app list parts.</summary>
    public AppsManagerViewModel? AppsManager { get; set; }

    /// <summary>The service connection, for the page view models that send their own commands.</summary>
    internal EnginePipeClient? Client => _client;

    /// <summary>The Startup tab on the Startup &amp; Services page.</summary>
    public StartupPageViewModel Startup => _startup ??= new StartupPageViewModel(() => IsConnected ? _client : null);

    /// <summary>What something else undid, shown on the Undo history page. Set by the window, which owns the confirmation.</summary>
    public DriftViewModel? Drift { get; set; }

    /// <summary>Re-reads the switches and the history, e.g. after drift was re-applied.</summary>
    internal Task RefreshAsync() => _client is { } client ? ReloadAsync(client) : Task.CompletedTask;

    /// <summary>The Startup &amp; Services page, which shows the Startup and Services lists as tabs.</summary>
    public bool IsStartupPage => SelectedPage == Sections.StartupAndServices;

    public bool IsInstalling
    {
        get => _isInstalling;
        internal set
        {
            if (Set(ref _isInstalling, value))
                OnPropertyChanged(nameof(CanInstall));
        }
    }

    public bool CanInstall => IsConnected && !IsInstalling;

    /// <summary>What the install queue is doing now, or how it ended.</summary>
    public string? InstallStatus
    {
        get => _installStatus;
        private set => Set(ref _installStatus, value);
    }

    /// <summary>The Repair page's tools. Follow-ups (like fixing disk errors) are offered from a result instead.</summary>
    public ObservableCollection<RepairToolItemViewModel> RepairTools { get; } = [];

    public RepairToolItemViewModel? SelectedRepairTool
    {
        get => _selectedRepairTool;
        set
        {
            if (Set(ref _selectedRepairTool, value))
            {
                OnPropertyChanged(nameof(HasRepairSelection));
                OnPropertyChanged(nameof(HasDetail));
            }
        }
    }

    public bool HasRepairSelection => IsRepairPage && SelectedRepairTool is not null;

    public bool IsRepairPage => SelectedPage == Sections.Repair;

    private CleanupPageViewModel? _cleanup;

    /// <summary>The Cleanup page's scan and clean, shown above its tweaks (the hibernation file).</summary>
    public CleanupPageViewModel Cleanup => _cleanup ??= new CleanupPageViewModel(() => IsConnected ? _client : null, Jobs);

    public bool IsCleanupPage => SelectedPage == Sections.Cleanup && IsConnected;

    /// <summary>What a tweak page says above its tweaks: Gaming's note on what to expect, and advice for this PC.</summary>
    public PageNotesViewModel Notes { get; } = new();

    public string SelectedPage
    {
        get => _selectedPage;
        set
        {
            if (Set(ref _selectedPage, value))
            {
                OnPropertyChanged(nameof(SelectedGroupedPage));
                OnPropertyChanged(nameof(SelectedFooterPage));
                OnPropertyChanged(nameof(IsHistoryPage));
                OnPropertyChanged(nameof(IsHomePage));
                OnPropertyChanged(nameof(IsAppsPage));
                OnPropertyChanged(nameof(IsStartupPage));
                OnPropertyChanged(nameof(IsSectionPage));
                OnPropertyChanged(nameof(IsTweakPage));
                OnPropertyChanged(nameof(IsSettingsPage));
                OnPropertyChanged(nameof(ShowsConnectionStatus));
                OnPropertyChanged(nameof(ShowsHistoryPage));
                ShowPage();
            }
        }
    }

    public bool IsHistoryPage => SelectedPage == UndoHistory;

    /// <summary>The Undo history draws its own page: not while the status page shows in its place.</summary>
    public bool ShowsHistoryPage => IsHistoryPage && !ShowsConnectionStatus;

    /// <summary>The Settings page: the update channel and Animated accents.</summary>
    public bool IsSettingsPage => SelectedPage == Settings;

    /// <summary>
    /// Any section page (tweaks, Apps, Repair, BIOS), as opposed to the Undo history. None shows to a refused account,
    /// nor while the status page shows in its place.
    /// </summary>
    public bool IsSectionPage => !IsHistoryPage && !IsRefused && !ShowsConnectionStatus;

    private ServiceConnection? _connection;

    /// <summary>Where the window stands with its service, which the status page shows while the pages can't be used.</summary>
    public ServiceConnection Connection => _connection ??= NewConnection();

    private ServiceConnection NewConnection()
    {
        var connection = new ServiceConnection(serviceSetup ?? ServiceBootstrap.Setup);
        connection.PropertyChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(Status));
            OnPropertyChanged(nameof(CanRetry));
            OnPropertyChanged(nameof(ShowsConnectionStatus));
            OnPropertyChanged(nameof(IsSectionPage));
            OnPropertyChanged(nameof(ShowsHistoryPage));
            OnPropertyChanged(nameof(HasDetail));
        };
        return connection;
    }

    /// <summary>
    /// Shows the status page in place of every page while the window can't use its service: why, in plain words, and
    /// Retry or "Set up the service". Settings still shows, since nothing on it needs the service. A refused account
    /// sees the administrators-only page instead.
    /// </summary>
    public bool ShowsConnectionStatus => Connection.Status.ShowsPage && !IsRefused && !IsSettingsPage;

    /// <summary>The Services tab on the Startup &amp; Services page, set by the window. Null until then.</summary>
    public ServicesPageViewModel? ServicesPage { get; set; }

    /// <summary>A section page that lists tweaks.</summary>
    public bool IsTweakPage => !IsHomePage && !IsHistoryPage && !IsAppsPage && !IsRepairPage && !IsPanelPage && !IsStartupPage && !IsSettingsPage;

    /// <summary>A page that shows its own panel (Drivers, Overclocking, Per-game profiles, Results, PC checks) instead of a tweak list.</summary>
    private bool IsPanelPage => SelectedPage is Sections.Drivers or Sections.Overclocking or PerGameProfiles or ResultsPage or PcChecksPage;

    /// <summary>
    /// The line under the page's title: on a tweak section, how many of its tweaks that fit this PC are on; on any
    /// other page, what the page is for. Empty when there is nothing to say yet (a tweak section before it loads).
    /// </summary>
    public string PageSummary => IsTweakPage ? TweakSummary() : SelectedPage switch
    {
        Home => "Your PC at a glance.",
        Sections.Apps => "Install and update apps from a reviewed list, or search all of winget.",
        Sections.StartupAndServices => "Choose what starts when you sign in, and how services start.",
        Sections.Repair => "Windows' own repair tools, each saying up front whether it needs a restart.",
        Sections.Drivers => "Your GPU and chipset drivers, the latest from each vendor, and a silent install.",
        Sections.Overclocking => "GPU and CPU tuning, temperatures, and your BIOS settings with guides for this PC.",
        PerGameProfiles => "Pick a game to set what changes while it runs.",
        ResultsPage => "Your games' frame rates, measured while you play.",
        PcChecksPage => "Hidden performance losses on this PC, each with what it can cost and how to fix it.",
        UndoHistory => "Every change the app made, newest first, with undo for each one.",
        // Settings opens with its own line.
        _ => "",
    };

    private string TweakSummary()
    {
        if (Tweaks.Count == 0)
            return "";
        var count = TweakCount.Of(Tweaks.Select(t => t.View));
        return count.Total == 0 ? "None of these tweaks fit this PC." : count.Text;
    }

    /// <summary>The answer to the last restore everything, shown above the history.</summary>
    public string? HistoryMessage
    {
        get => _historyMessage;
        private set => Set(ref _historyMessage, value);
    }

    public bool IsRestoring
    {
        get => _isRestoring;
        private set
        {
            if (Set(ref _isRestoring, value))
                OnPropertyChanged(nameof(CanRestoreEverything));
        }
    }

    public bool CanRestoreEverything => IsConnected && !IsRestoring && History.All.Any(h => h.Change.CanUndo);

    public TweakItemViewModel? SelectedTweak
    {
        get => _selectedTweak;
        set
        {
            if (Set(ref _selectedTweak, value))
            {
                OnPropertyChanged(nameof(HasSelection));
                OnPropertyChanged(nameof(HasDetail));
            }
        }
    }

    public bool HasSelection => IsTweakPage && SelectedTweak is not null;

    /// <summary>
    /// Shows the right-hand detail pane: only a tweak, a repair tool, a game's profile, a game's results, This PC's
    /// results, a change's results or a PC check have details, so other pages get the width. Never beside the status page.
    /// </summary>
    public bool HasDetail =>
        !ShowsConnectionStatus &&
        (HasSelection || HasRepairSelection || HasGameSelection || HasResultSelection || HasThisPcSelection || HasChangeSelection ||
         HasCheckSelection || HasTestSelection);

    /// <summary>A game is selected on Per-game profiles, so the detail pane shows its profile editor.</summary>
    public bool HasGameSelection => IsGamesPage && Profiles.HasGame;

    private ProfilesPageViewModel? _profiles;

    /// <summary>The Per-game profiles page: the games found, and the selected game's profile editor.</summary>
    public ProfilesPageViewModel Profiles => _profiles ??= NewProfiles();

    private ProfilesPageViewModel NewProfiles()
    {
        var profiles = new ProfilesPageViewModel(() => IsConnected ? _client : null);
        profiles.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ProfilesPageViewModel.HasGame))
            {
                OnPropertyChanged(nameof(HasGameSelection));
                OnPropertyChanged(nameof(HasDetail));
            }
        };
        return profiles;
    }

    public bool IsGamesPage => IsConnected && SelectedPage == PerGameProfiles;

    private ResultsPageViewModel? _results;

    /// <summary>The Results page: the games with play sessions, and the selected game's report in the detail pane.</summary>
    public ResultsPageViewModel Results => _results ??= NewResults();

    private ResultsPageViewModel NewResults()
    {
        var results = new ResultsPageViewModel(() => IsConnected ? _client : null, spotTest: spotTest, undone: async result =>
        {
            // Undone from Results: the switches and the Undo history show it too.
            ReloadSessionSettings(result.Tweak?.Refresh);
            if (_client is { } client)
                await ReloadAsync(client);
        }, testStarted: async () =>
        {
            // A change the user had on is off for an on-off test: the switches and the Undo history show it.
            if (_client is { } client)
                await ReloadAsync(client);
        });
        results.PropertyChanged += (_, e) =>
        {
            switch (e.PropertyName)
            {
                case nameof(ResultsPageViewModel.HasGame) or nameof(ResultsPageViewModel.HasThisPc) or nameof(ResultsPageViewModel.HasChange)
                    or nameof(ResultsPageViewModel.ShowsByChange):
                    OnPropertyChanged(nameof(HasResultSelection));
                    OnPropertyChanged(nameof(HasThisPcSelection));
                    OnPropertyChanged(nameof(HasChangeSelection));
                    OnPropertyChanged(nameof(HasDetail));
                    break;
                case nameof(ResultsPageViewModel.Changes):
                    ShowResultsOnTweaks();
                    break;
                case nameof(ResultsPageViewModel.Newest):
                    HomePage.NewestResult = results.Newest;
                    break;
            }
        };
        return results;
    }

    /// <summary>Gives each tweak row its "On this PC" from Results by change, as last read.</summary>
    private void ShowResultsOnTweaks()
    {
        var changes = _results?.Changes ?? [];
        foreach (var tweak in _allTweaks)
            tweak.ShowResults(changes);
    }

    public bool IsResultsPage => IsConnected && SelectedPage == ResultsPage;

    /// <summary>A game is selected on Results' By game tab, so the detail pane shows its report.</summary>
    public bool HasResultSelection => IsResultsPage && !Results.ShowsByChange && Results.HasGame;

    /// <summary>This PC is selected on Results' By game tab, so the detail pane shows its report.</summary>
    public bool HasThisPcSelection => IsResultsPage && !Results.ShowsByChange && Results.HasThisPc;

    /// <summary>A change is selected on Results' By change tab, so the detail pane shows its result in each game.</summary>
    public bool HasChangeSelection => IsResultsPage && Results.ShowsByChange && Results.HasChange;

    private PcChecksPageViewModel? _pcChecks;

    /// <summary>
    /// The PC checks page: every check's rows and the selected one in the detail pane. Its findings feed Home's third
    /// tile and Worth a look.
    /// </summary>
    public PcChecksPageViewModel PcChecks => _pcChecks ??= NewPcChecks();

    private PcChecksPageViewModel NewPcChecks()
    {
        var checks = new PcChecksPageViewModel(() => IsConnected ? _client : null, displays ?? new WindowsDisplays(), FixAsync, mice, jobs: Jobs);
        checks.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PcChecksPageViewModel.HasCheck))
            {
                OnPropertyChanged(nameof(HasCheckSelection));
                OnPropertyChanged(nameof(HasDetail));
            }
            else if (e.PropertyName == nameof(PcChecksPageViewModel.HasTest))
            {
                OnPropertyChanged(nameof(HasTestSelection));
                OnPropertyChanged(nameof(HasDetail));
            }
            else if (e.PropertyName == nameof(PcChecksPageViewModel.Findings))
            {
                HomePage.Findings = checks.Findings;
            }
            else if (e.PropertyName == nameof(PcChecksPageViewModel.TestsNotRun))
            {
                HomePage.TestsNotRun = checks.TestsNotRun;
            }
        };
        return checks;
    }

    public bool IsPcChecksPage => IsConnected && SelectedPage == PcChecksPage;

    /// <summary>A row is selected on PC checks, so the detail pane shows what the check read and how to fix it.</summary>
    public bool HasCheckSelection => IsPcChecksPage && PcChecks.HasCheck;

    /// <summary>A test's card is selected on PC checks, so the detail pane shows its whole last result and its button.</summary>
    public bool HasTestSelection => IsPcChecksPage && PcChecks.HasTest;

    /// <summary>
    /// Runs the PC checks again: when the monitors change (a graphics driver installed outside the app resets them too),
    /// after a driver install and after a measured game closes. Nothing while disconnected; the checks run when the
    /// window connects.
    /// </summary>
    internal Task RecheckAsync() => IsConnected ? PcChecks.RunAsync() : Task.CompletedTask;

    /// <summary>
    /// A finding's fix button: its tweak's row, a cleanup scan, Windows' advanced display settings, its BIOS guide
    /// unfolded on Overclocking, or a game's profile with a program to close or cap on it, for the user to save.
    /// </summary>
    private async Task FixAsync(FixView fix)
    {
        switch (fix.Kind)
        {
            case CheckFixKind.CloseInProfile or CheckFixKind.CapUploadsInProfile when fix is { Game: { } game, App: { } app }:
                Open(new PageTarget(PerGameProfiles));
                await Profiles.ShowFixAsync(game, app, capUploads: fix.Kind == CheckFixKind.CapUploadsInProfile);
                break;
            case CheckFixKind.Tweak when fix.Page is { } page:
                Open(new PageTarget(page, fix.TweakId));
                break;
            case CheckFixKind.Cleanup:
                Open(new PageTarget(fix.Page ?? Sections.Cleanup));
                await Cleanup.ScanAsync();
                break;
            case CheckFixKind.DisplaySettings:
                Links.OpenSettings(Links.AdvancedDisplaySettings);
                break;
            case CheckFixKind.BiosGuide when fix.Page is { } page:
                Open(new PageTarget(page, fix.GuideId));
                break;
        }
    }

    /// <summary>The BIOS readouts and guides, shown on the Overclocking page. Null until the service sends them.</summary>
    public BiosPageViewModel? Bios
    {
        get => _bios;
        private set
        {
            if (Set(ref _bios, value))
                OnPropertyChanged(nameof(IsBiosPage));
        }
    }

    public bool IsBiosPage => Bios is not null && SelectedPage == Sections.Overclocking;

    /// <summary>"Check and install now" with its progress, shown above the Windows Update tweaks.</summary>
    public WindowsUpdatePageViewModel WindowsUpdate => _windowsUpdate ??= new(() => _client);

    public bool IsWindowsUpdatePage => IsConnected && SelectedPage == Sections.WindowsUpdate;

    /// <summary>The detected GPUs with driver lookup and install, shown on the Drivers page. Null until the service sends them.</summary>
    public DriversPageViewModel? Drivers
    {
        get => _drivers;
        private set
        {
            if (Set(ref _drivers, value))
                OnPropertyChanged(nameof(IsDriversPage));
        }
    }

    public bool IsDriversPage => Drivers is not null && SelectedPage == Sections.Drivers;
    /// <summary>GPU tuning, shown on the Overclocking page. Null until the service sends it.</summary>
    public GpuTuningPageViewModel? Gpu
    {
        get => _gpu;
        private set
        {
            _gpu?.Stop();
            if (Set(ref _gpu, value))
                OnPropertyChanged(nameof(IsGpuPage));
        }
    }

    public bool IsGpuPage => Gpu is not null && SelectedPage == Sections.Overclocking;

    /// <summary>Sensor readouts and the optional PawnIO driver, shown on the Overclocking page. Null until the service sends them.</summary>
    public SensorsPageViewModel? Sensors
    {
        get => _sensors;
        private set
        {
            _sensors?.Stop();
            if (Set(ref _sensors, value))
                OnPropertyChanged(nameof(IsSensorsPage));
            if (_sensors is not null)
                _sensors.Active = IsSensorsPage;
        }
    }

    public bool IsSensorsPage => Sensors is not null && SelectedPage == Sections.Overclocking;

    /// <summary>CPU tuning through PawnIO, shown on the Overclocking page. Null until the service sends it.</summary>
    public CpuTuningPageViewModel? Cpu
    {
        get => _cpu;
        private set
        {
            _cpu?.Stop();
            if (Set(ref _cpu, value))
                OnPropertyChanged(nameof(IsCpuPage));
        }
    }

    public bool IsCpuPage => Cpu is not null && SelectedPage == Sections.Overclocking;

    public bool IsOverclockingPage => IsBiosPage || IsGpuPage || IsSensorsPage || IsCpuPage;

    /// <summary>The sidebar's one line on the connection, under its dot.</summary>
    public string Status => Connection.Status.Footer;

    public bool IsConnected
    {
        get => _isConnected;
        private set
        {
            if (Set(ref _isConnected, value))
            {
                OnPropertyChanged(nameof(IsDisconnected));
                OnPropertyChanged(nameof(CanRetry));
                OnPropertyChanged(nameof(IsGamesPage));
                OnPropertyChanged(nameof(HasGameSelection));
                OnPropertyChanged(nameof(IsResultsPage));
                OnPropertyChanged(nameof(HasResultSelection));
                OnPropertyChanged(nameof(HasThisPcSelection));
                OnPropertyChanged(nameof(HasChangeSelection));
                OnPropertyChanged(nameof(IsPcChecksPage));
                OnPropertyChanged(nameof(HasCheckSelection));
                OnPropertyChanged(nameof(HasTestSelection));
                OnPropertyChanged(nameof(HasDetail));
                OnPropertyChanged(nameof(IsWindowsUpdatePage));
                OnPropertyChanged(nameof(CanRestoreEverything));
                OnPropertyChanged(nameof(CanInstall));
            }
        }
    }

    public bool IsDisconnected => !IsConnected;

    /// <summary>
    /// Why the service won't serve this Windows account (it isn't an administrator account), shown in place of the
    /// sections. Null when it hasn't refused.
    /// </summary>
    public string? Refusal
    {
        get => _refusal;
        private set
        {
            if (Set(ref _refusal, value))
            {
                OnPropertyChanged(nameof(IsRefused));
                OnPropertyChanged(nameof(ShowsPages));
                OnPropertyChanged(nameof(IsSectionPage));
                OnPropertyChanged(nameof(ShowsConnectionStatus));
                OnPropertyChanged(nameof(ShowsHistoryPage));
                OnPropertyChanged(nameof(HasDetail));
                OnPropertyChanged(nameof(CanRetry));
            }
        }
    }

    public bool IsRefused => Refusal is not null;

    /// <summary>Whether the sidebar lists the pages: not for an account the service refused, which can't use any of them.</summary>
    public bool ShowsPages => !IsRefused;

    /// <summary>
    /// Retry is offered when trying again can help: not while connecting or while Windows asks for permission, not on
    /// first run, which offers "Set up the service", and not to a refused account: the answer comes from how the account
    /// signed in, so trying again can't change it.
    /// </summary>
    public bool CanRetry => Connection.Status.OffersRetry;

    public IReadOnlyList<ReleaseChannel> Channels { get; } = Enum.GetValues<ReleaseChannel>();

    /// <summary>Stable for friends; Beta gets every build first.</summary>
    public ReleaseChannel Channel
    {
        get => _updater.Channel;
        set
        {
            if (value == _updater.Channel)
                return;
            _updater.ChangeChannel(value);
            UpdateReady = null;
            OnPropertyChanged();
            _ = CheckForUpdatesAsync();
        }
    }

    /// <summary>
    /// The "Animated accents" switch on the Settings page: whether the accent wave may move. Applied straight away and
    /// saved, so it is remembered between launches.
    /// </summary>
    public bool AnimatedAccents
    {
        get => AccentWave.IsEnabled;
        set
        {
            if (value == AccentWave.IsEnabled)
                return;
            AccentWave.IsEnabled = value;
            UserSettings.Update(s => s with { AnimatedAccents = value });
            OnPropertyChanged();
        }
    }

    /// <summary>The version downloaded and waiting for a restart, or null.</summary>
    public string? UpdateReady
    {
        get => _updateReady;
        private set
        {
            if (Set(ref _updateReady, value))
                OnPropertyChanged(nameof(HasUpdateReady));
        }
    }

    public bool HasUpdateReady => UpdateReady is not null;

    public async Task CheckForUpdatesAsync()
    {
        try
        {
            UpdateReady = await _updater.DownloadUpdateAsync();
        }
        catch (Exception ex)
        {
            // Offline or GitHub unreachable: try again next start.
            Log.Warning(ex, "Couldn't check for updates");
        }
    }

    public void RestartIntoUpdate() => _updater.RestartIntoUpdate();

    /// <summary>The status page's "Set up the service": sets the service up (Windows asks first), then connects.</summary>
    public Task SetUpServiceAsync() => ConnectAsync(setUp: true);

    /// <summary>
    /// Connects to the service and reads it, after updating or starting a service set up before when it needs it. On
    /// first run it only says the service isn't set up, until the user presses "Set up the service".
    /// </summary>
    public async Task ConnectAsync(bool setUp = false)
    {
        // Loaded, Retry and Set up can all ask; only one connect runs at a time.
        if (_isConnecting)
            return;
        _isConnecting = true;
        try
        {
            await DisconnectAsync();
            if (!await Connection.PrepareAsync(setUp))
                return;
            _client = await EnginePipeClient.ConnectAsync(timeout: TimeSpan.FromSeconds(3));
            var views = await _client.ListTweaksAsync();
            _allTweaks = TweakItemViewModel.Rows(views, FlipAsync, ChooseAsync);
            ShowResultsOnTweaks();
            Catalogue.Show(await _client.ListAppsAsync());
            _allRepairTools = (await _client.ListRepairToolsAsync()).Select(v => new RepairToolItemViewModel(v, Jobs)).ToList();
            await Notes.LoadAsync(_client);
            Bios = await LoadBiosAsync(_client);
            if (ServicesPage is not null)
                await ServicesPage.LoadAsync();
            Drivers = await LoadDriversAsync(_client);
            Gpu = await LoadGpuAsync(_client);
            Sensors = await LoadSensorsAsync(_client);
            Cpu = await LoadCpuAsync(_client);
            await HomePage.RefreshAsync();
            Refusal = null;
            IsConnected = true;
            Connection.Connected();
            // The checks answer in their own time; Home's findings tile and the page fill in when they do.
            _ = PcChecks.RunAsync();
            // So do the results, for Home's newest result and each tweak's "On this PC", before Results is opened.
            _ = Results.LoadAsync();
            ShowPage();
        }
        catch (AccountRefusedException ex)
        {
            // The service answered the first request with this, and ran nothing for the account.
            Log.Warning("The service refused this account: {Message}", ex.Message);
            await DisconnectAsync();
            // Home: the Undo history draws its own page, which would otherwise show behind the refusal.
            SelectedPage = Home;
            Refusal = ex.Message;
            Connection.Refused();
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Couldn't reach the service");
            await DisconnectAsync();
            Refusal = null;
            Connection.Unreachable();
        }
        finally
        {
            _isConnecting = false;
        }
    }

    private static async Task<BiosPageViewModel?> LoadBiosAsync(EnginePipeClient client)
    {
        try
        {
            return new BiosPageViewModel(await client.GetBiosReportAsync());
        }
        catch (EngineServiceException ex)
        {
            Log.Warning(ex, "The service couldn't build the BIOS report");
            return null;
        }
    }

    private async Task<DriversPageViewModel?> LoadDriversAsync(EnginePipeClient client)
    {
        try
        {
            return new DriversPageViewModel(await client.GetDriversAsync(), () => _client, AskToRestartAfterDriver,
                async () =>
                {
                    if (Drift is { } drift)
                        await drift.CheckAsync();
                    // A new driver can change what the display checks read.
                    await RecheckAsync();
                }, Jobs);
        }
        catch (EngineServiceException ex)
        {
            Log.Warning(ex, "The service couldn't detect the GPUs");
            return null;
        }
    }

    private void AskToRestartAfterDriver(DriverInstallResult result) => askToRestart("Restart to finish the driver install", result.Message);

    /// <summary>The restart prompt a driver install shows, for Home's "Restart now…": "Later" is the default.</summary>
    internal void AskToRestart(string title, string waiting) => askToRestart(title, waiting);

    /// <summary>Every tweak as the service last reported it, for Home's Worth a look list: nothing is read again.</summary>
    internal IEnumerable<TweakView> TweakViews => _allTweaks.Select(t => t.View);

    /// <summary>Every repair tool, follow-ups included, for Home's Repair card.</summary>
    internal IReadOnlyList<RepairToolItemViewModel> AllRepairTools => _allRepairTools;

    private static async Task<GpuTuningPageViewModel?> LoadGpuAsync(EnginePipeClient client)
    {
        try
        {
            return new GpuTuningPageViewModel(client, await client.GetGpuTuningAsync());
        }
        catch (EngineServiceException ex)
        {
            Log.Warning(ex, "The service couldn't read GPU tuning");
            return null;
        }
    }

    private async Task<CpuTuningPageViewModel?> LoadCpuAsync(EnginePipeClient client)
    {
        try
        {
            return new CpuTuningPageViewModel(client, await client.GetCpuTuningAsync(advanced: false), Jobs);
        }
        catch (EngineServiceException ex)
        {
            Log.Warning(ex, "The service couldn't read CPU tuning");
            return null;
        }
    }

    private async Task<SensorsPageViewModel?> LoadSensorsAsync(EnginePipeClient client)
    {
        try
        {
            return new SensorsPageViewModel(() => _client, await client.GetPawnIoAsync(), await client.GetSensorsAsync(), async () =>
            {
                if (_client is { } connected)
                    Bios = await LoadBiosAsync(connected);
            }, Jobs);
        }
        catch (EngineServiceException ex)
        {
            Log.Warning(ex, "The service couldn't read the sensors");
            return null;
        }
    }

    private async Task DisconnectAsync()
    {
        IsConnected = false;
        Notes.Clear();
        Gpu = null;
        Sensors = null;
        Cpu = null;
        _home?.Clear();
        _pcChecks?.Clear();
        if (_results is not null)
            _results.Active = false;
        var client = _client;
        _client = null;
        if (client is not null)
            await client.DisposeAsync();
    }

    /// <summary>Undoes one change from the history. A refusal (e.g. something else changed it since) shows on that row.</summary>
    public async Task UndoAsync(HistoryItemViewModel item)
    {
        if (_client is not { } client || !item.CanUndo)
            return;

        item.IsBusy = true;
        try
        {
            var result = await client.UndoChangeAsync(item.Change.Id);
            Log.Information("Undo change {Change} ({Tweak}): {Succeeded} {Message}", item.Change.Id, item.Change.TweakId, result.Succeeded, result.Message);
            HistoryMessage = null;
            if (result.Succeeded)
            {
                ReloadSessionSettings(result.Tweak?.Refresh);
                await ReloadAsync(client);
            }
            else
            {
                item.Message = result.Message;
            }
        }
        catch (Exception ex)
        {
            await CommandFailedAsync(ex, "Undoing a change");
            item.Message = $"Couldn't do this: {ex.Message}";
        }
        finally
        {
            item.IsBusy = false;
        }
    }

    /// <summary>Undoes every change still in place, newest first, and says which ones couldn't be undone and why.</summary>
    public async Task RestoreEverythingAsync()
    {
        if (_client is not { } client || IsRestoring)
            return;

        IsRestoring = true;
        try
        {
            var result = await client.RestoreEverythingAsync();
            Log.Information("Restore everything: {Succeeded} {Message}", result.Succeeded, result.Message);
            var problems = result.Changes.Where(c => !c.Succeeded).Select(c => $"{c.TweakName}: {c.Message}");
            HistoryMessage = string.Join(Environment.NewLine + Environment.NewLine, [result.Message, .. problems]);
            if (result.Changes.Any(c => c.Succeeded))
            {
                // Any of them may have been a session setting; re-reading is cheap.
                foreach (var refresh in Enum.GetValues<SessionRefresh>())
                    ReloadSessionSettings(refresh);
            }
            await ReloadAsync(client);
        }
        catch (Exception ex)
        {
            await CommandFailedAsync(ex, "Restore everything");
            HistoryMessage = $"Couldn't do this: {ex.Message}";
        }
        finally
        {
            IsRestoring = false;
        }
    }

    /// <summary>Re-reads the switches and the history after an undo, so both show the PC as it is now.</summary>
    private async Task ReloadAsync(EnginePipeClient client)
    {
        var views = await client.ListTweaksAsync();
        _allTweaks = TweakItemViewModel.Rows(views, FlipAsync, ChooseAsync);
        ShowResultsOnTweaks();
        await LoadHistoryAsync(client);
        if (!IsHistoryPage)
            ShowPage();
    }

    private async Task LoadHistoryAsync(EnginePipeClient client)
    {
        var history = await client.ListHistoryAsync();
        // The last drift check's finds, so their rows say they were changed outside the app.
        var changedOutside = Drift?.Items.Select(d => d.Item.TweakId).ToHashSet() ?? [];
        History.Show(history, changedOutside, DateTimeOffset.Now, CultureInfo.CurrentCulture);
        OnPropertyChanged(nameof(CanRestoreEverything));
    }

    private async Task ShowHistoryAsync()
    {
        if (_client is not { } client)
            return;
        try
        {
            await LoadHistoryAsync(client);
        }
        catch (Exception ex)
        {
            await CommandFailedAsync(ex, "Loading the undo history");
        }
    }

    private async Task CommandFailedAsync(Exception ex, string what)
    {
        if (ex is EngineServiceException)
        {
            Log.Error(ex, "{What}: the service couldn't run the command", what);
            return;
        }
        Log.Error(ex, "{What} failed", what);
        await LostAsync();
    }

    /// <summary>The service stopped answering: the window lets go of the connection, and the status page says so with Retry.</summary>
    private async Task LostAsync()
    {
        await DisconnectAsync();
        Connection.Lost();
    }

    private static void ReloadSessionSettings(SessionRefresh? refresh)
    {
        if (refresh == SessionRefresh.MouseSettings)
            MouseSettings.ReloadFromRegistry();
        else if (refresh == SessionRefresh.AccessibilityShortcuts)
            AccessibilityShortcuts.ReloadFromRegistry();
    }

    private void ShowPage()
    {
        if (IsHistoryPage)
        {
            HistoryMessage = null;
            _ = ShowHistoryAsync();
        }
        if (IsStartupPage)
            _ = Startup.LoadAsync();
        if (IsGamesPage)
            _ = Profiles.LoadAsync();
        if (IsResultsPage)
            _ = Results.LoadAsync();
        // Results follows the game being played, live, only while it shows.
        if (IsResultsPage || _results is not null)
            Results.Active = IsResultsPage;

        Notes.Show(SelectedPage);
        Tweaks.Clear();
        // Plain rows, then each header's rows, then the possible-placebo fold; tweaks that fit this PC first in each.
        foreach (var tweak in TweakItemViewModel.InPageOrder(_allTweaks.Where(t => t.View.Section == SelectedPage)))
            Tweaks.Add(tweak);
        SelectedTweak = Tweaks.FirstOrDefault();

        RepairTools.Clear();
        if (IsRepairPage)
        {
            foreach (var tool in _allRepairTools.Where(t => !t.View.IsFollowUp))
                RepairTools.Add(tool);
        }
        if (SelectedRepairTool is null || !RepairTools.Contains(SelectedRepairTool))
            SelectedRepairTool = RepairTools.FirstOrDefault();

        if (IsCleanupPage)
            _ = Cleanup.OnShownAsync();

        OnPropertyChanged(nameof(PageSummary));
        OnPropertyChanged(nameof(IsCleanupPage));
        OnPropertyChanged(nameof(IsRepairPage));
        OnPropertyChanged(nameof(IsTweakPage));
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(HasRepairSelection));
        OnPropertyChanged(nameof(HasGameSelection));
        OnPropertyChanged(nameof(HasResultSelection));
        OnPropertyChanged(nameof(HasThisPcSelection));
        OnPropertyChanged(nameof(HasChangeSelection));
        OnPropertyChanged(nameof(HasCheckSelection));
        OnPropertyChanged(nameof(HasTestSelection));
        OnPropertyChanged(nameof(HasDetail));
        OnPropertyChanged(nameof(IsBiosPage));
        OnPropertyChanged(nameof(IsWindowsUpdatePage));
        if (IsWindowsUpdatePage)
            _ = WindowsUpdate.RefreshAsync();
        OnPropertyChanged(nameof(IsDriversPage));
        OnPropertyChanged(nameof(IsGamesPage));
        OnPropertyChanged(nameof(IsResultsPage));
        OnPropertyChanged(nameof(IsPcChecksPage));
        OnPropertyChanged(nameof(IsGpuPage));
        OnPropertyChanged(nameof(IsSensorsPage));
        OnPropertyChanged(nameof(IsCpuPage));
        if (Sensors is not null)
            Sensors.Active = IsSensorsPage;
        OnPropertyChanged(nameof(IsOverclockingPage));
    }

    public Task AddGameAsync(string exePath) => ChangeGamesAsync(client => client.AddGameAsync(exePath));

    public Task RemoveGameAsync(ProfilesPageViewModel.GameRow row) => row.Game is { } game
        ? ChangeGamesAsync(client => client.RemoveGameAsync(game.ExePath ?? game.InstallPath))
        : Task.CompletedTask;

    /// <summary>
    /// Adds or removes a game, then refreshes the games (selecting one just added) and every tweak's warning, which
    /// names them.
    /// </summary>
    private async Task ChangeGamesAsync(Func<EnginePipeClient, Task<Elynt.Core.Games.GameCommandResult>> change)
    {
        if (_client is null)
            return;
        try
        {
            var result = await change(_client);
            await Profiles.LoadAsync(select: result.Game);
            Profiles.GamesMessage = result.Message;
            var views = (await _client.ListTweaksAsync()).ToDictionary(v => v.Id);
            foreach (var item in _allTweaks)
                item.ShowLatest(views);
        }
        catch (EngineServiceException ex)
        {
            Log.Error(ex, "The service couldn't change the game list");
            Profiles.GamesMessage = $"The service couldn't do this: {ex.Message}";
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Changing the game list failed");
            Profiles.GamesMessage = $"Couldn't reach the service: {ex.Message}";
            await LostAsync();
        }
    }

    /// <summary>Applies a per-game tweak to a game the user picks; the game then gets its own row and switch.</summary>
    public async Task ApplyForGameAsync(TweakItemViewModel template)
    {
        if (_client is null || !template.IsPerGame)
            return;
        var exe = pickGame();
        if (exe is null)
            return;

        template.IsBusy = true;
        try
        {
            var result = await _client.ApplyAsync(template.View.ForGame(exe));
            Log.Information("Apply {Tweak} for {Game}: {Succeeded} {Message}", template.View.Id, exe, result.Succeeded, result.Message);
            template.Message = result.Message;
            if (result.Succeeded && result.Tweak is { } game && _allTweaks.All(t => t.View.Id != game.Id))
            {
                _allTweaks = [.. _allTweaks, new TweakItemViewModel(game, FlipAsync)];
                ShowResultsOnTweaks();
                ShowPage();
                SelectedTweak = Tweaks.FirstOrDefault(t => t.View.Id == game.Id);
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Applying {Tweak} for {Game} failed", template.View.Id, exe);
            template.Message = $"Couldn't do this: {ex.Message}";
        }
        finally
        {
            template.IsBusy = false;
        }
    }

    /// <summary>
    /// "Run an on-off test in &lt;game&gt;…" under a tweak's "On this PC", once the window has asked: starts it as Results
    /// does, and says what was done on the tweak's row.
    /// </summary>
    public async Task RunOnOffTestAsync(TweakItemViewModel template, ChangeVerdictView game)
    {
        template.IsBusy = true;
        string? message;
        try
        {
            message = await Results.StartOnOffTestAsync(game);
        }
        finally
        {
            template.IsBusy = false;
        }
        if (message is null)
            return;
        // Reading the switches again made new rows and selected the page's first: the tweak stays selected, with the message.
        var row = _allTweaks.FirstOrDefault(t => t.View.Id == template.View.Id) ?? template;
        row.Message = message;
        if (row != SelectedTweak && Tweaks.Contains(row))
            SelectedTweak = row;
    }

    /// <summary>Installs the ticked apps one at a time, showing each app's progress as the service reports it.</summary>
    public async Task InstallTickedAsync()
    {
        if (_client is null || IsInstalling)
            return;

        var apps = Catalogue.Apps;
        var allRuntimes = Catalogue.InstallAllRuntimes;
        var ticked = apps.Where(a => a.IsTicked).ToList();
        var byId = apps.ToDictionary(a => a.View.Id, StringComparer.OrdinalIgnoreCase);
        foreach (var app in apps)
            app.Status = null;
        foreach (var app in ticked)
            app.Status = "Queued";
        if (allRuntimes)
            foreach (var app in apps.Where(a => a.View.InAllRuntimes))
                app.Status = "Queued";

        IsInstalling = true;
        InstallStatus = "Starting…";
        var job = Catalogue.Job;
        job.Start(InstallStatus);
        // Progress<T> brings each event back to the UI thread.
        var progress = new Progress<InstallProgress>(p =>
        {
            InstallStatus = AppQueue.Text(p);
            AppQueue.Report(job, p);
            if (p.AppId is not null && byId.TryGetValue(p.AppId, out var item))
                item.Status = StatusText(p.Stage, p.Percent);
        });
        var succeeded = false;
        try
        {
            var report = await _client.InstallAppsAsync(ticked.Select(a => a.View.Id).ToList(), allRuntimes, progress);
            Log.Information("Install queue: {Succeeded} {Message}", report.Succeeded, report.Message);
            succeeded = report.Succeeded;
            foreach (var outcome in report.Apps)
                if (byId.TryGetValue(outcome.AppId, out var item))
                    item.Status = outcome.Stage == InstallStage.Failed ? outcome.Message : StatusText(outcome.Stage, null);
            foreach (var app in apps.Where(a => a.Status == "Queued"))
                app.Status = null;
            InstallStatus = report.Message;
            if (report.Succeeded)
            {
                foreach (var app in ticked)
                    app.IsTicked = false;
                Catalogue.InstallAllRuntimes = false;
            }
        }
        catch (EngineServiceException ex)
        {
            Log.Error(ex, "The service couldn't run the install queue");
            InstallStatus = $"The service couldn't do this: {ex.Message}";
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Installing apps failed");
            InstallStatus = $"Couldn't reach the service: {ex.Message}";
            await LostAsync();
        }
        finally
        {
            job.End(succeeded);
            IsInstalling = false;
        }
        // The rows' Installed pills, and the Installed tab, follow what winget lists now.
        if (AppsManager is { } manager)
            await manager.RefreshInstalledAsync();
    }

    private static string StatusText(InstallStage stage, double? percent) => stage switch
    {
        InstallStage.Installing => percent is { } p ? $"Installing… {p:P0}" : "Installing…",
        InstallStage.Installed => "Installed",
        InstallStage.AlreadyInstalled => "Already installed",
        InstallStage.Failed => "Didn't install",
        _ => "",
    };
    /// <summary>Runs a repair tool (or the follow-up its last result offered), showing progress on <paramref name="item"/>.</summary>
    /// <param name="confirmed">The user confirmed the tool's opt-in warning.</param>
    public async Task RunRepairAsync(RepairToolItemViewModel item, string toolId, bool confirmed)
    {
        if (_client is not { } client || item.IsRunning)
            return;

        item.Start();
        try
        {
            // Progress<T> posts back to the window's thread.
            var result = await client.RunRepairAsync(toolId, confirmed, new Progress<RepairProgress>(item.Report));
            Log.Information("Repair {Tool}: {Succeeded} {Summary} (log: {Log})", toolId, result.Succeeded, result.Summary, result.LogLocation);
            item.Finish(result);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Running repair {Tool} failed", toolId);
            var summary = ex is ServiceConnectionLostException ? ex.Message : $"Couldn't run this through the service: {ex.Message}";
            item.Finish(new RepairResult(toolId, false, summary, false, null, null, ""));
        }
    }

    public RepairToolView? FindRepairTool(string toolId) => _allRepairTools.FirstOrDefault(t => t.View.Id == toolId)?.View;

    private async Task FlipAsync(TweakItemViewModel item, bool turnOn)
    {
        if (_client is null)
            return;

        item.IsBusy = true;
        try
        {
            // The service refuses a destructive apply without this flag; the app only sets it after the user confirms.
            var confirmed = false;
            if (turnOn && item.View.Reversibility == Reversibility.Destructive)
            {
                confirmed = confirmDestructive(item.View);
                if (!confirmed)
                {
                    item.Message = "Not changed.";
                    return;
                }
            }

            // Likewise for a warning the user must read first; without a way to ask, the service refuses and says why.
            var warningConfirmed = false;
            if (turnOn && item.View.ApplyWarning is not null && confirmWarning is not null)
            {
                warningConfirmed = confirmWarning(item.View);
                if (!warningConfirmed)
                {
                    item.Message = "Not changed.";
                    return;
                }
            }

            var result = turnOn
                ? await _client.ApplyAsync(item.View.Id, new ApplyOptions(ConfirmDestructive: confirmed, ConfirmWarning: warningConfirmed))
                : await _client.UndoTweakAsync(item.View.Id);
            Log.Information("{Action} {Tweak}: {Succeeded} {Message}", turnOn ? "Apply" : "Undo", item.View.Id, result.Succeeded, result.Message);
            if (result.Tweak is not null)
                item.View = result.Tweak;
            item.Message = result.Message;

            if (result.Succeeded)
                ReloadSessionSettings(item.View.Refresh);
        }
        catch (EngineServiceException ex)
        {
            // The service answered, so the connection is fine; the command itself failed.
            Log.Error(ex, "The service couldn't run the command for {Tweak}", item.View.Id);
            item.Message = $"The service couldn't do this: {ex.Message}";
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Flipping {Tweak} failed", item.View.Id);
            item.Message = $"Couldn't reach the service: {ex.Message}";
            await LostAsync();
        }
        finally
        {
            item.IsBusy = false;
            item.RefreshSwitch();
            // The title's "N of M on" follows the switch.
            OnPropertyChanged(nameof(PageSummary));
        }
    }

    /// <summary>
    /// Sets a pick-one row's choice: an option's tweak id, or null for the default. The service undoes the app's change
    /// for the option that was on, so the row then shows every option as the service reports it.
    /// </summary>
    private async Task ChooseAsync(TweakItemViewModel row, string? tweakId)
    {
        if (_client is null || row.View.Choice is not { } choice)
            return;

        row.IsBusy = true;
        try
        {
            // A warning the user must read first, as a switch asks; without a way to ask, the service refuses and says why.
            var warningConfirmed = false;
            if (tweakId is not null && confirmWarning is not null && row.Option(tweakId) is { ApplyWarning: not null } option)
            {
                warningConfirmed = confirmWarning(option);
                if (!warningConfirmed)
                {
                    row.Message = "Not changed.";
                    return;
                }
            }

            var result = await _client.ChooseAsync(choice.Id, tweakId, new ApplyOptions(ConfirmWarning: warningConfirmed));
            Log.Information("Choose {Choice} {Tweak}: {Succeeded} {Message}", choice.Id, tweakId ?? "default", result.Succeeded, result.Message);
            row.ShowChoice(result.Tweaks);
            row.Message = result.Message;

            if (result.Succeeded)
            {
                foreach (var refresh in result.Tweaks.Select(t => t.Refresh).Distinct())
                    ReloadSessionSettings(refresh);
            }
        }
        catch (EngineServiceException ex)
        {
            Log.Error(ex, "The service couldn't set the choice {Choice}", choice.Id);
            row.Message = Failed(ex);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Setting the choice {Choice} failed", choice.Id);
            row.Message = Failed(ex);
            await LostAsync();
        }
        finally
        {
            row.IsBusy = false;
            OnPropertyChanged(nameof(PageSummary));
        }

        string Failed(Exception ex) => ServiceFailure.Words(ex, $"Couldn't switch to {choice.LabelOf(tweakId)}",
            "The app can't tell whether anything was changed: the Undo history shows it.");
    }
}
