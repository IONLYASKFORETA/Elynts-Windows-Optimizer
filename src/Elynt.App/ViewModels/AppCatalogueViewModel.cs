using System.Collections.ObjectModel;
using System.ComponentModel;
using Elynt.Core.Apps;
using Elynt.Core.Tweaks;

namespace Elynt.App.ViewModels;

/// <summary>
/// The Apps page's Catalogue tab: every reviewed app, the filter over them, which of them winget lists as installed,
/// and what the install button will do. The window's model runs the install itself.
/// </summary>
/// <param name="jobs">The window's long jobs, which show the install queue as a dot on Apps and on the taskbar button.</param>
public sealed class AppCatalogueViewModel(LongJobs? jobs = null) : ObservableObject
{
    private string _filter = "";
    private bool _installAllRuntimes;
    private AppItemViewModel? _selected;

    // winget's last installed list by id, whatever its case, which marks the rows.
    private Dictionary<string, InstalledAppView> _installed = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The tab's install queue while it runs: its bar under the install button.</summary>
    public LongJob Job { get; } = (jobs ?? new LongJobs()).For(Sections.Apps);

    /// <summary>Every catalogue app, in group order.</summary>
    public ObservableCollection<AppItemViewModel> Apps { get; } = [];

    /// <summary>The apps the filter matches, in group order: the rows the tab draws.</summary>
    public ObservableCollection<AppItemViewModel> Shown { get; } = [];

    /// <summary>Part of an app's name or description, typed into the search box over the list.</summary>
    public string Filter
    {
        get => _filter;
        set
        {
            if (Set(ref _filter, value))
                ShowMatches();
        }
    }

    /// <summary>The selected row: the one the sidebar's search opened, or the last one clicked.</summary>
    public AppItemViewModel? Selected
    {
        get => _selected;
        set => Set(ref _selected, value);
    }

    /// <summary>
    /// Selects an app's row, as the sidebar's search opens it. A filter that hides the row is cleared so the row shows;
    /// one that shows it stays. An app the catalogue doesn't have changes nothing.
    /// </summary>
    public void Select(string appId)
    {
        if (Apps.FirstOrDefault(a => string.Equals(a.View.Id, appId, StringComparison.OrdinalIgnoreCase)) is not { } app)
            return;
        if (!Shown.Contains(app))
            Filter = "";
        if (Selected == app)
            // Said again, so the page brings the row back into view even though it was already selected.
            OnPropertyChanged(nameof(Selected));
        else
            Selected = app;
    }

    /// <summary>How many apps the filter shows, under the search box: "12 apps", or why there are none.</summary>
    public string ResultCount => Shown.Count switch
    {
        0 when Filter.Trim().Length > 0 => $"No apps match \"{Filter.Trim()}\".",
        1 => "1 app",
        var count => $"{count} apps",
    };

    /// <summary>Adds every Visual C++, DirectX legacy and .NET runtime to the install queue.</summary>
    public bool InstallAllRuntimes
    {
        get => _installAllRuntimes;
        set
        {
            if (Set(ref _installAllRuntimes, value))
                CountChanged();
        }
    }

    /// <summary>
    /// How many apps the install button installs: the ticked ones, hidden by the filter or not, and every runtime when
    /// <see cref="InstallAllRuntimes"/> is on, each once.
    /// </summary>
    public int InstallCount => Apps.Count(a => a.IsTicked || (InstallAllRuntimes && a.View.InAllRuntimes));

    /// <summary>The install button's words: "Install 3 apps".</summary>
    public string InstallText => InstallButtonText(InstallCount);

    /// <summary>The install button is off while it would install nothing.</summary>
    public bool HasAppsToInstall => InstallCount > 0;

    /// <summary>An install button's words for this many apps: "Install 3 apps", or "Install apps" for none.</summary>
    public static string InstallButtonText(int count) => count switch
    {
        0 => "Install apps",
        1 => "Install 1 app",
        _ => $"Install {count} apps",
    };

    /// <summary>
    /// Replaces the rows with the service's catalogue, each marked from winget's last installed list: reconnecting reads
    /// the catalogue again while the Apps page may still be showing, and the list is only read again when it shows anew.
    /// </summary>
    public void Show(IReadOnlyList<AppView> apps)
    {
        foreach (var app in Apps)
            app.PropertyChanged -= OnAppChanged;
        Apps.Clear();
        foreach (var app in apps)
        {
            var row = new AppItemViewModel(app);
            row.ShowInstalled(_installed.GetValueOrDefault(app.Id));
            row.PropertyChanged += OnAppChanged;
            Apps.Add(row);
        }
        ShowMatches();
        CountChanged();
    }

    private void OnAppChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AppItemViewModel.IsTicked))
            CountChanged();
    }

    private void CountChanged()
    {
        OnPropertyChanged(nameof(InstallCount));
        OnPropertyChanged(nameof(InstallText));
        OnPropertyChanged(nameof(HasAppsToInstall));
    }

    private void ShowMatches()
    {
        var search = Filter.Trim();
        Shown.Clear();
        foreach (var app in Apps.Where(a => Matches(a.Name) || Matches(a.Description)))
            Shown.Add(app);
        OnPropertyChanged(nameof(ResultCount));

        bool Matches(string text) => text.Contains(search, StringComparison.CurrentCultureIgnoreCase);
    }

    /// <summary>
    /// Marks each row from winget's installed list, matched by winget id. winget doesn't keep an id's case, so neither
    /// does the match.
    /// </summary>
    public void MarkInstalled(IReadOnlyList<InstalledAppView> installed)
    {
        _installed = installed
            .DistinctBy(a => a.Id, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(a => a.Id, StringComparer.OrdinalIgnoreCase);
        foreach (var app in Apps)
            app.ShowInstalled(_installed.GetValueOrDefault(app.View.Id));
    }
}

/// <summary>
/// An app install, update or uninstall queue as its job shows it: how far the whole queue has got, and what it is
/// doing now. Every tab of the Apps page shows its queue this way.
/// </summary>
public static class AppQueue
{
    /// <summary>The queue has moved on, as the service reports it.</summary>
    public static void Report(LongJob job, InstallProgress progress) => job.Report(Fraction(progress), Text(progress));

    /// <summary>What the queue is doing: "2 of 3: Installing Discord…", or setting up winget before any app.</summary>
    public static string Text(InstallProgress progress) =>
        progress.Position > 0 ? $"{progress.Position} of {progress.Total}: {progress.Message}" : progress.Message;

    /// <summary>
    /// The apps done, and how far the one under way has got when winget says. Null (a moving bar) while winget itself is
    /// set up, and while a queue of one app is under way with no percentage, where the apps done would say nothing.
    /// </summary>
    private static double? Fraction(InstallProgress progress)
    {
        if (progress.Position <= 0 || progress.Total <= 0)
            return null;
        var done = progress.Position - 1;
        if (progress.Stage is not (InstallStage.Installing or InstallStage.Updating or InstallStage.Uninstalling))
            return (done + 1.0) / progress.Total;
        if (progress.Percent is { } percent)
            return (done + percent) / progress.Total;
        return progress.Total > 1 ? (double)done / progress.Total : null;
    }
}
