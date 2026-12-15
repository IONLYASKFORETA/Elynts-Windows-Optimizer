using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Elynt.App.Theme;
using Elynt.App.ViewModels;
using Elynt.Core;
using Elynt.Core.Checks;
using Elynt.Core.Search;
using Elynt.Core.Startup;
using Elynt.Windows;
using Microsoft.Win32;

namespace Elynt.App;

public partial class MainWindow : Window
{
    // Below this width the sidebar folds to its icons and the detail pane narrows, so the page between them keeps room.
    private const double CompactBelow = 1200;

    public static readonly DependencyProperty IsCompactProperty = DependencyProperty.Register(
        nameof(IsCompact), typeof(bool), typeof(MainWindow), new PropertyMetadata(false, (d, _) => ((MainWindow)d).Fold()));

    // AMD's driver reports each change to its settings as it happens; the window asks this often whether one came in.
    private static readonly TimeSpan DriverSettingsEvery = TimeSpan.FromSeconds(10);

    private readonly MainViewModel _model;
    private TrayNotes? _tray;
    private DispatcherTimer? _driverSettingsWatch;

    /// <summary>The monitors the PC checks read: the real ones, unless the screenshot tour swaps in the sample PC's before the window opens.</summary>
    public static IDisplays Displays { get; set; } = new WindowsDisplays();

    /// <summary>
    /// Checks and sets up the background service: the real one, unless the screenshot tour swaps in its own before the
    /// window opens to show the first run without a UAC prompt.
    /// </summary>
    public static IServiceSetup ServiceSetup { get; set; } = ServiceBootstrap.Setup;

    /// <summary>Whether the window is narrow enough that the sidebar shows only its icons.</summary>
    public bool IsCompact
    {
        get => (bool)GetValue(IsCompactProperty);
        private set => SetValue(IsCompactProperty, value);
    }

