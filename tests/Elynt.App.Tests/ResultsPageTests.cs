using System.IO.Pipes;
using Elynt.App.ViewModels;
using Elynt.Core.Ipc;
using Elynt.Core.Tests;

namespace Elynt.App.Tests;

/// <summary>
/// The Results page against the screenshot tour's made-up PC, served over a real pipe as the app sees it: the games
/// with play sessions and their verdicts, the selected game's report in the detail pane, its switches and Clear.
/// </summary>
public sealed class ResultsPageTests : IAsyncLifetime
{
    private readonly string _pipeName = $"elynt-test-{Guid.NewGuid():N}";
    private readonly DirectoryInfo _scratch = Directory.CreateTempSubdirectory("elynt-results-page-");
    private readonly CancellationTokenSource _stop = new();
    private Task _server = Task.CompletedTask;
    private EnginePipeClient _client = null!;

    public async ValueTask InitializeAsync()
    {
        var engine = SamplePc.NewEngine(_scratch.FullName);
        var server = new EnginePipeServer(
            () => new NamedPipeServerStream(_pipeName, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte, PipeOptions.Asynchronous),
            _ => engine,
            new FakeAdministratorCheck());
        _server = server.RunAsync(_stop.Token);
        _client = await EnginePipeClient.ConnectAsync(_pipeName, cancellation: TestContext.Current.CancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        await _client.DisposeAsync();
        await _stop.CancelAsync();
        await _server;
        _scratch.Delete(recursive: true);
    }

    private async Task<ResultsPageViewModel> OpenAsync(CancellationToken cancellation)
    {
        var page = new ResultsPageViewModel(() => _client);
        await page.LoadAsync().WaitAsync(cancellation);
        return page;
    }

    [Fact(Timeout = 10_000)]
    public async Task The_page_lists_games_newest_played_first_with_their_newest_verdicts()
    {
        var page = await OpenAsync(TestContext.Current.CancellationToken);

        Assert.Equal(["VALORANT", "Fortnite", "Counter-Strike 2", "The Witcher 3: Wild Hunt"], page.Games.Select(g => g.Name));
        Assert.True(page.MeasureEveryGame);
        Assert.False(page.HasNoGames);
        Assert.Equal(
            [PillLook.Dim, PillLook.Better, PillLook.Worse, PillLook.Dim],
            page.Games.Select(g => g.Pill!.Look));

        var valorant = page.Games[0];
        Assert.True(valorant.LastFailed);
        Assert.Equal(("Not enough play yet", "About 4 more play sessions after the changes"), (valorant.Pill!.Text, valorant.Detail));
        Assert.StartsWith("Today, ", valorant.When);

        var fortnite = page.Games[1];
        Assert.Equal("1% lows up, average FPS about the same", fortnite.Detail);
        Assert.Equal("Average FPS down, 1% lows about the same", page.Games[2].Detail);
        var witcher = page.Games[3];
        Assert.Equal("Started again after an update", witcher.Pill!.Text);
        Assert.Matches("^Game update to 4.0.4.71 on .+: earlier play sessions aren't compared$", witcher.Detail);
    }

    [Fact(Timeout = 10_000)]
    public async Task A_game_whose_newest_session_failed_shows_why_under_its_verdict()
    {
        var page = await OpenAsync(TestContext.Current.CancellationToken);

        // The newest played game is selected first.
        var report = page.Report!;
        Assert.Equal("VALORANT", report.Name);
        Assert.Equal("6 play sessions", report.Summary);
        Assert.Equal((PillLook.Dim, "About 4 more play sessions after the changes"), (report.Pill!.Look, report.VerdictReason));
        Assert.Equal(SamplePc.StoppedCapture, report.LatestFailure);
        Assert.False(report.GpuBound);
        Assert.Equal([true, false, false, false, false, false], report.Sessions.Select(s => s.Failed));
        Assert.Contains("Couldn't measure this session", report.Sessions[0].Text);
    }

    [Fact(Timeout = 10_000)]
    public async Task A_game_with_a_verdict_leads_its_report_with_it_the_changes_compared_and_range_bars()
    {
        var ct = TestContext.Current.CancellationToken;
        var page = await OpenAsync(ct);

        await page.SelectAsync(page.Games.Single(g => g.Name == "Fortnite")).WaitAsync(ct);

        var report = page.Report!;
        Assert.Equal((PillLook.Better, "1% lows up, average FPS about the same"), (report.Pill!.Look, report.VerdictReason));
        Assert.Equal("Low Latency Mode: On, Turn off multiplane overlay", report.ChangesCompared);
        Assert.Equal(["Average FPS", "1% lows", "Stutters", "Input lag"], report.Ranges.Select(r => r.Label));
        Assert.StartsWith("Bars show the likely range.", report.RangeNote);
        Assert.Equal("4 play sessions compared from before the changes, 4 from after.", report.SessionsCompared);
        Assert.False(report.ShowLastSession);
    }

    [Fact(Timeout = 10_000)]
    public async Task A_gpu_bound_game_says_so_and_draws_its_frame_times()
    {
        var ct = TestContext.Current.CancellationToken;
        var page = await OpenAsync(ct);

        await page.SelectAsync(page.Games.Single(g => g.Name == "Fortnite")).WaitAsync(ct);

        var report = page.Report!;
        Assert.True(report.GpuBound);
        Assert.Null(report.LatestFailure);
        Assert.Equal("The graphics card was the limit 100% of the time.", report.Limit);
        Assert.Equal(
            ["Average FPS", "1% lows", "0.1% lows", "Stutters", "Input lag"],
            report.Numbers.Select(n => n.Label));
        Assert.Equal("25 ms (est.)", report.Numbers[4].Value);
        Assert.True(report.HasChart);
        Assert.Equal(300, report.ChartPoints!.Split(' ').Length);
        Assert.StartsWith("Dashed line: 6.9 ms (144 fps)", report.ChartNote);
    }

    [Fact(Timeout = 10_000)]
    public async Task Each_online_games_row_has_its_last_sessions_pings_and_an_offline_game_none()
    {
        var page = await OpenAsync(TestContext.Current.CancellationToken);

        Assert.Equal(
            ["Ping 1 ms router · 9 ms ISP · 34 ms server", "Ping 1 ms router · 9 ms ISP · 28 ms server", "Ping 1 ms router · 9 ms ISP · 31 ms* relay", null],
            page.Games.Select(g => g.Ping));
    }

    [Fact(Timeout = 10_000)]
    public async Task A_games_report_shows_its_last_sessions_connection_check_with_jitter_named_in_full()
    {
        var ct = TestContext.Current.CancellationToken;
        var page = await OpenAsync(ct);

        var connection = page.Report!.Connection!;
        Assert.Equal([("ROUTER", "1 ms"), ("ISP", "9 ms"), ("GAME SERVER", "34 ms")], connection.Targets.Select(t => (t.Label, t.Value)));
        Assert.Equal(
            "Jitter 22 ms · loss 4%. Only the server spikes, so the problem is the route to it or the server itself, which nothing on this PC can fix.",
            connection.Summary);
        Assert.Contains("Jitter is the 95th-percentile ping minus the lowest.", connection.Note);

        Assert.False(connection.HasFootnote);

        await page.SelectAsync(page.Games.Single(g => g.Name == "The Witcher 3: Wild Hunt")).WaitAsync(ct);
        Assert.False(page.Report!.HasConnection);
    }

    [Fact(Timeout = 10_000)]
    public async Task A_relay_that_doesnt_answer_ping_shows_the_last_router_before_it_in_its_place()
    {
        var ct = TestContext.Current.CancellationToken;
        var page = await OpenAsync(ct);

        await page.SelectAsync(page.Games.Single(g => g.Name == "Counter-Strike 2")).WaitAsync(ct);

        var connection = page.Report!.Connection!;
        Assert.Equal([("ROUTER", "1 ms"), ("ISP", "9 ms"), ("VALVE RELAY", "31 ms*")], connection.Targets.Select(t => (t.Label, t.Value)));
        Assert.Equal("*Valve's relay doesn't answer ping, so this is the last router before it.", connection.Footnote);
        Assert.StartsWith("Jitter 2 ms · loss 0%. Steady all the way to Valve's relay", connection.Summary);
    }

    [Fact(Timeout = 10_000)]
    public async Task Switching_a_game_off_and_measuring_off_for_every_game_reach_the_service()
    {
        var ct = TestContext.Current.CancellationToken;
        var page = await OpenAsync(ct);

        page.MeasureThisGame = false;
        await WaitUntilAsync(() => page.ReportMessage is not null, ct);
        Assert.Equal("VALORANT isn't measured any more. Its play sessions so far stay until you clear them.", page.ReportMessage);

        page.MeasureEveryGame = false;
        await WaitUntilAsync(() => page.Message is not null && page.Report!.EveryGameOff, ct);
        Assert.StartsWith("Measuring is off", page.Message);

        // Both stay as switched when the page is read again.
        var again = await OpenAsync(ct);
        Assert.False(again.MeasureEveryGame);
        Assert.False(again.MeasureThisGame);
    }

    [Fact(Timeout = 10_000)]
    public async Task Clear_takes_the_game_off_the_page()
    {
        var ct = TestContext.Current.CancellationToken;
        var page = await OpenAsync(ct);
        await page.SelectAsync(page.Games.Single(g => g.Name == "Counter-Strike 2")).WaitAsync(ct);

        await page.ClearAsync().WaitAsync(ct);

        Assert.Equal("Cleared Counter-Strike 2's 8 play sessions. Its next play starts afresh.", page.Message);
        Assert.Equal(["VALORANT", "Fortnite", "The Witcher 3: Wild Hunt"], page.Games.Select(g => g.Name));
        Assert.Equal("VALORANT", page.Report?.Name);
    }

    [Fact(Timeout = 10_000)]
    public async Task The_game_being_played_says_playing_now_and_its_report_shows_its_live_readout()
    {
        var ct = TestContext.Current.CancellationToken;
        var page = await OpenAsync(ct);
        Assert.Equal([true, false, false, false], page.Games.Select(g => g.Playing));

        page.Active = true;
        await WaitUntilAsync(() => page.Live?.HasFrames == true, ct);

        var live = page.Live!;
        Assert.Equal(("236", "4.2 ms", "Slowest frame in that second: 14 ms."), (live.Fps, live.FrameTime, live.Slowest));
        Assert.Equal(["1 ms", "9 ms", "34 ms"], live.Connection!.Targets.Select(t => t.Value));
        page.Active = false;
        Assert.Null(page.Live);
    }

    [Fact(Timeout = 10_000)]
    public async Task The_live_readout_shows_only_in_the_report_of_the_game_being_played()
    {
        var ct = TestContext.Current.CancellationToken;
        var page = await OpenAsync(ct);
        page.Active = true;
        await WaitUntilAsync(() => page.HasLive, ct);

        await page.SelectAsync(page.Games.Single(g => g.Name == "Fortnite")).WaitAsync(ct);
        Assert.False(page.HasLive);

        await page.SelectAsync(page.Games.Single(g => g.Playing)).WaitAsync(ct);
        Assert.True(page.Live!.HasFrames);
        page.Active = false;
    }

    private static async Task WaitUntilAsync(Func<bool> condition, CancellationToken cancellation)
    {
        while (!condition())
            await Task.Delay(10, cancellation);
    }
}
