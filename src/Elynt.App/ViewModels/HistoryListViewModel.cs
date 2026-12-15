using System.Collections.ObjectModel;
using System.Globalization;
using Elynt.Core;

namespace Elynt.App.ViewModels;

/// <summary>Which changes the Undo history shows.</summary>
public enum HistoryFilter
{
    All,

    /// <summary>Changes whose Undo would put them back now.</summary>
    CanBeUndone,

    Undone,

    /// <summary>Changes something else (usually a Windows update) has changed since, as the last drift check found.</summary>
    ChangedOutside,
}

/// <summary>One choice of the Undo history's filter, with the words the page shows for it.</summary>
public sealed record HistoryFilterChoice(HistoryFilter Filter, string Label);

/// <summary>
/// The Undo history's list: every change, newest first, each under its day (Today, Yesterday or the date) with only
/// the time on its row, narrowed by the filter and the search box so a change can be found after months of use. Needs
/// no WPF; the page groups <see cref="Rows"/> by <see cref="HistoryItemViewModel.Day"/>.
/// </summary>
public sealed class HistoryListViewModel : ObservableObject
{
    private IReadOnlyList<HistoryItemViewModel> _all = [];
    private HistoryFilterChoice _selectedFilter;
    private string _search = "";

    public HistoryListViewModel() => _selectedFilter = Filters[0];

    public IReadOnlyList<HistoryFilterChoice> Filters { get; } =
    [
        new(HistoryFilter.All, "All changes"),
        new(HistoryFilter.CanBeUndone, "Can be undone"),
        new(HistoryFilter.Undone, "Undone"),
        new(HistoryFilter.ChangedOutside, "Changed outside the app"),
    ];

    /// <summary>Every change, whatever the filter shows.</summary>
    public IReadOnlyList<HistoryItemViewModel> All => _all;

    /// <summary>The changes the filter and the search show, newest first.</summary>
    public ObservableCollection<HistoryItemViewModel> Rows { get; } = [];

    /// <summary>No change has been made yet, so the page says so in place of the search and the count.</summary>
    public bool IsEmpty => _all.Count == 0;

    public bool HasChanges => !IsEmpty;

    /// <summary>The filter's choice, as the page's drop-down sets it.</summary>
    public HistoryFilterChoice SelectedFilter
    {
        get => _selectedFilter;
        set
        {
            if (Set(ref _selectedFilter, value))
            {
                OnPropertyChanged(nameof(Filter));
                ShowMatches();
            }
        }
    }

    public HistoryFilter Filter
    {
        get => SelectedFilter.Filter;
        set => SelectedFilter = Filters.Single(f => f.Filter == value);
    }

    /// <summary>Words in the tweak's name, from the search box.</summary>
    public string Search
    {
        get => _search;
        set
        {
            if (Set(ref _search, value))
                ShowMatches();
        }
    }

    /// <summary>How many changes show, under the search box: "12 changes", "3 of 12 changes", or why there are none.</summary>
    public string ResultCount => (Rows.Count, _all.Count) switch
    {
        (0, > 0) => "No changes match. Clear the search or show all changes.",
        (var shown, var all) when shown < all => $"{shown} of {all} changes",
        (1, _) => "1 change",
        (_, var all) => $"{all} changes",
    };

    /// <summary>
    /// Replaces the rows with the engine's history, newest first, keeping the filter and the search.
    /// </summary>
    /// <param name="changedOutside">The tweaks the last drift check found changed outside the app.</param>
    /// <param name="now">This PC's time now, which decides what is today and yesterday.</param>
    /// <param name="culture">How times and dates are written.</param>
    public void Show(IReadOnlyList<ChangeView> changes, IReadOnlySet<string> changedOutside, DateTimeOffset now, CultureInfo culture)
    {
        _all = changes.Select(c => new HistoryItemViewModel(c, now, culture, changedOutside.Contains(c.TweakId))).ToList();
        OnPropertyChanged(nameof(All));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(HasChanges));
        ShowMatches();
    }

    private void ShowMatches()
    {
        var search = Search.Trim();
        Rows.Clear();
        foreach (var row in _all.Where(r => Shows(r) && r.TweakName.Contains(search, StringComparison.CurrentCultureIgnoreCase)))
            Rows.Add(row);
        OnPropertyChanged(nameof(ResultCount));
    }

    private bool Shows(HistoryItemViewModel row) => Filter switch
    {
        HistoryFilter.CanBeUndone => row.Change.CanUndo && !row.ChangedOutside,
        HistoryFilter.Undone => row.Change.State == ChangeState.Undone,
        HistoryFilter.ChangedOutside => row.ChangedOutside,
        _ => true,
    };
}
