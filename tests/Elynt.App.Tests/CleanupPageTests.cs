using System.IO.Pipes;
using Elynt.App.ViewModels;
using Elynt.Core.Cleanup;
using Elynt.Core.Ipc;
using Elynt.Core.Tests;
using Elynt.Core.Tweaks;

namespace Elynt.App.Tests;

/// <summary>The Cleanup page against the screenshot tour's made-up PC, served over a real pipe as the app sees it.</summary>
public sealed class CleanupPageTests : IAsyncLifetime
{
    private readonly string _pipeName = $"elynt-test-{Guid.NewGuid():N}";
    private readonly DirectoryInfo _scratch = Directory.CreateTempSubdirectory("elynt-cleanup-page-");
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

    [Fact(Timeout = 10_000)]
    public async Task Scan_says_scan_again_once_a_scan_has_shown_the_sizes()
    {
        var page = new CleanupPageViewModel(() => _client);
        var before = page.ScanText;

        await page.ScanAsync().WaitAsync(TestContext.Current.CancellationToken);

        Assert.Equal(("Scan", "Scan again"), (before, page.ScanText));
    }

    [Fact(Timeout = 10_000)]
    public async Task The_clean_button_says_how_much_the_ticked_categories_free()
    {
        var page = new CleanupPageViewModel(() => _client);
        var before = page.CleanText;

        await page.ScanAsync().WaitAsync(TestContext.Current.CancellationToken);
        var scanned = page.CleanText;
        // The sample PC's Windows Update downloads take 1,240 MB of the 1,702 MB ticked.
        page.Categories.Single(c => c.Name == "Windows Update downloads").IsTicked = false;
        var unticked = page.CleanText;
        foreach (var category in page.Categories)
            category.IsTicked = false;

        Assert.Equal(("Clean", "Clean 1.7 GB", "Clean 462.0 MB", "Clean"), (before, scanned, unticked, page.CleanText));
    }

    [Fact(Timeout = 10_000)]
    public async Task A_bar_follows_the_clean_category_by_category_and_goes_when_it_ends()
    {
        var page = new CleanupPageViewModel(() => _client);
        await page.ScanAsync().WaitAsync(TestContext.Current.CancellationToken);
        var scanned = page.IsBusy;

        page.Begin(CleanupPhase.Cleaning);
        var started = (page.IsBusy, page.Job.IsRunning, page.Job.Value, page.CanClean, page.Status);
        page.Report(new CleanupProgress(CleanupPhase.Cleaning, CleanupCategoryIds.Thumbnails, "Thumbnail cache", 3, 4));
        var reported = (page.Job.Value, page.Status);
        page.End();
        // A report the service sent just before the end can arrive after it, and mustn't bring the bar back.
        page.Report(new CleanupProgress(CleanupPhase.Cleaning, CleanupCategoryIds.Thumbnails, "Thumbnail cache", 4, 4));

        Assert.False(scanned);
        Assert.Equal((true, true, 0.0, false, "Cleaning…"), started);
        Assert.Equal((0.5, "Cleaning Thumbnail cache (3 of 4)…"), reported);
        Assert.Equal((false, false, true, "Cleaning Thumbnail cache (3 of 4)…"), (page.IsBusy, page.Job.IsRunning, page.CanScan, page.Status));
    }

    [Fact(Timeout = 10_000)]
    public async Task A_clean_puts_a_dot_on_Cleanup_and_its_bar_on_the_taskbar_until_it_ends()
    {
        var jobs = new LongJobs();
        var page = new CleanupPageViewModel(() => _client, jobs);
        await page.ScanAsync().WaitAsync(TestContext.Current.CancellationToken);
        var scanned = (jobs.Running.Count, jobs.TaskbarState);

        page.Begin(CleanupPhase.Cleaning);
        page.Report(new CleanupProgress(CleanupPhase.Cleaning, CleanupCategoryIds.Thumbnails, "Thumbnail cache", 3, 4));
        var cleaning = (jobs.Running[Sections.Cleanup], jobs.TaskbarState, jobs.TaskbarValue);
        page.End(succeeded: false);

        Assert.Equal((0, TaskbarState.None), scanned);
        Assert.Equal(("Cleaning Thumbnail cache (3 of 4)…", TaskbarState.Normal, 0.5), cleaning);
        Assert.Empty(jobs.Running);
        Assert.Equal(TaskbarState.Error, jobs.TaskbarState);
    }

    [Fact(Timeout = 10_000)]
    public async Task Home_can_tell_what_a_scan_found_and_then_what_the_clean_freed()
    {
        var page = new CleanupPageViewModel(() => _client);
        var before = (page.BytesToClean, page.BytesFreed);

        await page.ScanAsync().WaitAsync(TestContext.Current.CancellationToken);
        var scanned = (page.BytesToClean, page.BytesFreed);
        await page.CleanAsync().WaitAsync(TestContext.Current.CancellationToken);

        Assert.Equal((null, null), before);
        Assert.NotNull(scanned.BytesToClean);
        Assert.Null(scanned.BytesFreed);
        Assert.Null(page.BytesToClean);
        Assert.NotNull(page.BytesFreed);
    }
}
