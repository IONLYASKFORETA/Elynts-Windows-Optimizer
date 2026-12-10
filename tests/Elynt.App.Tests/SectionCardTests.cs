using Elynt.App.ViewModels;
using Elynt.Core.Overview;
using Elynt.Core.Tweaks;

namespace Elynt.App.Tests;

/// <summary>
/// Home's section cards: a tweak section says how many of its tweaks are on, with a meter; a section of tools says one
/// useful thing from what its page last loaded, with no meter, so no card shows an empty bar.
/// </summary>
public class SectionCardTests
{
    [Fact]
    public void A_tweak_section_says_how_many_are_on_with_a_meter_and_a_tool_section_has_a_line_and_no_meter()
    {
        var cards = SectionCards.Of(
            [new(Sections.Gaming, 9, 27), new(Sections.Repair, 0, 0)],
            new ToolFacts { RepairTools = 12 });

        Assert.Equal([(Sections.Gaming, "9 of 27 on", true), (Sections.Repair, "12 repair tools", false)],
            cards.Select(c => (c.Section, c.Line, c.HasMeter)));
        Assert.Equal(9 / 27.0, cards[0].Fraction);
    }

    [Theory]
    [InlineData(false, false, 0, "Not checked yet")]
    [InlineData(false, true, 0, "Up to date at the last check")]
    [InlineData(false, true, 1, "1 newer driver found")]
    [InlineData(false, true, 2, "2 newer drivers found")]
    [InlineData(true, false, 0, "No driver to check")]
    public void Drivers_say_whether_they_were_checked_and_what_was_found(bool problem, bool @checked, int updates, string line)
    {
        var tools = new ToolFacts { Drivers = new DriverFacts(problem, @checked, updates) };

        Assert.Equal(line, Line(Sections.Drivers, tools));
    }

    [Fact]
    public void Cleanup_says_what_a_scan_found_what_a_clean_freed_or_that_it_has_not_run()
    {
        // Cleanup has a tweak too (the hibernation file), but the card says what the page is mostly for.
        var cleanup = new SectionCount(Sections.Cleanup, 0, 1);

        Assert.Equal("Not scanned yet", Line(cleanup, new ToolFacts()));
        Assert.Equal("Cleans the safe caches weekly", Line(cleanup, new ToolFacts { WeeklyCleanup = true }));
        Assert.Equal("About 1.7 GB to clean", Line(cleanup, new ToolFacts { BytesToClean = 1_825_361_101 }));
        Assert.Equal("Freed 640.0 MB", Line(cleanup, new ToolFacts { BytesFreed = 671_088_640, WeeklyCleanup = true }));
    }

    [Theory]
    [InlineData(null, "Install apps from a reviewed list")]
    [InlineData(0, "No app updates")]
    [InlineData(1, "1 app update")]
    [InlineData(2, "2 app updates")]
    public void Apps_say_how_many_updates_winget_lists_once_the_installed_apps_are_read(int? updates, string line) =>
        Assert.Equal(line, Line(Sections.Apps, new ToolFacts { AppUpdates = updates }));

    [Theory]
    [InlineData(null, "Choose what starts at sign-in")]
    [InlineData(0, "No startup items on")]
    [InlineData(1, "1 startup item on")]
    [InlineData(5, "5 startup items on")]
    public void Startup_and_Services_says_how_many_startup_items_are_on_once_they_are_read(int? on, string line) =>
        Assert.Equal(line, Line(Sections.StartupAndServices, new ToolFacts { StartupItemsOn = on }));

    [Fact]
    public void Repair_names_the_tool_that_is_running()
    {
        Assert.Equal("Running: System File Checker", Line(Sections.Repair, new ToolFacts { RepairTools = 12, RepairRunning = "System File Checker" }));
        Assert.Equal("Windows' own repair tools", Line(Sections.Repair, new ToolFacts()));
    }

    [Theory]
    [InlineData(1, true, false, "GPU on default settings")]
    [InlineData(2, true, false, "GPUs on default settings")]
    [InlineData(1, false, false, "GPU tuned")]
    [InlineData(0, true, true, "CPU tuning available")]
    [InlineData(0, true, false, "Temperatures and BIOS guides")]
    public void Overclocking_says_whether_the_GPU_is_tuned_or_what_else_it_offers(int gpus, bool atDefaults, bool cpu, string line) =>
        Assert.Equal(line, Line(Sections.Overclocking, new ToolFacts { TunableGpus = gpus, GpusAtDefaults = atDefaults, CpuTuning = cpu }));

    [Fact]
    public void A_tweak_section_where_nothing_fits_this_PC_says_so_without_a_meter()
    {
        var card = Assert.Single(SectionCards.Of([new(Sections.Security, 0, 0)], new ToolFacts()));

        Assert.Equal(("No tweaks fit this PC", false), (card.Line, card.HasMeter));
    }

    private static string Line(string section, ToolFacts tools) => Line(new SectionCount(section, 0, 0), tools);

    private static string Line(SectionCount count, ToolFacts tools)
    {
        var card = Assert.Single(SectionCards.Of([count], tools));
        Assert.False(card.HasMeter);
        return card.Line;
    }
}