    public MainWindow()
    {
        _model = new MainViewModel(ConfirmDestructive, AskToRestart, PickGame, ConfirmWarning, Displays, new RawInputMice(this),
            new WindowsSpotTestHotkey(this), ServiceSetup);
        _model.AppsManager = new AppsManagerViewModel(_model, ConfirmNotReviewed, ConfirmUninstall);
        _model.ServicesPage = new ServicesPageViewModel(() => _model.Client, ConfirmDriverChange);
        _model.Cleanup.ConfirmDestructive = ConfirmDestructiveCleanup;
        _model.Drift = new DriftViewModel(() => _model.Client, ConfirmDestructiveReapply, _model.RefreshAsync);
        InitializeComponent();
        // Opens at 1600×1000, or the screen's work area where that is smaller, and never remembers its size.
        var screen = SystemParameters.WorkArea;
        (Width, Height) = (Math.Min(Width, screen.Width), Math.Min(Height, screen.Height));
        SourceInitialized += (_, _) => TitleBar.Paint(this);
        AccentWave.Follow(this);
        SizeChanged += (_, e) => IsCompact = e.NewSize.Width < CompactBelow;
        // A click anywhere but the search or its results closes the results, as a drop-down does.
        PreviewMouseDown += (_, _) =>
        {
            if (_model.Search.IsOpen && !SearchFlyout.IsMouseOver && !SearchBox.IsMouseOver && !SearchButton.IsMouseOver)
                _model.Search.IsOpen = false;
        };
        DataContext = _model;
        // The page the user is looking at: a long job that fails there needs no red taskbar button to say so.
        Activated += (_, _) => WatchPage();
        Deactivated += (_, _) => WatchPage();
        _model.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.SelectedPage))
                WatchPage();
        };
        _model.Startup.ConfirmDelete = ConfirmDeleteStartupItem;
        _model.Profiles.PickApp = PickApp;
        _model.Profiles.PickUploadApp = () => FilePickers.AppToCap(this);
        _model.Profiles.PickGameExe = folder => FilePickers.Game(this, folder);
        Loaded += async (_, _) =>
        {
            await _model.ConnectAsync();
            _tray = new TrayNotes(_model.Startup, ShowFromTray, () => _model.Client, OpenFromTray, _model.RecheckAsync);
            // The first look after connecting takes note of what is already there.
            await _tray.CheckAsync();
            // The first look at the graphics drivers' changes only takes note: the drift check just after covers those.
            await _model.Drift!.CheckAfterDriverChangeAsync();
            // Once per sign-in: the window starts with Windows, so this is the per-boot drift check.
            if (await _model.Drift!.CheckAsync() is { } drift)
                _tray.ShowDrift(drift, ShowDrift);
            WatchDriverSettings();
            await _model.CheckForUpdatesAsync();
        };
        // A monitor plugged in or out, or a resolution or refresh rate changed: the display checks read again.
        SystemEvents.DisplaySettingsChanged += DisplaysChanged;
        Closed += (_, _) =>
        {
            SystemEvents.DisplaySettingsChanged -= DisplaysChanged;
            _driverSettingsWatch?.Stop();
            _tray?.Dispose();
        };
    }

    /// <summary>
    /// Checks for drift as soon as a graphics driver reports a change to its settings (AMD Software changing one of the
    /// app's), with a tray note when it finds something new to re-apply.
    /// </summary>
    private void WatchDriverSettings()
    {
        _driverSettingsWatch = new DispatcherTimer { Interval = DriverSettingsEvery };
        _driverSettingsWatch.Tick += async (_, _) =>
        {
            if (await _model.Drift!.CheckAfterDriverChangeAsync() is { } drift)
                _tray?.ShowDrift(drift, ShowDrift);
        };
        _driverSettingsWatch.Start();
    }

    private void WatchPage() => _model.Jobs.Watching = IsActive ? _model.SelectedPage : null;

    /// <summary>Windows raises this on its own thread, so the checks run again on the window's.</summary>
    private void DisplaysChanged(object? sender, EventArgs e) => Dispatcher.BeginInvoke(() => _ = _model.RecheckAsync());

    private void Fold()
    {
        SidebarColumn.Width = new GridLength(IsCompact ? 72 : 232);
        Detail.Width = IsCompact ? 320 : 400;
        // The results hang off the search of the sidebar it was opened in.
        _model.Search.IsOpen = false;
    }

    /// <summary>Folded, the search button opens the box over the page, ready to type in.</summary>
    private void OpenSearch(object sender, RoutedEventArgs e)
    {
        _model.Search.IsOpen = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => Keyboard.Focus(CompactSearchBox));
    }

    /// <summary>Coming back to a box that still holds a query shows its results again.</summary>
    private void SearchBoxFocused(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (_model.Search.Query.Trim().Length > 0)
            _model.Search.IsOpen = true;
    }

    /// <summary>In the box: Enter opens the best match, Down moves to the results, Escape closes them.</summary>
    private void SearchBoxKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Enter when _model.Search.Results.FirstOrDefault() is { } best:
                _model.Search.Choose(best);
                e.Handled = true;
                break;
            case Key.Down when SearchResults.Items.Count > 0:
                SearchResults.SelectedIndex = 0;
                (SearchResults.ItemContainerGenerator.ContainerFromIndex(0) as ListBoxItem)?.Focus();
                e.Handled = true;
                break;
            case Key.Escape:
                _model.Search.IsOpen = false;
                e.Handled = true;
                break;
        }
    }

    /// <summary>In the results: Enter opens the one picked with the arrow keys, Escape goes back to the box.</summary>
    private void SearchResultsKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && SearchResults.SelectedItem is SearchResult chosen)
        {
            _model.Search.Choose(chosen);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            _model.Search.IsOpen = false;
            Keyboard.Focus(IsCompact ? SearchButton : SearchBox);
            e.Handled = true;
        }
    }

    private void ChooseResult(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is SearchResult chosen)
            _model.Search.Choose(chosen);
    }

    private void RestartIntoUpdate(object sender, RoutedEventArgs e) => _model.RestartIntoUpdate();

    private async void Retry(object sender, RoutedEventArgs e) => await _model.ConnectAsync();

    private async void SetUpService(object sender, RoutedEventArgs e) => await _model.SetUpServiceAsync();

    private bool ConfirmNotReviewed(IReadOnlyList<string> names) =>
        ConfirmDialog.Ask(this, new Question(
            "Install apps nobody has reviewed?",
            $"These apps aren't in the reviewed catalogue:\n\n{string.Join("\n", names)}\n\n" +
            "Nobody has checked that they are free, safe or install silently. Install them only if you trust the publisher.",
            "Install anyway"));

    private bool ConfirmUninstall(string name, string note) =>
        ConfirmDialog.Ask(this, new Question($"Uninstall {name}?", note.Trim(), "Uninstall", ConfirmRisk.Destructive));

    /// <summary>The separate confirmation a destructive tweak needs. "Cancel" is the default button.</summary>
    private bool ConfirmDestructive(TweakView tweak) => DestructiveTweakDialog(tweak).Ask();

    /// <summary>The dialog <see cref="ConfirmDestructive"/> asks with, not yet shown. The screenshot tour shows it too.</summary>
    public ConfirmDialog DestructiveTweakDialog(TweakView tweak) => new(this, Question.Destructive(tweak));

    /// <summary>The warning a tweak needs read before it is applied (OneDrive, the Store). "Cancel" is the default button.</summary>
    private bool ConfirmWarning(TweakView tweak) => ConfirmDialog.Ask(this, Question.Warning(tweak));

    /// <summary>Drivers can stop Windows from starting, so changing one is asked about first. "Cancel" is the default.</summary>
    private bool ConfirmDriverChange(ServiceItemViewModel item, Elynt.Core.Tweaks.ServiceStart start) =>
        ConfirmDialog.Ask(this, new Question(
            $"Set the {item.Title} driver to {start}?",
            "Changing how a driver starts can stop Windows from starting if your hardware needs it.\n\n" +
            "The previous configuration is saved and can be put back from the Services page or the Undo history.",
            $"Set to {start}",
            ConfirmRisk.Destructive));

    /// <summary>The separate confirmation deleting a startup item needs. "Cancel" is the default button.</summary>
    private bool ConfirmDeleteStartupItem(StartupItemView item) =>
        ConfirmDialog.Ask(this, new Question(
            $"Delete {item.Name} from startup?",
            $"{item.Location}\n\nThis can't be undone. Turning it off instead stops it starting and can be undone.",
            "Delete it",
            ConfirmRisk.Destructive));

    /// <summary>The separate confirmation destructive cleanup categories need. "Cancel" is the default button.</summary>
    private bool ConfirmDestructiveCleanup(string warnings) =>
        ConfirmDialog.Ask(this, new Question(
            "Clean these for good?",
            $"Cleaning these can't be undone:\n\n{warnings}",
            "Clean them",
            ConfirmRisk.Destructive));

    private void ShowDrift()
    {
        ShowFromTray();
        _model.SelectedPage = MainViewModel.UndoHistory;
    }

    /// <summary>A tray note's click: the window, with the page it is about open at its row (a game on Results).</summary>
    private void OpenFromTray(PageTarget target)
    {
        ShowFromTray();
        _model.Open(target);
    }

    private bool ConfirmDestructiveReapply(string names) =>
        ConfirmDialog.Ask(this, new Question(
            "Re-apply changes that can't be undone?",
            $"These were undone outside the app, and putting them back can't be undone:\n\n{names}\n\nThe rest are re-applied either way.",
            "Re-apply them too",
            ConfirmRisk.Destructive,
            Safe: "Only the rest"));

    private void ShowFromTray()
    {
        Show();
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;
        Activate();
    }

    /// <summary>
    /// The restart prompt: after a driver installer reported that Windows must restart, and from Home's "Restart now…".
    /// "Later" is the default.
    /// </summary>
    private void AskToRestart(string title, string waiting)
    {
        var restart = ConfirmDialog.Ask(this, new Question(
            title, $"{waiting}\n\nSave your work in other apps first.", "Restart now", Safe: "Later"));
        if (restart)
            Process.Start(new ProcessStartInfo("shutdown.exe", "/r /t 0") { UseShellExecute = false, CreateNoWindow = true });
    }

    private string? PickGame() => FilePickers.Game(this);

    private string? PickApp() => FilePickers.AppToClose(this);
}
