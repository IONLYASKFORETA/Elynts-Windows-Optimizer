using System.Globalization;
using Elynt.App.ViewModels;
using Elynt.Core;
using Elynt.Core.Journal;
using Elynt.Core.Registry;
using Elynt.Core.Tests;
using Elynt.Core.Tweaks;

namespace Elynt.App.Tests;

/// <summary>
/// The Undo history page's list, fed by the engine's history and drift check over the fakes: rows grouped under Today,
/// Yesterday and the date with only the time on each, and the filter that finds a change after months of use.
/// </summary>
public class UndoHistoryTests
{
    // Sunday 6 December 2026, 14:30 on this PC's clock. The invariant culture keeps the words the same on every PC.
    private static readonly DateTimeOffset Now = new(new DateTime(2026, 12, 6, 14, 30, 0, DateTimeKind.Local));
    private static readonly CultureInfo Culture = CultureInfo.InvariantCulture;

    private const string LockScreenTips = "debloat.lock-screen-tips-off";
    private const string TailoredExperiences = "privacy.tailored-experiences-off";
    private const string StartRecommendations = "debloat.start-recommendations-off";
    private const string BingInSearch = "debloat.bing-in-start-search-off";

    private readonly FakeRegistry _registry = new();
    private readonly FakeClock _clock = new(Now.AddDays(-10));
    private readonly Engine _engine;

    public UndoHistoryTests() =>
        _engine = new Engine(
            Catalogue.Default,
            new SystemAdapters(_registry, new FakeSystemInfo()),
            new ChangeJournal(new InMemoryJournalStore()),
            "S-1-5-21-test",
            clock: _clock);

    private void At(int day, int hour, int minute) =>
        _clock.Advance(new DateTimeOffset(new DateTime(2026, 12, day, hour, minute, 0, DateTimeKind.Local)) - _clock.GetUtcNow());

    private void TurnOn(string tweakId) => Assert.True(_engine.Apply(tweakId).Succeeded, tweakId);

    private static string Name(string tweakId) => Catalogue.Default.Get(tweakId).Name;

    /// <summary>The page's list as the window fills it: the history, with what the last drift check found.</summary>
    private HistoryListViewModel Page()
    {
        var list = new HistoryListViewModel();
        list.Show(_engine.ListHistory(), _engine.CheckDrift().Drifted.Select(d => d.TweakId).ToHashSet(), Now, Culture);
        return list;
    }

    /// <summary>What a Windows update does: writes its own value over each of the tweak's registry values.</summary>
    private void SetBackOutsideTheApp(string tweakId)
    {
        foreach (var step in Catalogue.Default.Get(tweakId).Steps.OfType<RegistryValueStep>())
            _registry.SetValue(step.Location, RegistryValue.DWord(0));
    }

    [Fact]
    public void Rows_sit_under_Today_Yesterday_or_their_date_newest_first_and_show_only_the_time()
    {
        At(2, 8, 0);
        TurnOn(LockScreenTips);
        At(5, 22, 15);
        TurnOn(TailoredExperiences);
        At(6, 9, 40);
        TurnOn(StartRecommendations);
        At(6, 13, 5);
        TurnOn(BingInSearch);

        var page = Page();

        Assert.Equal(
            [
                ("Today", "13:05", Name(BingInSearch)),
                ("Today", "09:40", Name(StartRecommendations)),
                ("Yesterday", "22:15", Name(TailoredExperiences)),
                ("Wednesday, 02 December 2026", "08:00", Name(LockScreenTips)),
            ],
            page.Rows.Select(r => (r.Day, r.When, r.TweakName)));
    }

    [Fact]
    public void The_filter_shows_the_changes_that_can_be_undone_that_were_undone_or_that_were_changed_outside_the_app()
    {
        At(6, 9, 0);
        TurnOn(LockScreenTips);
        TurnOn(TailoredExperiences);
        Assert.True(_engine.UndoTweak(TailoredExperiences).Succeeded);
        TurnOn(BingInSearch);
        SetBackOutsideTheApp(BingInSearch);

        var page = Page();

        page.Filter = HistoryFilter.CanBeUndone;
        // Something else changed Bing's setting since, so its undo would be refused: it isn't offered here.
        Assert.Equal([Name(LockScreenTips)], page.Rows.Select(r => r.TweakName));
        page.Filter = HistoryFilter.Undone;
        Assert.Equal([Name(TailoredExperiences)], page.Rows.Select(r => r.TweakName));
        page.Filter = HistoryFilter.ChangedOutside;
        Assert.Equal([Name(BingInSearch)], page.Rows.Select(r => r.TweakName));
        Assert.Equal("Changed outside the app", Assert.Single(page.Rows).StateText);
        page.Filter = HistoryFilter.All;
        Assert.Equal(3, page.Rows.Count);
    }

    [Fact]
    public void The_filter_offers_every_change_first_then_the_three_kinds_by_name()
    {
        var page = new HistoryListViewModel();

        Assert.Equal(
            [
                (HistoryFilter.All, "All changes"),
                (HistoryFilter.CanBeUndone, "Can be undone"),
                (HistoryFilter.Undone, "Undone"),
                (HistoryFilter.ChangedOutside, "Changed outside the app"),
            ],
            page.Filters.Select(f => (f.Filter, f.Label)));
        Assert.Equal(HistoryFilter.All, page.Filter);
    }

    [Fact]
    public void A_search_narrows_the_rows_by_name_and_the_count_under_it_says_how_many_show()
    {
        At(6, 9, 0);
        TurnOn(LockScreenTips);
        TurnOn(TailoredExperiences);
        TurnOn(StartRecommendations);

        var page = Page();
        Assert.Equal("3 changes", page.ResultCount);

        page.Search = "start menu";
        Assert.Equal([Name(StartRecommendations)], page.Rows.Select(r => r.TweakName));
        Assert.Equal("1 of 3 changes", page.ResultCount);

        page.Filter = HistoryFilter.Undone;
        Assert.Empty(page.Rows);
        Assert.Equal("No changes match. Clear the search or show all changes.", page.ResultCount);
    }

    [Fact]
    public void Showing_the_history_again_keeps_the_filter_and_the_search()
    {
        At(6, 9, 0);
        TurnOn(LockScreenTips);
        var page = Page();
        page.Filter = HistoryFilter.Undone;

        Assert.True(_engine.UndoTweak(LockScreenTips).Succeeded);
        page.Show(_engine.ListHistory(), new HashSet<string>(), Now, Culture);

        Assert.Equal(HistoryFilter.Undone, page.Filter);
        Assert.Equal([Name(LockScreenTips)], page.Rows.Select(r => r.TweakName));
        Assert.Single(page.All);
    }
}
