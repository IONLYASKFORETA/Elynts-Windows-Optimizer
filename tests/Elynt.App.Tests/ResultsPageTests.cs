using System.IO.Pipes;
using Elynt.App.ViewModels;
using Elynt.Core.Ipc;
using Elynt.Core.Tests;

namespace Elynt.App.Tests;

/// <summary>
/// The Results page against the screenshot tour's made-up PC, served over a real pipe as the app sees it: the games
/// with play sessions, the selected game's report in the detail pane, its switches and Clear.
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
    public async Task The_page_lists_games_newest_played_first_with_their_last_session()
    {
        var page = await OpenAsync(TestContext.Current.CancellationToken);

        Assert.Equal(["VALORANT", "Fortnite"], page.Games.Select(g => g.Name));
        Assert.True(page.MeasureEveryGame);
        Assert.False(page.HasNoGames);

        var valorant = page.Games[0];
        Assert.True(valorant.LastFailed);
        Assert.Equal($"Couldn't measure the last session: {SamplePc.StoppedCapture}", valorant.Detail);
        Assert.StartsWith("Today, ", valorant.When);

        var fortnite = page.Games[1];
        Assert.True(fortnite.GpuBound);
        Assert.Equal("142 fps average · 105 fps 1% lows · 4 min measured", fortnite.Detail);
    }

    [Fact(Timeout = 10_000)]
    public async Task A_game_whose_newest_session_failed_shows_why_and_its_last_measured_session()
    {
        var page = await OpenAsync(TestContext.Current.CancellationToken);

        // The newest played game is selected first.
        var report = page.Report!;
        Assert.Equal("VALORANT", report.Name);
        Assert.Equal("2 play sessions", report.Summary);
        Assert.Equal(SamplePc.StoppedCapture, report.LatestFailure);
        Assert.StartsWith("Yesterday, ", report.LastMeasuredWhen);
        Assert.Equal(("Average FPS", "239 fps"), (report.Numbers[0].Label, report.Numbers[0].Value));
        Assert.False(report.GpuBound);
        Assert.Equal([true, false], report.Sessions.Select(s => s.Failed));
        Assert.Contains("Couldn't measure this session", report.Sessions[0].Text);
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

        await page.ClearAsync().WaitAsync(ct);

        Assert.Equal("Cleared VALORANT's 2 play sessions. Its next play starts afresh.", page.Message);
        Assert.Equal(["Fortnite"], page.Games.Select(g => g.Name));
        Assert.Equal("Fortnite", page.Report?.Name);
    }

    private static async Task WaitUntilAsync(Func<bool> condition, CancellationToken cancellation)
    {
        while (!condition())
            await Task.Delay(10, cancellation);
    }
}
