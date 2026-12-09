using Elynt.App.ViewModels;
using Elynt.Core.Measuring;

namespace Elynt.App.Tests;

/// <summary>
/// The verdict pills on Results and what a game's row and report say beside them: "Better" in the accent wave's outline
/// with an up arrow, "Worse" orange with a down arrow, "No clear difference" plain, "Not enough play yet" dim.
/// </summary>
public class VerdictPillTests
{
    private const string Up = "";
    private const string Down = "";

    private static readonly DateOnly Today = new(2026, 11, 22);
    private static readonly DateTimeOffset Yesterday = new(2026, 11, 21, 19, 0, 0, TimeSpan.Zero);

    private static readonly SessionView Session = new(
        Guid.Parse("0b7c6a6e-3f5d-4b8e-9f00-1a2b3c4d5e6f"), Yesterday, Yesterday.AddMinutes(65), Failure: null,
        new SessionTotals(63, 221.4, 153.2, 98.7, 2.3, 18.5, 0.35), FrameDetail: true);

    public static TheoryData<Verdict, PillLook, string, string?> Pills => new()
    {
        { Verdict.Better, PillLook.Better, "Better", Up },
        { Verdict.Worse, PillLook.Worse, "Worse", Down },
        { Verdict.NoClearDifference, PillLook.Plain, "No clear difference", null },
        { Verdict.NotEnoughPlay, PillLook.Dim, "Not enough play yet", null },
    };

    [Theory]
    [MemberData(nameof(Pills))]
    public void Each_verdict_has_its_own_pill(Verdict verdict, PillLook look, string text, string? arrow)
    {
        var pill = VerdictPill.Of(verdict);

        Assert.Equal((look, text, arrow, arrow is not null), (pill.Look, pill.Text, pill.Arrow, pill.HasArrow));
    }

    [Fact]
    public void A_game_with_a_before_and_after_shows_its_verdict_and_reason_on_its_row()
    {
        var row = Row(new GameResult("VALORANT.exe", "VALORANT", 23, Session) { Newest = Compared(Verdict.Better) });

        Assert.Equal((PillLook.Better, "1% lows up, average FPS about the same"), (row.Pill?.Look, row.Detail));
        Assert.True(row.HasPill);
        // The pill says enough: no GPU-bound pill beside it.
        Assert.False(row.GpuBound);
    }

    [Fact]
    public void A_game_that_started_again_after_an_update_says_which_and_when_under_a_dim_pill()
    {
        var row = Row(new GameResult("VALORANT.exe", "VALORANT", 4, Session)
        {
            StartedAgain = new StartedAgain(new DateTimeOffset(2026, 11, 3, 18, 0, 0, TimeSpan.Zero), "Game update to 2.31.0.0"),
        });

        Assert.Equal((PillLook.Dim, "Started again after an update"), (row.Pill?.Look, row.Pill?.Text));
        Assert.Equal("Game update to 2.31.0.0 on 3 Nov: earlier play sessions aren't compared", row.Detail);
    }

    [Fact]
    public void A_game_with_no_before_and_after_keeps_its_last_sessions_numbers_and_no_pill()
    {
        var row = Row(new GameResult("VALORANT.exe", "VALORANT", 2, Session));

        Assert.Null(row.Pill);
        Assert.False(row.HasPill);
        Assert.Equal("221 fps average · 153 fps 1% lows · 1 h 3 min measured", row.Detail);
    }

    [Fact]
    public void A_report_leads_with_its_verdict_and_the_changes_compared_each_named()
    {
        var report = View(Compared(Verdict.Better));

        Assert.Equal((PillLook.Better, "1% lows up, average FPS about the same"), (report.Pill?.Look, report.VerdictReason));
        Assert.Equal("Turn off Enhance pointer precision, Low Latency Mode: On (undone)", report.ChangesCompared);
        Assert.Equal("14 play sessions compared from before the changes, 9 from after.", report.SessionsCompared);
        Assert.False(report.ShowLastSession);
    }

