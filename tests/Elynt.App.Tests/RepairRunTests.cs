using System.IO.Pipes;
using Elynt.App.ViewModels;
using Elynt.Core.Ipc;
using Elynt.Core.Repair;
using Elynt.Core.Tests;
using Elynt.Core.Tweaks;

namespace Elynt.App.Tests;

/// <summary>
/// A repair tool run on the screenshot tour's made-up PC, served over a real pipe as the app sees it, and caught part-way
/// as the tour shows it.
/// </summary>
public sealed class RepairRunTests : IAsyncLifetime
{
    private readonly string _pipeName = $"elynt-test-{Guid.NewGuid():N}";
    private readonly DirectoryInfo _scratch = Directory.CreateTempSubdirectory("elynt-repair-run-");
    private readonly CancellationTokenSource _stop = new();
    private readonly FakeRepairSystem _pc = new();
    private Task _server = Task.CompletedTask;
    private EnginePipeClient _client = null!;

    public async ValueTask InitializeAsync()
    {
        var engine = SamplePc.NewEngine(_scratch.FullName, _pc);
        var server = new EnginePipeServer(
            () => new NamedPipeServerStream(_pipeName, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte, PipeOptions.Asynchronous),
            _ => engine,
            new FakeAdministratorCheck());
        _server = server.RunAsync(_stop.Token);
        _client = await EnginePipeClient.ConnectAsync(_pipeName, cancellation: TestContext.Current.CancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        _pc.Release();
        await _client.DisposeAsync();
        await _stop.CancelAsync();
        await _server;
        _scratch.Delete(recursive: true);
    }

    [Fact(Timeout = 10_000)]
    public async Task A_repair_caught_part_way_keeps_its_dot_and_taskbar_bar_while_the_user_is_elsewhere_until_it_ends()
    {
        var cancellation = TestContext.Current.CancellationToken;
        // DISM runs at once; SFC gets half way and waits.
        _pc.Hold("sfc.exe", "Verification 50% complete.");
        var jobs = new LongJobs { Watching = Sections.Gaming };
        var view = (await _client.ListRepairToolsAsync(cancellation)).Single(t => t.Id == RepairToolIds.SystemFiles);
        var tool = new RepairToolItemViewModel(view, jobs);

        tool.Start();
        var running = _client.RunRepairAsync(view.Id, confirmed: false, new InOrder(tool.Report), cancellation);
        while (jobs.TaskbarState != TaskbarState.Normal)
            await Task.Delay(10, cancellation);
        var partWay = (jobs.Running[Sections.Repair], jobs.TaskbarValue, tool.StepText, tool.Percent);
        _pc.Release();
        tool.Finish(await running);

        // One step of two done, and half the second.
        Assert.Equal(("Repair Windows system files: step 2 of 2", 0.75, "Step 2 of 2: SFC system file check", 50.0), partWay);
        Assert.True(tool.Result!.Succeeded, tool.Result.Summary);
        Assert.Equal((0, TaskbarState.None), (jobs.Running.Count, jobs.TaskbarState));
    }

    /// <summary>Hears each step as the pipe delivers it, in order, as the window's thread would.</summary>
    private sealed class InOrder(Action<RepairProgress> report) : IProgress<RepairProgress>
    {
        public void Report(RepairProgress value) => report(value);
    }
}