    [Fact]
    public void Range_bars_show_before_and_after_with_their_likely_ranges_on_one_scale()
    {
        var report = View(Compared(Verdict.Better));

        Assert.Equal(["Average FPS", "1% lows", "Stutters", "Input lag"], report.Ranges.Select(r => r.Label));
        Assert.Equal(["218 → 221 fps", "141 → 153 fps", "4.1 → 2.3 a minute", "21 → 18 ms (est.)"], report.Ranges.Select(r => r.Values));
        foreach (var bar in report.Ranges)
        {
            Assert.InRange(bar.BeforeLeft, 0, RangeBar.Track);
            Assert.InRange(bar.AfterLeft + bar.AfterWidth, 0, RangeBar.Track);
            Assert.True(bar.BeforeWidth >= RangeBar.Smallest && bar.AfterWidth >= RangeBar.Smallest);
        }
        // 1% lows rose: the after bar sits to the right, clear of the before bar.
        var lows = report.Ranges[1];
        Assert.True(lows.AfterLeft > lows.BeforeLeft + lows.BeforeWidth);
        Assert.Equal(
            "Bars show the likely range. Only minutes with the same game build, present mode, frame generation, frame cap and GPU-bound state are compared. A difference counts once its whole range is past the normal spread on this PC: 6.5 fps for average FPS and 7.1 fps for 1% lows.",
            report.RangeNote);
    }

    [Fact]
    public void Gpu_bound_play_in_a_before_and_after_says_windows_tweaks_cant_raise_fps()
    {
        var report = View(Compared(Verdict.NoClearDifference) with { GpuBound = true });

        Assert.True(report.GpuBound);
    }

    [Fact]
    public void A_report_with_too_little_play_after_the_change_says_how_much_more_without_bars_yet()
    {
        var report = View(Compared(Verdict.NotEnoughPlay) with
        {
            Reason = "About 3 more play sessions after the changes",
            AverageFps = null,
            P1Fps = null,
            Stutters = null,
            InputLagMs = null,
        });

        Assert.Equal((PillLook.Dim, "About 3 more play sessions after the changes"), (report.Pill?.Look, report.VerdictReason));
        Assert.False(report.HasRanges);
        Assert.True(report.ShowLastSession);
    }

    [Fact]
    public void A_report_with_nothing_to_compare_yet_says_how_to_get_a_before_and_after()
    {
        var report = GameReportView.Of(new GameReport("VALORANT.exe", "VALORANT", true, true, [Session]), Today, TimeZoneInfo.Utc);

        Assert.Null(report.Pill);
        Assert.Equal(
            "Nothing to compare yet: no change was made between this game's play sessions. Make a change, keep playing as usual, and its before-and-after shows here.",
            report.VerdictReason);
        Assert.False(report.HasComparison);
    }

    private static ResultsPageViewModel.ResultRow Row(GameResult game) => new(game, Today, TimeZoneInfo.Utc);

    private static GameReportView View(Comparison comparison) =>
        GameReportView.Of(new GameReport("VALORANT.exe", "VALORANT", true, true, [Session])
        {
            LastMeasured = new SessionDetail(Session.Id, [], FrameTimes: null),
            Comparisons = [comparison],
        }, Today, TimeZoneInfo.Utc);

    private static Comparison Compared(Verdict verdict) => new(
        verdict,
        "1% lows up, average FPS about the same",
        [new("gaming.enhance-pointer-precision-off", "Turn off Enhance pointer precision"), new("gaming.nvidia-low-latency-on", "Low Latency Mode: On", Undone: true)],
        Yesterday,
        new ComparedPlay(14, 412),
        new ComparedPlay(9, 268))
    {
        AverageFps = new(218.2, 215.9, 220.4, 221.1, 218.8, 223.0, -1.4, 6.9, 6.5, Verdict.NoClearDifference),
        P1Fps = new(141.3, 138.0, 144.1, 153.2, 150.6, 156.0, 7.5, 16.4, 7.1, Verdict.Better),
        Stutters = new(4.1, 3.2, 5.0, 2.3, 1.8, 3.1, -3.0, -0.6),
        InputLagMs = new(21.0, 19.5, 22.4, 18.2, 17.1, 19.6, -4.6, -0.9),
        SpreadMeasured = true,
    };
}
