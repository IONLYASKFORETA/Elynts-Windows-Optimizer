using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Text.Json;
using Elynt.Core.Apps;
using Elynt.Core.Bios;
using Elynt.Core.Checks;
using Elynt.Core.Cleanup;
using Elynt.Core.Connection;
using Elynt.Core.Drivers;
using Elynt.Core.Games;
using Elynt.Core.Profiles;
using Elynt.Core.Ipc;
using Elynt.Core.LowLevel;
using Elynt.Core.Measuring;
using Elynt.Core.Sensors;
using Elynt.Core.Tuning.Cpu;
using Elynt.Core.Startup;
using Elynt.Core.Repair;
using Elynt.Core.Search;
using Elynt.Core.Services;
using Elynt.Core.Tuning;
using Elynt.Core.Tweaks;
using Elynt.Core.UpdateControl;

namespace Elynt.Core.Tests;

/// <summary>
/// Runs the pipe contract tests on their own, after the rest. Each connection waits for the test server to listen
/// again, which takes a free thread; on a small CI machine the other tests' work kept them all busy past the wait.
/// </summary>
[CollectionDefinition(nameof(PipeContractTests), DisableParallelization = true)]
public sealed class PipeContractTestsRunAlone;

/// <summary>The UI's client and the service's host carry every Engine command unchanged.</summary>
[Collection(nameof(PipeContractTests))]
public sealed class PipeContractTests : IAsyncLifetime
{
    private readonly string _pipeName = $"elynt-test-{Guid.NewGuid():N}";
    private readonly StubEngine _engine = new();
    private readonly FakeAdministratorCheck _administrators = new();
    private int _enginesBuilt;
    // The service's end of each connection that sent a command, in the order they did.
    private readonly ConcurrentQueue<NamedPipeServerStream> _served = new();
    private readonly CancellationTokenSource _stop = new();
    private Task _server = Task.CompletedTask;
    private EnginePipeClient _client = null!;

    public async ValueTask InitializeAsync()
    {
        var server = new EnginePipeServer(
            () => new NamedPipeServerStream(_pipeName, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte, PipeOptions.Asynchronous),
            pipe =>
            {
                Interlocked.Increment(ref _enginesBuilt);
                _served.Enqueue(pipe);
                return _engine;
            },
            _administrators);
        _server = server.RunAsync(_stop.Token);
        _client = await EnginePipeClient.ConnectAsync(_pipeName, cancellation: TestContext.Current.CancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        // A test that failed while holding a long job or a live readout mustn't leave the server waiting on it.
        _engine.HoldLongJob?.TrySetResult();
        _engine.HoldLive?.TrySetResult();
        _engine.KeepReporting = false;
        await _client.DisposeAsync();
        await _stop.CancelAsync();
        await _server;
    }

    [Fact(Timeout = 10_000)]
    public async Task ListTweaks_arrives_unchanged()
    {
        var tweaks = await _client.ListTweaksAsync(TestContext.Current.CancellationToken);

        AssertSameJson(_engine.ListTweaks(), tweaks);
    }

    [Fact(Timeout = 10_000)]
    public async Task ListApps_arrives_unchanged()
    {
        var apps = await _client.ListAppsAsync(TestContext.Current.CancellationToken);

        AssertSameJson(_engine.ListApps(), apps);
    }

    [Fact(Timeout = 10_000)]
    public async Task InstallApps_streams_progress_while_it_runs_then_the_report()
    {
        var seen = new List<InstallProgress>();
        var firstSeen = new TaskCompletionSource();
        _engine.WaitBetweenProgress = firstSeen.Task;

        var report = await _client.InstallAppsAsync(
            ["Valve.Steam"], allRuntimes: true,
            new SyncProgress(p => { seen.Add(p); firstSeen.TrySetResult(); }),
            TestContext.Current.CancellationToken);

        Assert.Equal("InstallApps Valve.Steam runtimes=True", _engine.LastCall);
        AssertSameJson(StubEngine.InstallSteps, seen);
        AssertSameJson(StubEngine.Report, report);
    }

    [Fact(Timeout = 10_000)]
    public async Task InstallApps_carries_the_not_reviewed_acceptance()
    {
        await _client.InstallAppsAsync(["Some.Tool"], allRuntimes: false, allowNotReviewed: true, cancellation: TestContext.Current.CancellationToken);

        Assert.Equal("InstallApps Some.Tool runtimes=False notReviewed=True", _engine.LastCall);
    }

    [Fact(Timeout = 10_000)]
    public async Task SearchApps_arrives_unchanged()
    {
        var search = await _client.SearchAppsAsync("steam", TestContext.Current.CancellationToken);

        Assert.Equal("SearchApps steam", _engine.LastCall);
        AssertSameJson(_engine.SearchApps("steam"), search);
    }

    [Fact(Timeout = 10_000)]
    public async Task ListInstalledApps_arrives_unchanged()
    {
        var installed = await _client.ListInstalledAppsAsync(TestContext.Current.CancellationToken);

        AssertSameJson(_engine.ListInstalledApps(), installed);
        Assert.True(installed.Apps[0].CanUpdate);
    }

    [Fact(Timeout = 10_000)]
    public async Task Updates_and_uninstalls_stream_progress_then_the_report()
    {
        var seen = new List<InstallProgress>();
        var progress = new SyncProgress(seen.Add);

        var update = await _client.UpdateAppsAsync(["Valve.Steam"], progress, TestContext.Current.CancellationToken);
        Assert.Equal("UpdateApps Valve.Steam", _engine.LastCall);
        var all = await _client.UpdateAllAppsAsync(progress, TestContext.Current.CancellationToken);
        Assert.Equal("UpdateAllApps", _engine.LastCall);
        var uninstall = await _client.UninstallAppsAsync(["Valve.Steam"], confirmed: true, progress, TestContext.Current.CancellationToken);
        Assert.Equal("UninstallApps Valve.Steam True", _engine.LastCall);

        AssertSameJson(StubEngine.InstallSteps.Concat(StubEngine.InstallSteps).Concat(StubEngine.InstallSteps).ToList(), seen);
        AssertSameJson(StubEngine.Report, update);
        AssertSameJson(StubEngine.Report, all);
        AssertSameJson(StubEngine.Report, uninstall);
    }

    [Fact]
    public void Updates_and_uninstalls_run_alone_like_installs()
    {
        Assert.True(EngineProtocol.IsExclusive(new UpdateAppsRequest(["a"])));
        Assert.True(EngineProtocol.IsExclusive(new UpdateAllAppsRequest()));
        Assert.True(EngineProtocol.IsExclusive(new UninstallAppsRequest(["a"])));
        Assert.False(EngineProtocol.IsExclusive(new SearchAppsRequest("a")));
    }

    [Fact(Timeout = 10_000)]
    public async Task Apply_arrives_unchanged()
    {
        var result = await _client.ApplyAsync("some.tweak", cancellation: TestContext.Current.CancellationToken);

        Assert.Equal("Apply some.tweak", _engine.LastCall);
        AssertSameJson(_engine.Apply("some.tweak"), result);
    }

    [Fact(Timeout = 10_000)]
    public async Task Apply_carries_the_destructive_confirmation_and_advanced_mode()
    {
        await _client.ApplyAsync("some.tweak", new ApplyOptions(ConfirmDestructive: true, Advanced: true), TestContext.Current.CancellationToken);

        Assert.Equal(new ApplyOptions(ConfirmDestructive: true, Advanced: true), _engine.LastOptions);
    }

    [Fact(Timeout = 10_000)]
    public async Task UndoTweak_arrives_unchanged()
    {
        var result = await _client.UndoTweakAsync("some.tweak", TestContext.Current.CancellationToken);

        Assert.Equal("UndoTweak some.tweak", _engine.LastCall);
        AssertSameJson(_engine.UndoTweak("some.tweak"), result);
    }

    [Fact]
    public void UndoTweak_keeps_the_command_name_earlier_builds_send()
    {
        var line = EngineProtocol.Serialize<EngineRequest>(new UndoTweakRequest("some.tweak"));

        Assert.Contains("\"command\":\"revert\"", line);
        Assert.Equal(new UndoTweakRequest("some.tweak"), EngineProtocol.Deserialize<EngineRequest>(line));
    }

    [Fact(Timeout = 10_000)]
    public async Task ListServices_arrives_unchanged()
    {
        var services = await _client.ListServicesAsync(TestContext.Current.CancellationToken);

        AssertSameJson(_engine.ListServices(), services);
    }

    [Fact(Timeout = 10_000)]
    public async Task SetServiceStart_arrives_unchanged_with_advanced_mode()
    {
        var result = await _client.SetServiceStartAsync("Spooler", ServiceStart.Disabled, new ApplyOptions(Advanced: true), TestContext.Current.CancellationToken);

        Assert.Equal("SetServiceStart Spooler Disabled", _engine.LastCall);
        Assert.Equal(new ApplyOptions(Advanced: true), _engine.LastOptions);
        AssertSameJson(_engine.SetServiceStart("Spooler", ServiceStart.Disabled), result);
    }

    [Fact(Timeout = 10_000)]
    public async Task UndoServiceChange_arrives_unchanged()
    {
        var result = await _client.UndoServiceChangeAsync("Spooler", TestContext.Current.CancellationToken);

        Assert.Equal("UndoServiceChange Spooler", _engine.LastCall);
        AssertSameJson(_engine.UndoServiceChange("Spooler"), result);
    }

    [Fact(Timeout = 10_000)]
    public async Task ListHistory_arrives_unchanged()
    {
        var history = await _client.ListHistoryAsync(TestContext.Current.CancellationToken);

        AssertSameJson(_engine.ListHistory(), history);
    }

    [Fact(Timeout = 10_000)]
    public async Task UndoChange_arrives_unchanged()
    {
        var result = await _client.UndoChangeAsync(StubEngine.Change, TestContext.Current.CancellationToken);

        Assert.Equal($"UndoChange {StubEngine.Change}", _engine.LastCall);
        AssertSameJson(_engine.UndoChange(StubEngine.Change), result);
    }

    [Fact(Timeout = 10_000)]
    public async Task RestoreEverything_arrives_unchanged()
    {
        var result = await _client.RestoreEverythingAsync(TestContext.Current.CancellationToken);

        Assert.Equal("RestoreEverything", _engine.LastCall);
        AssertSameJson(_engine.RestoreEverything(), result);
    }

    [Fact(Timeout = 10_000)]
    public async Task ListRepairTools_arrives_unchanged()
    {
        var tools = await _client.ListRepairToolsAsync(TestContext.Current.CancellationToken);

        AssertSameJson(_engine.ListRepairTools(), tools);
    }

    [Fact(Timeout = 10_000)]
    public async Task RunRepair_streams_every_progress_line_then_the_result_unchanged()
    {
        var progress = new List<RepairProgress>();

        var result = await _client.RunRepairAsync("some.repair", confirmed: true, new Collect(progress), TestContext.Current.CancellationToken);

        Assert.Equal("RunRepair some.repair True", _engine.LastCall);
        AssertSameJson(StubEngine.RepairSteps, progress);
        AssertSameJson(StubEngine.Repaired, result);
    }

    [Fact(Timeout = 10_000)]
    public async Task Other_commands_still_answer_while_a_repair_runs()
    {
        _engine.HoldLongJob = new TaskCompletionSource();
        await using var second = await EnginePipeClient.ConnectAsync(_pipeName, cancellation: TestContext.Current.CancellationToken);
        var repair = _client.RunRepairAsync("some.repair", confirmed: false, null, TestContext.Current.CancellationToken);

        var tweaks = await second.ListTweaksAsync(TestContext.Current.CancellationToken);

        Assert.Single(tweaks);
        Assert.False(repair.IsCompleted);
        _engine.HoldLongJob.SetResult();
        Assert.True((await repair).Succeeded);
    }

    [Fact(Timeout = 10_000)]
    public async Task An_install_waits_for_a_running_repair_while_tweak_commands_still_answer()
    {
        _engine.HoldLongJob = new TaskCompletionSource();
        await using var installer = await EnginePipeClient.ConnectAsync(_pipeName, cancellation: TestContext.Current.CancellationToken);
        await using var switches = await EnginePipeClient.ConnectAsync(_pipeName, cancellation: TestContext.Current.CancellationToken);
        var repair = _client.RunRepairAsync("some.repair", confirmed: false, null, TestContext.Current.CancellationToken);
        await _engine.LongJobStarted.Task.WaitAsync(TestContext.Current.CancellationToken);

        var install = installer.InstallAppsAsync(["Valve.Steam"], allRuntimes: false, null, TestContext.Current.CancellationToken);
        var tweaks = await switches.ListTweaksAsync(TestContext.Current.CancellationToken);

        Assert.Single(tweaks);
        Assert.False(install.IsCompleted);
        Assert.Equal("RunRepair some.repair False", _engine.LastCall);
        _engine.HoldLongJob.SetResult();
        Assert.True((await repair).Succeeded);
        Assert.True((await install).Succeeded);
    }

    /// <summary>The long jobs the window used to send on its one connection, making every other click wait (the 2026-10-30 bug).</summary>
    public static TheoryData<string> LongJobs =>
    [
        "driver install", "CPU stress test", "PawnIO install", "PawnIO uninstall", "driver clean", "driver restore",
        "Check my connection", "bufferbloat test", "driver latency test", "spot test run",
    ];

    private static Task StartLongJob(EnginePipeClient client, string job, CancellationToken cancellation) => job switch
    {
        "driver install" => client.InstallDriverAsync(new DriverRequest(@"PCI\VEN_10DE&DEV_2786"), null, cancellation),
        "CPU stress test" => client.RunCpuStressTestAsync(cancellation),
        "PawnIO install" => client.InstallPawnIoAsync(acceptFaceitWarning: true, cancellation),
        "PawnIO uninstall" => client.UninstallPawnIoAsync(cancellation),
        "driver clean" => client.CleanDriversAsync(new DriverCleanRequest(GpuVendor.Nvidia, DriverCleanMethod.Pnputil, Confirmed: false), cancellation),
        "driver restore" => client.RestoreDriversAsync("20261016-120000-Nvidia", cancellation),
        "Check my connection" => client.RunConnectionTestAsync(null, cancellation),
        "bufferbloat test" => client.RunBufferbloatTestAsync(null, cancellation),
        "driver latency test" => client.RunDriverLatencyTestAsync(null, cancellation),
        "spot test run" => client.RunSpotTestAsync(null, cancellation),
        _ => throw new ArgumentOutOfRangeException(nameof(job), job, null),
    };

    [Theory(Timeout = 10_000)]
    [MemberData(nameof(LongJobs))]
    public async Task A_command_from_the_window_answers_while_a_long_job_runs(string job)
    {
        var cancellation = TestContext.Current.CancellationToken;
        _engine.HoldLongJob = new TaskCompletionSource();
        var running = StartLongJob(_client, job, cancellation);
        await _engine.LongJobStarted.Task.WaitAsync(cancellation);

        // The same client the long job went through: a wait here runs into the test's timeout.
        var tweaks = await _client.ListTweaksAsync(cancellation);

        Assert.Single(tweaks);
        Assert.False(running.IsCompleted);
        _engine.HoldLongJob.SetResult();
        await running;
    }

    [Fact(Timeout = 10_000)]
    public async Task A_long_job_that_loses_its_connection_part_way_says_the_app_cant_tell_whether_anything_was_changed()
    {
        var cancellation = TestContext.Current.CancellationToken;
        Assert.Single(await _client.ListTweaksAsync(cancellation));
        _engine.HoldLongJob = new TaskCompletionSource();
        var install = _client.InstallDriverAsync(new DriverRequest(@"PCI\VEN_10DE&DEV_2786"), null, cancellation);
        await _engine.LongJobStarted.Task.WaitAsync(cancellation);

        // The service's end of the install's connection goes, as when the service stops in the middle.
        await _served.Last().DisposeAsync();

        var lost = await Assert.ThrowsAsync<ServiceConnectionLostException>(() => install);
        Assert.True(lost.MayHaveChanged);
        Assert.Equal(
            "The connection to the service was lost part-way through, so the app can't tell whether anything was changed. " +
            "Close the app and open it again to see where things stand.",
            lost.Message);
    }

    [Fact(Timeout = 10_000)]
    public async Task The_next_long_job_after_a_lost_connection_runs_on_a_new_one()
    {
        var cancellation = TestContext.Current.CancellationToken;
        _engine.HoldLongJob = new TaskCompletionSource();
        var clean = _client.CleanDriversAsync(new DriverCleanRequest(GpuVendor.Amd, DriverCleanMethod.Pnputil, Confirmed: false), cancellation);
        await _engine.LongJobStarted.Task.WaitAsync(cancellation);
        await _served.Last().DisposeAsync();
        await Assert.ThrowsAsync<ServiceConnectionLostException>(() => clean);
        _engine.HoldLongJob.SetResult();

        var restored = await _client.RestoreDriversAsync("20261016-120000-Nvidia", cancellation);

        Assert.True(restored.Succeeded);
        Assert.Equal("20261016-120000-Nvidia", _engine.LastRestoredBackup);
    }

    [Fact(Timeout = 10_000)]
    public async Task A_long_job_that_cant_reach_the_service_says_nothing_was_changed()
    {
        var cancellation = TestContext.Current.CancellationToken;
        // A short wait, so the long job gives up quickly once the service has gone. Opening the first connection may
        // take longer than that on a busy machine, while the service gets round to listening again, so it is retried.
        EnginePipeClient? connected = null;
        while (connected is null)
        {
            try
            {
                connected = await EnginePipeClient.ConnectAsync(_pipeName, TimeSpan.FromMilliseconds(500), cancellation);
            }
            catch (TimeoutException)
            {
            }
        }
        await using var window = connected;
        await _stop.CancelAsync();
        await _server;

        var unreached = await Assert.ThrowsAsync<ServiceConnectionLostException>(() => window.RunCpuStressTestAsync(cancellation));

        Assert.False(unreached.MayHaveChanged);
        Assert.Equal("Couldn't reach the service, so nothing was changed. Close the app and open it again, then try once more.", unreached.Message);
        Assert.Null(_engine.LastCall);
    }

    [Fact(Timeout = 10_000)]
    public async Task A_command_sent_after_the_service_closed_the_connection_says_nothing_was_changed()
    {
        var cancellation = TestContext.Current.CancellationToken;
        Assert.Single(await _client.ListTweaksAsync(cancellation));
        await _served.Last().DisposeAsync();

        var unreached = await Assert.ThrowsAsync<ServiceConnectionLostException>(() => _client.ApplyAsync("some.tweak", cancellation: cancellation));

        Assert.False(unreached.MayHaveChanged);
        Assert.Null(_engine.LastCall);
    }

    [Fact(Timeout = 10_000)]
    public async Task Closing_the_window_while_a_command_is_still_being_sent_lets_go_without_an_error()
    {
        var cancellation = TestContext.Current.CancellationToken;
        // A service end that never reads, so a big enough command can't finish being written.
        var pipeName = $"elynt-test-{Guid.NewGuid():N}";
        await using var deaf = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        var accepted = deaf.WaitForConnectionAsync(cancellation);
        var window = await EnginePipeClient.ConnectAsync(pipeName, cancellation: cancellation);
        await accepted;
        var sending = window.SaveProfileAsync(new GameProfile(new string('x', 16 * 1024 * 1024)), cancellation);
        await Task.Delay(200, cancellation);
        Assert.False(sending.IsCompleted);

        await window.DisposeAsync();

        await Assert.ThrowsAsync<ServiceConnectionLostException>(() => sending);
    }

    [Theory(Timeout = 10_000)]
    [InlineData(2048)] // less than one read: the empty reply alone is over 1 KB now
    [InlineData(4096)]
    [InlineData(5000)]
    public async Task A_whole_reply_is_answered_whatever_its_length_without_waiting_for_more(int bytes)
    {
        var cancellation = TestContext.Current.CancellationToken;
        var pipeName = $"elynt-test-{Guid.NewGuid():N}";
        await using var service = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        var accepted = service.WaitForConnectionAsync(cancellation);
        await using var window = await EnginePipeClient.ConnectAsync(pipeName, cancellation: cancellation);
        await accepted;
        var asking = window.ListTweaksAsync(cancellation);
        using (var reader = new StreamReader(service, leaveOpen: true))
            await reader.ReadLineAsync(cancellation);

        // One reply that fills the window's read exactly, and then the service waits for the next command.
        var reply = EngineProtocol.Serialize(new EngineResponse(Tweaks: []));
        await service.WriteAsync(System.Text.Encoding.UTF8.GetBytes(reply + new string(' ', bytes - reply.Length - 2) + "\r\n"), cancellation);
        await service.FlushAsync(cancellation);

        Assert.Empty(await asking);
    }

    [Fact(Timeout = 10_000)]
    public async Task A_reply_cut_off_by_the_service_going_says_the_connection_was_lost_part_way()
    {
        var cancellation = TestContext.Current.CancellationToken;
        var pipeName = $"elynt-test-{Guid.NewGuid():N}";
        var service = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        var accepted = service.WaitForConnectionAsync(cancellation);
        await using var window = await EnginePipeClient.ConnectAsync(pipeName, cancellation: cancellation);
        await accepted;
        var asking = window.ListTweaksAsync(cancellation);
        using (var reader = new StreamReader(service, leaveOpen: true))
            await reader.ReadLineAsync(cancellation);

        // The service stops while writing its reply: the window gets the start of a line, then the end of the pipe.
        await service.WriteAsync("{\"tweaks\":[{\"id\":\"gaming.game-mode-on\",\"name\":\"Keep Game"u8.ToArray(), cancellation);
        await service.FlushAsync(cancellation);
        await service.DisposeAsync();

        var lost = await Assert.ThrowsAsync<ServiceConnectionLostException>(() => asking);
        Assert.True(lost.MayHaveChanged);
    }

    [Fact(Timeout = 10_000)]
    public async Task Closing_the_window_while_a_long_job_runs_lets_go_and_the_job_says_the_connection_was_lost()
    {
        var cancellation = TestContext.Current.CancellationToken;
        await using var window = await EnginePipeClient.ConnectAsync(_pipeName, cancellation: cancellation);
        _engine.HoldLongJob = new TaskCompletionSource();
        var install = window.InstallDriverAsync(new DriverRequest(@"PCI\VEN_10DE&DEV_2786"), null, cancellation);
        await _engine.LongJobStarted.Task.WaitAsync(cancellation);

        await window.DisposeAsync();

        await Assert.ThrowsAsync<ServiceConnectionLostException>(() => install);
        _engine.HoldLongJob.SetResult();
    }

    [Fact]
    public void Progress_from_every_command_travels_in_the_one_event_envelope()
    {
        EngineEvent[] events =
        [
            new InstallProgressEvent(StubEngine.InstallSteps[0]), new RepairProgressEvent(StubEngine.RepairSteps[1]),
            new TestProgressEvent(StubEngine.TestSteps[1]),
        ];

        var lines = events.Select(e => EngineProtocol.Serialize(new EngineResponse(Event: e))).ToList();
        var back = lines.Select(EngineProtocol.Deserialize<EngineResponse>).ToList();

        Assert.All(back, r => Assert.True(r.IsEvent));
        Assert.Contains("\"event\":\"installProgress\"", lines[0]);
        Assert.Contains("\"event\":\"repairProgress\"", lines[1]);
        AssertSameJson(StubEngine.InstallSteps[0], Assert.IsType<InstallProgressEvent>(back[0].Event).Progress);
        AssertSameJson(StubEngine.RepairSteps[1], Assert.IsType<RepairProgressEvent>(back[1].Event).Progress);
        Assert.Contains("\"event\":\"testProgress\"", lines[2]);
        AssertSameJson(StubEngine.TestSteps[1], Assert.IsType<TestProgressEvent>(back[2].Event).Progress);
        Assert.False(EngineProtocol.Deserialize<EngineResponse>(EngineProtocol.Serialize(new EngineResponse(Install: StubEngine.Report))).IsEvent);
    }

    private sealed class Collect(List<RepairProgress> into) : IProgress<RepairProgress>
    {
        public void Report(RepairProgress value) => into.Add(value);
    }

    private sealed class CollectTests(List<TestProgress> into) : IProgress<TestProgress>
    {
        public void Report(TestProgress value) => into.Add(value);
    }

    [Fact(Timeout = 10_000)]
    public async Task ScanCleanup_streams_each_category_then_the_scan_unchanged()
    {
        var progress = new List<CleanupProgress>();

        var scan = await _client.ScanCleanupAsync(new CollectCleanup(progress), TestContext.Current.CancellationToken);

        AssertSameJson(StubEngine.CleanupSteps, progress);
        AssertSameJson(StubEngine.Scan, scan);
    }

    [Fact(Timeout = 10_000)]
    public async Task Clean_carries_the_ticked_categories_and_the_destructive_confirmation()
    {
        var progress = new List<CleanupProgress>();

        var report = await _client.CleanAsync(["cleanup.temp", "cleanup.recycle-bin"], confirmDestructive: true, new CollectCleanup(progress),
            TestContext.Current.CancellationToken);

        Assert.Equal("Clean cleanup.temp,cleanup.recycle-bin True", _engine.LastCall);
        AssertSameJson(StubEngine.CleanupSteps, progress);
        AssertSameJson(StubEngine.Cleaned, report);
    }

    [Fact(Timeout = 10_000)]
    public async Task Weekly_cleaning_schedule_arrives_unchanged()
    {
        var set = await _client.SetWeeklyCleanupAsync(true, TestContext.Current.CancellationToken);

        Assert.Equal("SetWeeklyCleanup True", _engine.LastCall);
        AssertSameJson(_engine.GetCleanupSchedule(), set);
        AssertSameJson(_engine.GetCleanupSchedule(), await _client.GetCleanupScheduleAsync(TestContext.Current.CancellationToken));
    }

    [Fact(Timeout = 10_000)]
    public async Task Drift_commands_arrive_unchanged()
    {
        var token = TestContext.Current.CancellationToken;

        AssertSameJson(StubEngine.DriftFound, await _client.CheckDriftAsync(token));

        var reapplied = await _client.ReapplyDriftAsync(["debloat.remove-copilot"], confirmDestructive: true, token);
        Assert.Equal("ReapplyDrift debloat.remove-copilot True", _engine.LastCall);
        AssertSameJson(StubEngine.Reapplied, reapplied);

        await _client.ReapplyDriftAsync(null, cancellation: token);
        Assert.Equal("ReapplyDrift <all> False", _engine.LastCall);

        Assert.True((await _client.SetAutoReapplyAsync(true, token)).AutoReapply);
        Assert.True((await _client.GetDriftSettingsAsync(token)).AutoReapply);
        Assert.Equal(StubEngine.DriverChanges, await _client.DriverSettingsChangesAsync(token));
    }

    [Fact(Timeout = 10_000)]
    public async Task Other_commands_still_answer_while_a_clean_runs()
    {
        _engine.HoldLongJob = new TaskCompletionSource();

        var clean = _client.CleanAsync(["cleanup.temp"], false, null, TestContext.Current.CancellationToken);
        await _engine.LongJobStarted.Task.WaitAsync(TestContext.Current.CancellationToken);
        await using var second = await EnginePipeClient.ConnectAsync(_pipeName, cancellation: TestContext.Current.CancellationToken);
        Assert.Single(await second.ListTweaksAsync(TestContext.Current.CancellationToken));

        _engine.HoldLongJob.SetResult();
        await clean;
    }

    private sealed class CollectCleanup(List<CleanupProgress> into) : IProgress<CleanupProgress>
    {
        public void Report(CleanupProgress value) => into.Add(value);
    }

    [Fact(Timeout = 10_000)]
    public async Task Choose_arrives_unchanged_for_an_option_and_for_the_default()
    {
        var ct = TestContext.Current.CancellationToken;
        var options = new ApplyOptions(ConfirmWarning: true);

        var chosen = await _client.ChooseAsync("gaming.power-plan", "gaming.ultimate-performance-plan", options, ct);
        Assert.Equal("Choose gaming.power-plan gaming.ultimate-performance-plan", _engine.LastCall);
        Assert.Equal(options, _engine.LastOptions);
        AssertSameJson(_engine.Choose("gaming.power-plan", "gaming.ultimate-performance-plan"), chosen);

        await _client.ChooseAsync("gaming.power-plan", null, cancellation: ct);
        Assert.Equal("Choose gaming.power-plan default", _engine.LastCall);
    }

    [Fact(Timeout = 10_000)]
    public async Task GetBiosReport_arrives_unchanged()
    {
        var report = await _client.GetBiosReportAsync(TestContext.Current.CancellationToken);

        AssertSameJson(_engine.GetBiosReport(), report);
    }

    [Fact(Timeout = 10_000)]
    public async Task ListAdvice_arrives_unchanged()
    {
        var advice = await _client.ListAdviceAsync(TestContext.Current.CancellationToken);

        AssertSameJson(_engine.ListAdvice(), advice);
    }

    [Fact(Timeout = 10_000)]
    public async Task GetPcOverview_arrives_unchanged()
    {
        var overview = await _client.GetPcOverviewAsync(TestContext.Current.CancellationToken);

        AssertSameJson(_engine.GetPcOverview(), overview);
    }

    [Fact(Timeout = 10_000)]
    public async Task Search_arrives_unchanged()
    {
        var results = await _client.SearchAsync("steam", TestContext.Current.CancellationToken);

        Assert.Equal("Search steam", _engine.LastCall);
        AssertSameJson(_engine.Search("steam"), results);
    }

    [Fact(Timeout = 10_000)]
    public async Task ListResults_arrives_unchanged()
    {
        var results = await _client.ListResultsAsync(TestContext.Current.CancellationToken);

        Assert.Equal("ListResults", _engine.LastCall);
        AssertSameJson(_engine.ListResults(), results);
        Assert.Equal(Verdict.Better, results.Games[0].Newest?.Verdict);
        Assert.Equal(ConnectionProblem.RouteOrServer, results.Games[1].Latest?.Connection?.Problem);
    }

    [Fact(Timeout = 10_000)]
    public async Task GetGameReport_carries_the_game_and_arrives_unchanged()
    {
        var report = await _client.GetGameReportAsync(@"C:\Riot Games\VALORANT\live\VALORANT.exe", TestContext.Current.CancellationToken);

        Assert.Equal(@"GetGameReport C:\Riot Games\VALORANT\live\VALORANT.exe", _engine.LastCall);
        AssertSameJson(_engine.GetGameReport(@"C:\Riot Games\VALORANT\live\VALORANT.exe"), report);
        Assert.Equal((Verdict.Better, 2, "Game update to 2.31.0.0"), (report.Newest?.Verdict, report.Comparisons.Count, report.StartedAgain?.What));
    }

    [Fact(Timeout = 10_000)]
    public async Task GetThisPcReport_arrives_unchanged()
    {
        var report = await _client.GetThisPcReportAsync(TestContext.Current.CancellationToken);

        Assert.Equal("GetThisPcReport", _engine.LastCall);
        AssertSameJson(_engine.GetThisPcReport(), report);
        Assert.Equal((Verdict.Better, PcMeasure.BootTime, 33.0),
            (report.BootTime.Newest?.Verdict, report.BootTime.Newest?.Ranges[0].Measure, report.BootTime.Newest?.Ranges[0].Range.After));
        Assert.Equal(("Game update to 2.31.0.0", 2, 2), (report.BackgroundLoad.StartedAgain?.What, report.BackgroundLoad.Comparisons[0].More, report.FastStartups));
    }

    [Fact(Timeout = 10_000)]
    public async Task ListResultsByChange_arrives_unchanged()
    {
        var changes = await _client.ListResultsByChangeAsync(TestContext.Current.CancellationToken);

        Assert.Equal("ListResultsByChange", _engine.LastCall);
        AssertSameJson(_engine.ListResultsByChange(), changes);
        var change = Assert.Single(changes);
        Assert.Equal((StubEngine.Change, true), (change.ChangeId, change.CanUndo));
        Assert.Equal((Verdict.Better, 1, "Game update to 2.31.0.0"),
            (change.Games[0].Comparison.Verdict, change.Games[0].OtherChanges, change.Games[1].StartedAgain?.What));
    }

    [Fact(Timeout = 10_000)]
    public async Task SetMeasuring_carries_one_game_or_every_game_and_the_switch()
    {
        var ct = TestContext.Current.CancellationToken;

        var result = await _client.SetMeasuringAsync(@"C:\Riot Games\VALORANT\live\VALORANT.exe", on: false, ct);
        Assert.Equal(@"SetMeasuring C:\Riot Games\VALORANT\live\VALORANT.exe False", _engine.LastCall);
        AssertSameJson(_engine.SetMeasuring("x", false), result);

        await _client.SetMeasuringAsync(null, on: true, ct);
        Assert.Equal("SetMeasuring every game True", _engine.LastCall);
    }

    [Fact(Timeout = 10_000)]
    public async Task ClearSessions_carries_the_game_and_arrives_unchanged()
    {
        var result = await _client.ClearSessionsAsync(@"C:\Riot Games\VALORANT\live\VALORANT.exe", TestContext.Current.CancellationToken);

        Assert.Equal(@"ClearSessions C:\Riot Games\VALORANT\live\VALORANT.exe", _engine.LastCall);
        AssertSameJson(_engine.ClearSessions("x"), result);
    }

    [Fact(Timeout = 10_000)]
    public async Task ListSpotTestChanges_carries_the_game_and_arrives_unchanged()
    {
        var changes = await _client.ListSpotTestChangesAsync(@"C:\Riot Games\VALORANT\live\VALORANT.exe", TestContext.Current.CancellationToken);

        Assert.Equal(@"ListSpotTestChanges C:\Riot Games\VALORANT\live\VALORANT.exe", _engine.LastCall);
        AssertSameJson(_engine.ListSpotTestChanges("x"), changes);
        Assert.Equal([false, true], changes.Select(c => c.NeedsRestart));
    }

    [Fact(Timeout = 10_000)]
    public async Task The_spot_test_commands_carry_the_game_change_and_run_and_arrive_unchanged()
    {
        var ct = TestContext.Current.CancellationToken;

        var started = await _client.StartSpotTestAsync(@"C:\Riot Games\VALORANT\live\VALORANT.exe", "gaming.game-mode-on", ct);
        Assert.Equal(@"StartSpotTest C:\Riot Games\VALORANT\live\VALORANT.exe gaming.game-mode-on", _engine.LastCall);
        AssertSameJson(StubEngine.SpotTested, started);
        Assert.Equal((Verdict.Better, true, 6), (started.Test!.Result!.Verdict, started.Test.Runs[5].Flagged, started.Test.Again));

        await _client.RunSpotTestAgainAsync(@"C:\Riot Games\VALORANT\live\VALORANT.exe", 6, ct);
        Assert.Equal(@"RunSpotTestAgain C:\Riot Games\VALORANT\live\VALORANT.exe 6", _engine.LastCall);

        AssertSameJson(StubEngine.SpotTested, await _client.EndSpotTestAsync(ct));
        Assert.Equal("EndSpotTest", _engine.LastCall);
    }

    [Fact(Timeout = 10_000)]
    public async Task A_spot_test_run_tells_its_start_and_end_then_its_result_unchanged()
    {
        var told = new List<SpotRunProgress>();

        var result = await _client.RunSpotTestAsync(new SyncCollect<SpotRunProgress>(told), TestContext.Current.CancellationToken);

        Assert.Equal("RunSpotTest", _engine.LastCall);
        Assert.Equal([new SpotRunProgress(3, 7, SpotSide.On, false, Ended: false), new SpotRunProgress(3, 7, SpotSide.On, false, Ended: true)], told);
        AssertSameJson(StubEngine.SpotTested, result);
    }

    [Fact]
    public void Only_a_spot_test_run_goes_in_the_long_running_lane()
    {
        Assert.True(EngineProtocol.IsLongRunning(new RunSpotTestRequest()));
        Assert.False(EngineProtocol.IsLongRunning(new StartSpotTestRequest("x", "y")));
        Assert.False(EngineProtocol.IsLongRunning(new RunSpotTestAgainRequest("x", 2)));
        Assert.False(EngineProtocol.IsLongRunning(new EndSpotTestRequest()));
    }

    [Fact(Timeout = 10_000)]
    public async Task WatchLive_streams_each_readout_then_the_end_unchanged()
    {
        var readouts = new List<LiveReadout>();

        var end = await _client.WatchLiveAsync(@"C:\Riot Games\VALORANT\live\VALORANT.exe", new SyncCollect<LiveReadout>(readouts), TestContext.Current.CancellationToken);

        Assert.Equal(@"WatchLive C:\Riot Games\VALORANT\live\VALORANT.exe", _engine.LastCall);
        AssertSameJson(StubEngine.LiveReadouts, readouts);
        AssertSameJson(StubEngine.LiveEnded, end);
        Assert.Equal(("203.0.113.40", true), (readouts[^1].Connection?.Server.Address, readouts[^1].Connection?.Server.Silent));
    }

    [Fact]
    public void The_live_readout_travels_in_the_one_event_envelope()
    {
        var line = EngineProtocol.Serialize(new EngineResponse(Event: new LiveReadoutEvent(StubEngine.LiveReadouts[1])));

        var back = EngineProtocol.Deserialize<EngineResponse>(line);

        Assert.Contains("\"event\":\"liveReadout\"", line);
        AssertSameJson(StubEngine.LiveReadouts[1], Assert.IsType<LiveReadoutEvent>(back.Event).Readout);
    }

    [Fact(Timeout = 10_000)]
    public async Task A_command_and_a_long_job_from_the_window_both_answer_while_a_live_readout_streams()
    {
        var cancellation = TestContext.Current.CancellationToken;
        _engine.HoldLive = new TaskCompletionSource();
        var watching = _client.WatchLiveAsync(@"C:\Riot Games\VALORANT\live\VALORANT.exe", null, cancellation);
        await _engine.LiveStarted.Task.WaitAsync(cancellation);

        // The same client the readout streams through: a wait here runs into the test's timeout.
        var tweaks = await _client.ListTweaksAsync(cancellation);
        var repaired = await _client.RunRepairAsync("some.repair", confirmed: true, null, cancellation);

        Assert.Single(tweaks);
        Assert.True(repaired.Succeeded);
        Assert.False(watching.IsCompleted);
        _engine.HoldLive.SetResult();
        Assert.True((await watching).Succeeded);
    }

    [Fact(Timeout = 10_000)]
    public async Task A_window_that_stops_watching_stops_the_live_readout_in_the_service()
    {
        var cancellation = TestContext.Current.CancellationToken;
        _engine.KeepReporting = true;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        var watching = _client.WatchLiveAsync(@"C:\Riot Games\VALORANT\live\VALORANT.exe", null, stop.Token);
        await _engine.LiveStarted.Task.WaitAsync(cancellation);

        await stop.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => watching);
        await _engine.LiveStopped.Task.WaitAsync(cancellation);
        // The window's other commands carry on as before.
        Assert.Single(await _client.ListTweaksAsync(cancellation));
    }

    [Fact(Timeout = 10_000)]
    public async Task ListChecks_carries_the_windows_desktop_readings_and_arrives_unchanged()
    {
        var desktop = new DesktopReadings(new DisplaySetup(
            [
                new DisplayReading(@"\\?\DISPLAY#GSM5B7F#1", "LG 27GL850", Main: true, Internal: false,
                    new DisplayMode(2560, 1440, 59.94), [new DisplayMode(2560, 1440, 165), new DisplayMode(1920, 1080, 120, Interlaced: true)],
                    new GraphicsChip("NVIDIA GeForce RTX 3080", Integrated: false)),
                new DisplayReading(@"\\?\DISPLAY#USB#2", "USB display", Main: false, Internal: true, new DisplayMode(1366, 768, 60), [], Chip: null),
            ],
            [new GraphicsChip("AMD Radeon(TM) Graphics", Integrated: true)]), DisplaysProblem: "Part of it couldn't be read.");

        var checks = await _client.ListChecksAsync(desktop, TestContext.Current.CancellationToken);

        Assert.Equal("ListChecks", _engine.LastCall);
        AssertSameJson(desktop, _engine.LastDesktop);
        AssertSameJson(_engine.ListChecks(desktop), checks);
    }

    [Fact(Timeout = 10_000)]
    public async Task The_connection_tests_stream_their_progress_then_their_result_unchanged()
    {
        var ct = TestContext.Current.CancellationToken;
        var progress = new List<TestProgress>();

        var bufferbloat = await _client.RunBufferbloatTestAsync(new CollectTests(progress), ct);

        Assert.Equal("RunBufferbloatTest", _engine.LastCall);
        AssertSameJson(StubEngine.TestSteps, progress);
        AssertSameJson(StubEngine.BufferbloatTested, bufferbloat);
        progress.Clear();
        var connection = await _client.RunConnectionTestAsync(new CollectTests(progress), ct);
        Assert.Equal("RunConnectionTest", _engine.LastCall);
        Assert.Equal(TestIds.Connection, Assert.Single(progress).TestId);
        AssertSameJson(StubEngine.ConnectionTested, connection);
    }

    [Fact]
    public void The_connection_tests_run_in_the_long_running_lane()
    {
        Assert.True(EngineProtocol.IsLongRunning(new RunConnectionTestRequest()));
        Assert.True(EngineProtocol.IsLongRunning(new RunBufferbloatTestRequest()));
    }

    [Fact(Timeout = 10_000)]
    public async Task The_driver_latency_test_streams_its_progress_then_its_result_unchanged()
    {
        var ct = TestContext.Current.CancellationToken;
        var progress = new List<TestProgress>();

        var result = await _client.RunDriverLatencyTestAsync(new CollectTests(progress), ct);

        Assert.Equal("RunDriverLatencyTest", _engine.LastCall);
        Assert.Equal((TestIds.DriverLatency, 60), (Assert.Single(progress).TestId, progress[0].SecondsLeft));
        AssertSameJson(StubEngine.DriverLatencyTested, result);
        Assert.Equal(["nvlddmkm.sys", "ndis.sys"], result.Drivers.Select(d => d.Driver));
    }

    [Fact(Timeout = 10_000)]
    public async Task The_windows_mouse_polling_result_reaches_the_service_and_comes_back_as_kept()
    {
        var measured = new MousePollingResult(new DateTimeOffset(2026, 12, 9, 18, 20, 0, TimeSpan.Zero),
            [new MouseRate("Razer DeathAdder V3", 1000, 1994), new MouseRate("Touchpad", null, 4)]);

        var kept = await _client.SaveMousePollingAsync(measured, TestContext.Current.CancellationToken);

        Assert.Equal("SaveMousePolling", _engine.LastCall);
        AssertSameJson(measured, _engine.LastMousePolling);
        Assert.Equal(["Razer DeathAdder V3", "Touchpad", "Kept by the service"], kept.Mice.Select(m => m.Name));
    }

    [Fact]
    public void The_driver_latency_test_runs_in_the_long_running_lane_and_keeping_a_mouse_result_doesnt()
    {
        Assert.True(EngineProtocol.IsLongRunning(new RunDriverLatencyTestRequest()));
        Assert.False(EngineProtocol.IsLongRunning(new SaveMousePollingRequest(new MousePollingResult(DateTimeOffset.UnixEpoch, []))));
    }

    [Fact(Timeout = 10_000)]
    public async Task DismissCheck_and_ShowCheckAgain_carry_the_row_and_arrive_unchanged()
    {
        var ct = TestContext.Current.CancellationToken;
        const string key = @"display.refresh-rate:\\?\DISPLAY#GSM5B7F#1";

        var dismissed = await _client.DismissCheckAsync(key, ct);
        Assert.Equal($"DismissCheck {key}", _engine.LastCall);
        AssertSameJson(_engine.DismissCheck(key), dismissed);

        var shown = await _client.ShowCheckAgainAsync(key, ct);
        Assert.Equal($"ShowCheckAgain {key}", _engine.LastCall);
        AssertSameJson(_engine.ShowCheckAgain(key), shown);
    }

    [Fact(Timeout = 10_000)]
    public async Task ListStartupItems_arrives_unchanged()
    {
        var items = await _client.ListStartupItemsAsync(TestContext.Current.CancellationToken);

        AssertSameJson(_engine.ListStartupItems(), items);
    }

    [Fact(Timeout = 10_000)]
    public async Task SetStartupItemEnabled_arrives_unchanged()
    {
        var result = await _client.SetStartupItemEnabledAsync("run:HKCU:Discord", false, TestContext.Current.CancellationToken);

        Assert.Equal("SetStartupItemEnabled run:HKCU:Discord False", _engine.LastCall);
        AssertSameJson(_engine.SetStartupItemEnabled("run:HKCU:Discord", false), result);
    }

    [Fact(Timeout = 10_000)]
    public async Task DeleteStartupItem_carries_the_destructive_confirmation()
    {
        var result = await _client.DeleteStartupItemAsync("run:HKCU:Discord", true, TestContext.Current.CancellationToken);

        Assert.Equal("DeleteStartupItem run:HKCU:Discord True", _engine.LastCall);
        AssertSameJson(_engine.DeleteStartupItem("run:HKCU:Discord", true), result);
    }

    [Fact(Timeout = 10_000)]
    public async Task CheckNewStartupItems_arrives_unchanged()
    {
        var items = await _client.CheckNewStartupItemsAsync(TestContext.Current.CancellationToken);

        Assert.Equal("CheckNewStartupItems", _engine.LastCall);
        AssertSameJson(_engine.CheckNewStartupItems(), items);
    }

    [Fact(Timeout = 10_000)]
    public async Task StartWindowsUpdate_arrives_unchanged()
    {
        var status = await _client.StartWindowsUpdateAsync(TestContext.Current.CancellationToken);

        Assert.Equal("StartWindowsUpdate", _engine.LastCall);
        AssertSameJson(_engine.StartWindowsUpdate(), status);
    }

    [Fact(Timeout = 10_000)]
    public async Task GetWindowsUpdateStatus_arrives_unchanged()
    {
        var status = await _client.GetWindowsUpdateStatusAsync(TestContext.Current.CancellationToken);

        AssertSameJson(_engine.GetWindowsUpdateStatus(), status);
    }

    [Fact(Timeout = 10_000)]
    public async Task GetDrivers_arrives_unchanged()
    {
        var report = await _client.GetDriversAsync(TestContext.Current.CancellationToken);

        AssertSameJson(_engine.GetDrivers(), report);
    }

    [Fact(Timeout = 10_000)]
    public async Task CheckDriver_arrives_unchanged()
    {
        var request = new DriverRequest(@"PCI\VEN_10DE&DEV_2786", DriverBranch.Studio, CleanInstall: true);

        var check = await _client.CheckDriverAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(request, _engine.LastDriverRequest);
        AssertSameJson(_engine.CheckDriver(request), check);
    }

    [Fact(Timeout = 10_000)]
    public async Task InstallDriver_arrives_unchanged()
    {
        var request = new DriverRequest(@"PCI\VEN_10DE&DEV_2786", DriverBranch.GameReady, CleanInstall: true);

        var progress = new List<DriverInstallProgress>();

        var result = await _client.InstallDriverAsync(
            request, new SyncCollect<DriverInstallProgress>(progress), TestContext.Current.CancellationToken);

        Assert.Equal(request, _engine.LastDriverRequest);
        AssertSameJson(StubEngine.DriverSteps, progress);
        AssertSameJson(_engine.InstallDriver(request), result);
    }

    [Fact]
    public void A_driver_install_runs_in_the_long_running_lane()
    {
        var install = new InstallDriverRequest(new DriverRequest(@"PCI\VEN_10DE&DEV_2786"));

        Assert.True(EngineProtocol.IsLongRunning(install));
        Assert.False(EngineProtocol.IsExclusive(install));
        var line = EngineProtocol.Serialize(new EngineResponse(Event: new DriverInstallProgressEvent(StubEngine.DriverSteps[0])));
        Assert.Contains("\"event\":\"driverInstallProgress\"", line);
        AssertSameJson(StubEngine.DriverSteps[0],
            Assert.IsType<DriverInstallProgressEvent>(EngineProtocol.Deserialize<EngineResponse>(line).Event).Progress);
    }

    [Fact(Timeout = 10_000)]
    public async Task GetDriverCleaning_arrives_unchanged()
    {
        var report = await _client.GetDriverCleaningAsync(TestContext.Current.CancellationToken);

        AssertSameJson(_engine.GetDriverCleaning(), report);
    }

    [Fact(Timeout = 10_000)]
    public async Task CleanDrivers_arrives_unchanged_and_runs_in_the_long_running_lane()
    {
        var request = new DriverCleanRequest(GpuVendor.Amd, DriverCleanMethod.Ddu, Confirmed: true);

        var result = await _client.CleanDriversAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(request, _engine.LastCleanRequest);
        AssertSameJson(_engine.CleanDrivers(request), result);
        Assert.True(EngineProtocol.IsLongRunning(new CleanDriversRequest(request)));
    }

    [Fact(Timeout = 10_000)]
    public async Task RestoreDrivers_arrives_unchanged_and_runs_in_the_long_running_lane()
    {
        var result = await _client.RestoreDriversAsync("20261016-120000-Nvidia", TestContext.Current.CancellationToken);

        Assert.Equal("20261016-120000-Nvidia", _engine.LastRestoredBackup);
        AssertSameJson(_engine.RestoreDrivers("20261016-120000-Nvidia"), result);
        Assert.True(EngineProtocol.IsLongRunning(new RestoreDriversRequest("x")));
    }

    private sealed class SyncCollect<T>(List<T> into) : IProgress<T>
    {
        public void Report(T value) => into.Add(value);
    }

    [Fact(Timeout = 10_000)]
    public async Task ListGames_arrives_unchanged()
    {
        var games = await _client.ListGamesAsync(TestContext.Current.CancellationToken);

        AssertSameJson(_engine.ListGames(), games);
    }

    [Fact(Timeout = 10_000)]
    public async Task AddGame_and_RemoveGame_arrive_unchanged()
    {
        var added = await _client.AddGameAsync(@"C:\Games\Game.exe", TestContext.Current.CancellationToken);
        Assert.Equal(@"AddGame C:\Games\Game.exe", _engine.LastCall);
        AssertSameJson(_engine.AddGame(@"C:\Games\Game.exe"), added);

        var removed = await _client.RemoveGameAsync(@"C:\Games\Game.exe", TestContext.Current.CancellationToken);
        Assert.Equal(@"RemoveGame C:\Games\Game.exe", _engine.LastCall);
        AssertSameJson(_engine.RemoveGame(@"C:\Games\Game.exe"), removed);
    }

    [Fact(Timeout = 10_000)]
    public async Task GetGpuTuning_arrives_unchanged()
    {
        var report = await _client.GetGpuTuningAsync(TestContext.Current.CancellationToken);

        AssertSameJson(_engine.GetGpuTuning(), report);
    }

    [Fact(Timeout = 10_000)]
    public async Task GPU_tuning_commands_arrive_unchanged()
    {
        var ct = TestContext.Current.CancellationToken;
        var values = new Dictionary<string, int> { [GpuControls.MaxClock] = 2600, [GpuControls.PowerLimit] = -5 };

        AssertSameJson(_engine.SetGpuTuning("amd:0", values), await _client.SetGpuTuningAsync("amd:0", values, ct));
        Assert.Equal("SetGpuTuning amd:0 gpuMaxClock=2600,powerLimit=-5", _engine.LastCall);
        await _client.AutoTuneGpuAsync("amd:0", AutoTuneKind.UndervoltGpu, ct);
        Assert.Equal("AutoTuneGpu amd:0 UndervoltGpu", _engine.LastCall);
        await _client.ConfirmGpuTuningAsync("amd:0", ct);
        Assert.Equal("ConfirmGpuTuning amd:0", _engine.LastCall);
        await _client.RevertGpuTuningAsync("amd:0", ct);
        Assert.Equal("RevertGpuTuning amd:0", _engine.LastCall);
        await _client.ResetGpuTuningAsync("amd:0", ct);
        Assert.Equal("ResetGpuTuning amd:0", _engine.LastCall);
        AssertSameJson(_engine.AcceptGpuWarning("intel:0"), await _client.AcceptGpuWarningAsync("intel:0", ct));
        Assert.Equal("AcceptGpuWarning intel:0", _engine.LastCall);
    }

    [Fact(Timeout = 10_000)]
    public async Task PawnIO_and_sensor_commands_arrive_unchanged()
    {
        var ct = TestContext.Current.CancellationToken;

        AssertSameJson(_engine.GetPawnIo(), await _client.GetPawnIoAsync(ct));
        AssertSameJson(_engine.GetSensors(), await _client.GetSensorsAsync(ct));
        AssertSameJson(_engine.InstallPawnIo(true), await _client.InstallPawnIoAsync(acceptFaceitWarning: true, ct));
        Assert.Equal("InstallPawnIo True", _engine.LastCall);
        await _client.InstallPawnIoAsync(acceptFaceitWarning: false, ct);
        Assert.Equal("InstallPawnIo False", _engine.LastCall);
        AssertSameJson(_engine.UninstallPawnIo(), await _client.UninstallPawnIoAsync(ct));
        Assert.Equal("UninstallPawnIo", _engine.LastCall);
    }

    [Fact(Timeout = 10_000)]
    public async Task CPU_tuning_commands_arrive_unchanged()
    {
        var ct = TestContext.Current.CancellationToken;
        var tune = new CpuTune(CurveOptimizer: -12, PptWatts: 120);
        var options = new CpuTuningOptions(Advanced: true, Unofficial: true);

        AssertSameJson(_engine.GetCpuTuning(true), await _client.GetCpuTuningAsync(advanced: true, ct));
        Assert.Equal("GetCpuTuning True", _engine.LastCall);
        AssertSameJson(_engine.SetCpuTuning(tune, options), await _client.SetCpuTuningAsync(tune, options, ct));
        Assert.Equal($"SetCpuTuning {tune} {options}", _engine.LastCall);
        AssertSameJson(_engine.ConfirmCpuTuning(), await _client.ConfirmCpuTuningAsync(ct));
        AssertSameJson(_engine.RevertCpuTuning(), await _client.RevertCpuTuningAsync(ct));
        Assert.Equal("RevertCpuTuning", _engine.LastCall);
        AssertSameJson(_engine.ResetCpuTuning(), await _client.ResetCpuTuningAsync(ct));
        Assert.Equal("ResetCpuTuning", _engine.LastCall);
        AssertSameJson(_engine.RunCpuStressTest(ct), await _client.RunCpuStressTestAsync(ct));
        Assert.Equal("RunCpuStressTest", _engine.LastCall);
        AssertSameJson(_engine.SetCpuAutoApply(true), await _client.SetCpuAutoApplyAsync(true, ct));
        Assert.Equal("SetCpuAutoApply True", _engine.LastCall);
    }

    [Fact]
    public void The_CPU_stress_test_runs_in_the_long_running_lane()
    {
        Assert.True(EngineProtocol.IsLongRunning(new RunCpuStressTestRequest()));
    }

    [Fact(Timeout = 10_000)]
    public async Task Profile_commands_arrive_unchanged()
    {
        var cancellation = TestContext.Current.CancellationToken;
        AssertSameJson(_engine.ListProfiles(), await _client.ListProfilesAsync(cancellation));

        var saved = await _client.SaveProfileAsync(StubEngine.Profile, cancellation);
        Assert.Equal($"SaveProfile {StubEngine.Profile.ExePath}", _engine.LastCall);
        AssertSameJson(_engine.SaveProfile(StubEngine.Profile), saved);
        Assert.Equal(StubEngine.Profile, saved.Profile);

        var checkedProfile = await _client.CheckProfileAsync(StubEngine.Profile, cancellation);
        Assert.Equal(@"CheckProfile C:\Steam\cs2.exe -20 1100", _engine.LastCall);
        AssertSameJson(_engine.CheckProfile(StubEngine.Profile), checkedProfile);

        var deleted = await _client.DeleteProfileAsync(@"C:\Steam\cs2.exe", cancellation);
        Assert.Equal(@"DeleteProfile C:\Steam\cs2.exe", _engine.LastCall);
        AssertSameJson(_engine.DeleteProfile(@"C:\Steam\cs2.exe"), deleted);

        var notes = await _client.TakeProfileNotesAsync(cancellation);
        AssertSameJson(_engine.TakeProfileNotes(), notes);
        Assert.Equal(@"C:\Riot Games\VALORANT\live\VALORANT.exe", notes[1].GameId);
        Assert.Equal("gaming.high-priority-at-launch", notes[2].TweakId);

        Assert.Equal(CoreChoice.VCache, await _client.ProfileCoreChoiceAsync(cancellation));
    }

    [Fact(Timeout = 10_000)]
    public async Task On_off_test_commands_arrive_unchanged()
    {
        var cancellation = TestContext.Current.CancellationToken;

        var started = await _client.StartOnOffTestAsync(@"C:\Steam\cs2.exe", "gaming.best-performance-power-mode", cancellation);
        Assert.Equal(@"StartOnOffTest C:\Steam\cs2.exe gaming.best-performance-power-mode", _engine.LastCall);
        AssertSameJson(_engine.StartOnOffTest(@"C:\Steam\cs2.exe", "gaming.best-performance-power-mode"), started);
        Assert.True(started.Profile?.OnOffTest?.WasOn);

        var stopped = await _client.StopOnOffTestAsync(@"C:\Steam\cs2.exe", cancellation);
        Assert.Equal(@"StopOnOffTest C:\Steam\cs2.exe", _engine.LastCall);
        AssertSameJson(_engine.StopOnOffTest(@"C:\Steam\cs2.exe"), stopped);

        var tests = await _client.ListOnOffTestsAsync(cancellation);
        Assert.Equal("ListOnOffTests", _engine.LastCall);
        AssertSameJson(_engine.ListOnOffTests(), tests);
        Assert.Equal((5, 8), (tests.Single().Sessions, tests.Single().AboutSessions));
    }

    [Fact(Timeout = 10_000)]
    public async Task A_standard_account_is_refused_with_a_plain_message_and_no_command_runs()
    {
        _administrators.ConnectingAccountIsAdministrator = false;
        var cancellation = TestContext.Current.CancellationToken;

        var refused = await Assert.ThrowsAsync<AccountRefusedException>(() => _client.ListTweaksAsync(cancellation));
        // Asking again on the same connection gets no further.
        await Assert.ThrowsAsync<AccountRefusedException>(() => _client.ApplyAsync("some.tweak", cancellation: cancellation));

        Assert.Equal(
            "Only an administrator account can use Elynt's Windows Optimizer. Sign in with one, or ask whoever looks after this PC. Nothing was changed.",
            refused.Message);
        Assert.Null(_engine.LastCall);
        Assert.Equal(0, _enginesBuilt);
    }

    [Fact(Timeout = 10_000)]
    public async Task An_administrator_account_is_served_as_before()
    {
        _administrators.ConnectingAccountIsAdministrator = true;

        var result = await _client.ApplyAsync("some.tweak", cancellation: TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        Assert.Equal("Apply some.tweak", _engine.LastCall);
    }

    [Fact(Timeout = 10_000)]
    public async Task A_failing_command_reports_an_error_and_keeps_the_connection()
    {
        _engine.Throw = true;
        await Assert.ThrowsAsync<EngineServiceException>(() => _client.ApplyAsync("some.tweak", cancellation: TestContext.Current.CancellationToken));

        _engine.Throw = false;
        Assert.True((await _client.ApplyAsync("some.tweak", cancellation: TestContext.Current.CancellationToken)).Succeeded);
    }

    [Fact]
    public void Every_engine_command_has_a_client_method()
    {
        // Commands only the service's own hosts call (weekly cleaning; the profile run commands come from
        // IProfileEngine, the session recorder's from IRecordingEngine, and This PC's readings from IThisPcRecording): a
        // user must not be able to trigger them over the pipe.
        string[] serviceOnly = [nameof(IEngine.RunWeeklyCleanupIfDueAsync)];
        var commands = typeof(IEngine).GetMethods().Select(m => m.Name.EndsWith("Async") ? m.Name : m.Name + "Async").Except(serviceOnly);
        var clientMethods = typeof(EnginePipeClient).GetMethods().Select(m => m.Name);

        Assert.Empty(commands.Except(clientMethods));
        Assert.DoesNotContain(clientMethods, m => serviceOnly.Contains(m) ||
            m is "StartProfileAsync" or "StopProfileAsync" or "RecoverTemporaryChangesAsync" or "MeasuredGameForAsync" or "SavePlaySessionAsync"
                or "RecordBackgroundLoadAsync" or "RecordBootsAsync");
    }

    private sealed class SyncProgress(Action<InstallProgress> report) : IProgress<InstallProgress>
    {
        public void Report(InstallProgress value) => report(value);
    }

    private static void AssertSameJson<T>(T expected, T actual) =>
        Assert.Equal(JsonSerializer.Serialize(expected), JsonSerializer.Serialize(actual));

    private sealed class StubEngine : IEngine
    {
        public string? LastCall { get; private set; }
        public ApplyOptions? LastOptions { get; private set; }
        public bool Throw { get; set; }

        public static readonly Guid Change = Guid.Parse("6f9619ff-8b86-d011-b42d-00c04fc964ff");

        private static readonly TweakView View = new(
            "some.tweak", Sections.Gaming, "Some tweak", "Does a thing.", "Measured.",
            [new Source("A source", "https://example.com")], EvidenceTier.Situational,
            [@"Set HKCU\Some\Value to ""1"" (REG_SZ)"], "Puts it back.", SessionRefresh.MouseSettings, TweakState.On, CanUndo: true)
        {
            Summary = "Does a thing in one line.",
            Group = "Telemetry",
            Reversibility = Reversibility.Destructive,
            DestructiveWarning = "Gone for good.",
            ConfirmButton = "Remove it",
            BlockedReason = "Clear it first. 1) Open it. If it opens blank, fix that first with \"Fix it\" in this app's Repair section. Then try again.",
            BlockGuide = new ApplyBlock(
                "Clear it first.",
                [new GuideStep("Open it.") { Fix = new RepairLink("If it opens blank, fix that first", "repair.fix-it", "Fix it") }],
                "Then try again."),
            Risks = RiskFlags.SecurityRisk | RiskFlags.NeedsReboot,
            AntiCheat = [new AntiCheatConflict(AntiCheat.FaceIt, AntiCheatSeverity.WontLaunch, "VBS required")],
            AffectedGames = [new GameConflict("Counter-Strike 2", AntiCheat.FaceIt, AntiCheatSeverity.WontLaunch, "VBS required")],
            AntiCheatWarning = "Turning this on may stop Counter-Strike 2 (FACEIT) from launching.",
            PendingReboot = true,
            NotApplicableReason = "Needs an AMD CPU.",
            AlreadySet = true,
            ProfileEligible = true,
            TakesEffect = TakesEffect.NextGameStart,
            AllGames = true,
            Choice = new ChoiceGroup("some.choice", "Some choice", "Picks one thing.", "Windows default",
                [new ChoiceOption("some.tweak", "This one"), new ChoiceOption("other.tweak", "That one")]),
        };

        public IReadOnlyList<TweakView> ListTweaks() => [View];

        public ChoiceResult Choose(string choiceId, string? tweakId, ApplyOptions? options = null)
        {
            LastCall = $"Choose {choiceId} {tweakId ?? "default"}";
            LastOptions = options;
            return new ChoiceResult(true, "Switched to That one.", [View with { State = TweakState.Off }, View with { Id = "other.tweak" }]);
        }

        private static readonly ServiceView Service = new(
            "Spooler", "Print Spooler", "Queues print jobs.", ServiceKind.Service, ServiceStart.Automatic, DelayedAutoStart: true,
            Running: true, ServiceAccess.Listed, LockReason: null,
            new ServiceRecommendation(ServiceStart.Manual, "No printer was found."),
            [ServiceStart.Automatic, ServiceStart.Manual], [ServiceStart.Automatic, ServiceStart.Manual, ServiceStart.Disabled],
            CanUndo: true);

        public IReadOnlyList<ServiceView> ListServices() =>
            [Service, Service with { Name = "vgc", Access = ServiceAccess.Protected, LockReason = "anti-cheat", Recommendation = null }];

        public ServiceResult SetServiceStart(string serviceName, ServiceStart start, ApplyOptions? options = null)
        {
            LastCall = $"SetServiceStart {serviceName} {start}";
            LastOptions = options;
            return new ServiceResult(true, "Print Spooler now starts Manual.", Service with { Start = start });
        }

        public ServiceResult UndoServiceChange(string serviceName)
        {
            LastCall = $"UndoServiceChange {serviceName}";
            return new ServiceResult(false, "Nothing to undo.", Service with { CanUndo = false });
        }

        public IReadOnlyList<AppView> ListApps() =>
            [new("Valve.Steam", "Steam", AppGroups.GameLaunchers, "Valve's store.", false)];

        public static readonly IReadOnlyList<InstallProgress> InstallSteps =
        [
            new(1, 1, "Valve.Steam", "Steam", InstallStage.Installing, 0.25, "Installing Steam…"),
            new(1, 1, "Valve.Steam", "Steam", InstallStage.Installed, null, "Steam is installed."),
        ];

        public static readonly InstallReport Report = new(true, "1 of 1 installed.",
            [new("Valve.Steam", "Steam", InstallStage.Installed, "Steam is installed.", false)]);

        /// <summary>When set, the second progress event waits for this, so the client must have seen the first.</summary>
        public Task? WaitBetweenProgress { get; set; }

        public InstallReport InstallApps(IReadOnlyList<string> appIds, bool allRuntimes, IProgress<InstallProgress>? progress = null, bool allowNotReviewed = false)
        {
            LastCall = $"InstallApps {string.Join(",", appIds)} runtimes={allRuntimes}" + (allowNotReviewed ? " notReviewed=True" : "");
            return Stream(progress);
        }

        private InstallReport Stream(IProgress<InstallProgress>? progress)
        {
            progress?.Report(InstallSteps[0]);
            if (WaitBetweenProgress is not null && !WaitBetweenProgress.Wait(TimeSpan.FromSeconds(10)))
                throw new TimeoutException("The client never saw the first progress event.");
            progress?.Report(InstallSteps[1]);
            return Report;
        }

        public AppSearchReport SearchApps(string query)
        {
            LastCall = $"SearchApps {query}";
            return new(true, "2 found. 1 isn't in the reviewed catalogue.",
            [
                new("Valve.Steam", "Steam", "2.10", true, AppGroups.GameLaunchers, "Valve's store."),
                new("Some.SteamTool", "Steam Tool", "1.0", false, null, null),
            ]);
        }

        public InstalledAppsReport ListInstalledApps() => new(true, "1 update available.",
        [
            new("Valve.Steam", "Steam", "2.10", "2.11", true),
            new(@"ARP\Machine\X64\Old", "Old Thing", "1.0", null, false),
        ]);

        public InstallReport UpdateApps(IReadOnlyList<string> appIds, IProgress<InstallProgress>? progress = null)
        {
            LastCall = $"UpdateApps {string.Join(",", appIds)}";
            return Stream(progress);
        }

        public InstallReport UpdateAllApps(IProgress<InstallProgress>? progress = null)
        {
            LastCall = "UpdateAllApps";
            return Stream(progress);
        }

        public InstallReport UninstallApps(IReadOnlyList<string> appIds, bool confirmed, IProgress<InstallProgress>? progress = null)
        {
            LastCall = $"UninstallApps {string.Join(",", appIds)} {confirmed}";
            return Stream(progress);
        }

        public CommandResult Apply(string tweakId, ApplyOptions? options = null)
        {
            if (Throw)
                throw new InvalidOperationException("Boom.");
            LastCall = $"Apply {tweakId}";
            LastOptions = options;
            return new CommandResult(true, "Turned on.", View);
        }

        public BiosReport GetBiosReport() => new(
            "ASUS ROG STRIX B650E-F, AMD Ryzen 7 7800X3D",
            [new BiosReadout(BiosReadoutIds.Pbo, "Precision Boost Overdrive", ReadoutState.Unknown, "Can't tell.")],
            [new BiosGuide("bios.guide.x", "Turn on EXPO", "Faster memory.", ["Press Delete."], [new Source("A source", "https://example.com")])],
            [new StabilityTool("OCCT", "https://www.ocbase.com/", "Memory test.")]);

        public IReadOnlyList<AdviceView> ListAdvice() =>
            [new("gaming.xbox-mode", Sections.Gaming, "Try Xbox mode", "Turn it on from the Xbox app.", [new Source("A source", "https://example.com")])];

        public Overview.PcOverview GetPcOverview() => new(
            new Overview.PcHardware("ASUSTeK COMPUTER INC. ROG STRIX B650E-F GAMING WIFI", "AMD Ryzen 7 7800X3D 8-Core Processor",
                ["NVIDIA GeForce RTX 4070 SUPER", "AMD Radeon(TM) Graphics"], 32768),
            new Overview.WindowsRelease(WindowsEdition.Pro, "24H2", "26100.4652"),
            TweaksOn: 12, TweaksApplicable: 58, PendingReboots: 2,
            [new Overview.SectionCount(Sections.Gaming, 5, 20), new Overview.SectionCount(Sections.Repair, 0, 0)]);

        /// <summary>A connection check with every part filled in, so each one is seen to cross the pipe.</summary>
        public static readonly ConnectionCheck Connection = new(
            new PingTarget("192.168.1.1", new PingNumbers(1.2, 0.8, 0, 100)),
            new PingTarget("100.72.0.1", new PingNumbers(9.4, 3.1, 1, 100)),
            new PingTarget("203.0.113.40", null) { Silent = true },
            ConnectionProblem.RouteOrServer,
            "Only Valve's relay spikes, so the problem is the route to it or Valve's network, which nothing on this PC can fix.")
        {
            Relay = true,
            LastRouter = new PingTarget("198.51.100.17", new PingNumbers(31.5, 12.2, 2, 96)),
            Downstream = new DownstreamTiming(4.5, 1, 6120),
        };

        private static readonly SessionView Measured = new(
            Guid.Parse("0b7c6a6e-3f5d-4b8e-9f00-1a2b3c4d5e6f"),
            new DateTimeOffset(2026, 11, 20, 19, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 11, 20, 20, 5, 0, TimeSpan.Zero),
            Failure: null, new SessionTotals(63, 221.4, 153.2, 98.7, 2.3, 18.5, 0.35), FrameDetail: true)
        {
            Connection = Connection,
            Transfers =
            [
                new ProgramTransfer("Windows Update", @"C:\Windows\System32\svchost.exe", 2_097_152, 1_288_490_188) { Service = "DoSvc" },
                new ProgramTransfer("Microsoft OneDrive", @"C:\Users\aden\AppData\Local\Microsoft\OneDrive\OneDrive.exe", 524_288_000, 0),
            ],
        };

        private static readonly SessionView Failed = new(
            Guid.Parse("1c8d7b7f-4a6e-4c9f-8a11-2b3c4d5e6f70"),
            new DateTimeOffset(2026, 11, 21, 19, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 11, 21, 19, 30, 0, TimeSpan.Zero),
            "The frame capture couldn't start: access denied.", Totals: null, FrameDetail: false);

        /// <summary>A before-and-after with every part filled in, so each one is seen to cross the pipe.</summary>
        public static readonly Comparison Compared = new(
            Verdict.Better,
            "1% lows up, average FPS about the same",
            [new("gaming.enhance-pointer-precision-off", "Turn off Enhance pointer precision"), new(null, "VALORANT's per-game profile", Undone: true)],
            new DateTimeOffset(2026, 11, 21, 19, 0, 0, TimeSpan.Zero),
            new ComparedPlay(14, 412),
            new ComparedPlay(9, 268))
        {
            AverageFps = new(218.2, 215.9, 220.4, 221.1, 218.8, 223.0, -1.4, 6.9, 6.5, Verdict.NoClearDifference),
            P1Fps = new(141.3, 138.0, 144.1, 153.2, 150.6, 156.0, 7.5, 16.4, 7.1, Verdict.Better),
            Stutters = new(4.1, 3.2, 5.0, 2.3, 1.8, 3.1, -3.0, -0.6),
            InputLagMs = new(21.0, 19.5, 22.4, 18.2, 17.1, 19.6, -4.6, -0.9),
            GpuBound = true,
            SpreadMeasured = true,
            MoreSessions = 4,
        };

        public static readonly StartedAgain Update = new(new DateTimeOffset(2026, 11, 3, 18, 0, 0, TimeSpan.Zero), "Game update to 2.31.0.0");

        public ResultsList ListResults()
        {
            LastCall = "ListResults";
            return new(MeasureEveryGame: true,
            [
                new(@"C:\Riot Games\VALORANT\live\VALORANT.exe", "VALORANT", 2, Failed) { Newest = Compared },
                new(@"C:\Steam\steamapps\common\Counter-Strike Global Offensive", "Counter-Strike 2", 1, Measured) { StartedAgain = Update },
            ]) { SpotTest = SpotTested.Test };
        }

        public GameReport GetGameReport(string gameId)
        {
            LastCall = $"GetGameReport {gameId}";
            return new(gameId, "VALORANT", Measured: false, MeasureEveryGame: true, [Failed, Measured])
            {
                LastMeasured = new SessionDetail(Measured.Id,
                    [new PlayBlock(221.4, 153.2, 2, 18.5, 0.93, 4.1, "Hardware: Independent Flip", 0.5, Capped: true)],
                    new FrameTimeChart([4.5, 4.6, 12.9], 4.52)),
                Comparisons = [Compared, Compared with { Verdict = Verdict.NotEnoughPlay, AverageFps = null, P1Fps = null }],
                StartedAgain = Update,
                WithoutBefore = [new("gaming.game-mode-on", "Keep Game Mode on") { CanTestOnOff = true }],
                ExePath = @"C:\Riot Games\VALORANT\live\VALORANT.exe",
                SpotTest = SpotTested.Test,
            };
        }

        public ThisPcReport GetThisPcReport()
        {
            LastCall = "GetThisPcReport";
            return new ThisPcReport(
                new PcPart(12,
                [
                    new PcComparison(Verdict.Better, "Boot time down", [new("debloat.edge-background-off", "Stop Edge running in the background")],
                        Update.At, 6, 6)
                    {
                        Ranges = [new(PcMeasure.BootTime, new MeasureRange(40.5, 39.5, 41.5, 33, 32.5, 34, -8.5, -6.5, 4.05, Verdict.Better))],
                    },
                ])
                {
                    LastAt = Update.At,
                    Last = [new(PcMeasure.BootTime, 33.2)],
                },
                new PcPart(3, [new PcComparison(Verdict.NotEnoughPlay, "About 2 more sign-ins after the change", [], Update.At, 1, 3) { More = 2 }])
                {
                    StartedAgain = Update,
                    Last = [new(PcMeasure.Programs, 174), new(PcMeasure.MemoryInUse, 4.9), new(PcMeasure.IdleCpu, 1.4)],
                })
            {
                FastStartups = 2,
                UpdateRestarts = 1,
                BootLogUnread = "The event log service isn't running.",
            };
        }

        public IReadOnlyList<ChangeResult> ListResultsByChange()
        {
            LastCall = "ListResultsByChange";
            return
            [
                new(Change, "gaming.game-mode-on", "Keep Game Mode on", "Gaming",
                [
                    new(@"C:\Riot Games\VALORANT\live\VALORANT.exe", "VALORANT", Compared),
                    new(@"C:\Steam\steamapps\common\Counter-Strike Global Offensive", "Counter-Strike 2", Compared, Update),
                ]) { CanUndo = true },
            ];
        }

        public MeasuringResult SetMeasuring(string? gameId, bool on)
        {
            LastCall = $"SetMeasuring {gameId ?? "every game"} {on}";
            return new(true, "VALORANT isn't measured any more.");
        }

        public MeasuringResult ClearSessions(string gameId)
        {
            LastCall = $"ClearSessions {gameId}";
            return new(true, "Cleared VALORANT's 2 play sessions.");
        }

        public static readonly IReadOnlyList<LiveReadout> LiveReadouts =
        [
            new(@"C:\Riot Games\VALORANT\live\VALORANT.exe", "VALORANT"),
            new(@"C:\Riot Games\VALORANT\live\VALORANT.exe", "VALORANT")
            {
                Frames = new LiveFrames(238.4, 4.19, 9.8),
                Connection = Connection,
                Transfers = [new ProgramRate("Microsoft OneDrive", 4_194_304, 12_288.5), new ProgramRate("Steam", 0, 2_097_152)],
            },
        ];

        public static readonly MeasuringResult LiveEnded = new(true, "VALORANT has closed, so its live readout has ended.");

        /// <summary>When set, a live readout streams until this is set too, or the window stops it.</summary>
        public TaskCompletionSource? HoldLive { get; set; }

        /// <summary>A live readout keeps sending its newest readout, as a game does while it runs, until the window stops it.</summary>
        public bool KeepReporting { get; set; }

        /// <summary>Set once a live readout has sent its first readouts.</summary>
        public TaskCompletionSource LiveStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Set once the service has stopped a live readout because the window stopped watching.</summary>
        public TaskCompletionSource LiveStopped { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<MeasuringResult> WatchLiveAsync(string gameId, IProgress<LiveReadout>? readouts = null, CancellationToken cancellation = default)
        {
            LastCall = $"WatchLive {gameId}";
            foreach (var readout in LiveReadouts)
                readouts?.Report(readout);
            LiveStarted.TrySetResult();
            try
            {
                while (KeepReporting)
                {
                    await Task.Delay(20, cancellation);
                    readouts?.Report(LiveReadouts[^1]);
                }
                if (HoldLive is not null)
                    await HoldLive.Task.WaitAsync(cancellation);
            }
            catch (OperationCanceledException)
            {
                LiveStopped.TrySetResult();
                throw;
            }
            return LiveEnded;
        }

        public DesktopReadings? LastDesktop { get; private set; }

        private static readonly PcChecksReport Checks = new(
        [
            new("display.refresh-rate:\\\\?\\DISPLAY#GSM5B7F", "display.refresh-rate", "Refresh rate", "Display", CheckState.Found,
                "LG 27GL850 runs at 60 Hz", "It can do 165 Hz at 2560 × 1440.", "LG 27GL850 runs at 60 Hz at 2560 × 1440.",
                new CheckCost("Frames above 60 a second never reach the screen.", "2–4%", new Source("A test", "https://example.com/test")),
                "Windows' own display settings.", [new Source("A source", "https://example.com")],
                new FixView(CheckFixKind.Tweak, "Open Gaming.", "Open in Gaming", "gaming.some-tweak", Sections.Gaming))
            {
                Note = true,
            },
            new("network.big-transfers:Microsoft OneDrive", "network.big-transfers", "Big transfers during play", "Network", CheckState.Found,
                "Microsoft OneDrive uploaded 1.2 GB during your last VALORANT match", "Big uploads fill a home line's upload.",
                "Counted from Windows' network events.", new CheckCost("Online games."), "Windows' kernel network events.", [],
                new FixView(CheckFixKind.CloseInProfile, "Close Microsoft OneDrive while VALORANT runs.", "Close it in VALORANT's profile", null, null)
                {
                    App = @"C:\Users\aden\AppData\Local\Microsoft\OneDrive\OneDrive.exe",
                    Game = @"C:\Riot Games\VALORANT\live\VALORANT.exe",
                })
            {
                MoreFixes = [new FixView(CheckFixKind.Tweak, "Cap OneDrive on Gaming.", "Open the OneDrive cap", "gaming.network.onedrive-bandwidth-cap", Sections.Gaming)],
            },
        ], new DateTimeOffset(2026, 12, 9, 18, 0, 0, TimeSpan.Zero));

        public PcChecksReport ListChecks(DesktopReadings desktop)
        {
            LastCall = "ListChecks";
            LastDesktop = desktop;
            // With every test's last result, so they cross the pipe too.
            return Checks with { Tests = new TestResults(ConnectionTested, BufferbloatTested, MousePolled, DriverLatencyTested) };
        }

        public CheckCommandResult DismissCheck(string key)
        {
            LastCall = $"DismissCheck {key}";
            return new(true, "Hidden until the reading changes.", Checks);
        }

        public CheckCommandResult ShowCheckAgain(string key)
        {
            LastCall = $"ShowCheckAgain {key}";
            return new(true, "Shown again.", Checks);
        }

        public static readonly IReadOnlyList<TestProgress> TestSteps =
        [
            new(TestIds.Bufferbloat, "Measuring your line while it's quiet.", 10, 0),
            new(TestIds.Bufferbloat, "Run a speed test now", 60, 0.14) { UserActs = true },
        ];

        public static readonly ConnectionTestResult ConnectionTested = new(
            new DateTimeOffset(2026, 12, 9, 18, 0, 0, TimeSpan.Zero),
            new PingTarget("192.168.1.1", new PingNumbers(1.2, 0.4, 0, 10)),
            new PingTarget("198.51.100.1", null) { Silent = true },
            ConnectionProblem.CantTell, "Your router is steady.");

        public static readonly BufferbloatResult BufferbloatTested = new(
            new DateTimeOffset(2026, 12, 9, 18, 5, 0, TimeSpan.Zero), BufferbloatGrade.Bufferbloat, "Your ping rose 61 ms.")
        {
            Isp = "198.51.100.1",
            IdleMs = 9.5,
            BusyMs = 70.5,
            IncreaseMs = 61,
            RouterIdleMs = 1,
            RouterBusyMs = 2.5,
            SmartQueue = "The fix is on your router.",
        };

        public async Task<ConnectionTestResult> RunConnectionTestAsync(IProgress<TestProgress>? progress = null, CancellationToken cancellation = default)
        {
            LastCall = "RunConnectionTest";
            LongJobStarted.TrySetResult();
            progress?.Report(TestSteps[0] with { TestId = TestIds.Connection });
            if (HoldLongJob is not null)
                await HoldLongJob.Task.WaitAsync(cancellation);
            return ConnectionTested;
        }

        public async Task<BufferbloatResult> RunBufferbloatTestAsync(IProgress<TestProgress>? progress = null, CancellationToken cancellation = default)
        {
            LastCall = "RunBufferbloatTest";
            LongJobStarted.TrySetResult();
            foreach (var step in TestSteps)
                progress?.Report(step);
            if (HoldLongJob is not null)
                await HoldLongJob.Task.WaitAsync(cancellation);
            return BufferbloatTested;
        }

        public static readonly DriverLatencyResult DriverLatencyTested = new(
            new DateTimeOffset(2026, 12, 9, 18, 10, 0, TimeSpan.Zero), DriverLatencyGrade.High, "nvlddmkm.sys held up the processor for 1.25 ms.")
        {
            Drivers =
            [
                new("nvlddmkm.sys", "NVIDIA Windows Kernel Mode Driver", 1.25, 0.09, 3120, 410, 14, 2),
                new("ndis.sys", null, 0.31, 0, 980, 0, 0, 0),
            ],
            HardFaults = 212,
        };

        public static readonly MousePollingResult MousePolled = new(
            new DateTimeOffset(2026, 12, 9, 18, 15, 0, TimeSpan.Zero), [new MouseRate("Logitech G502 HERO Gaming Mouse", 1000, 1987)]);

        public MousePollingResult? LastMousePolling { get; private set; }

        /// <summary>A spot test with every part filled in, so each one is seen to cross the pipe.</summary>
        public static readonly SpotTestResult SpotTested = new(true, "Run 6 goes again at the next press of the hotkey.",
            new SpotTest(Guid.Parse("2d9e8c80-5b7f-4dab-9b22-3c4d5e6f7a81"), @"C:\Riot Games\VALORANT\live\VALORANT.exe", "VALORANT",
                "gaming.game-mode-on", "Keep Game Mode on", NeedsRestart: false, new DateTimeOffset(2026, 12, 10, 19, 0, 0, TimeSpan.Zero),
                [
                    new SpotRun(1, SpotSide.Off) { WarmUp = true, RanAt = new DateTimeOffset(2026, 12, 10, 19, 2, 0, TimeSpan.Zero), AverageFps = 240.2, P1Fps = 151.4 },
                    .. Enumerable.Range(2, 5).Select(n => new SpotRun(n, n % 2 == 0 ? SpotSide.Off : SpotSide.On)
                    {
                        RanAt = new DateTimeOffset(2026, 12, 10, 19, 2 * n, 0, TimeSpan.Zero), AverageFps = 238.5 + n, P1Fps = 150.1 + n, Flagged = n == 6,
                    }),
                    new SpotRun(7, SpotSide.On),
                ])
            {
                Again = 6,
                Next = "Next: run 6 again, with the change off. Press the hotkey in the game to start it.",
                MakeTheChange = true,
                EndedAt = new DateTimeOffset(2026, 12, 10, 19, 20, 0, TimeSpan.Zero),
                Result = new SpotComparison(Verdict.Better, "Average FPS up, 1% lows about the same",
                    new(240.5, 240.5, 242.5, 243.5, 241.5, 243.5, -1.0, 3.0, 7.2, Verdict.NotEnoughPlay),
                    new(152.1, 152.1, 154.1, 155.1, 153.1, 155.1, -1.0, 3.0, 7.6, Verdict.NoClearDifference), 2, 2),
            });

        public IReadOnlyList<SpotTestChange> ListSpotTestChanges(string gameId)
        {
            LastCall = $"ListSpotTestChanges {gameId}";
            return
            [
                new("gaming.game-mode-on", "Keep Game Mode on", "Gaming", NeedsRestart: false),
                new("gaming.hags-on", "Turn on hardware-accelerated GPU scheduling (HAGS)", "Gaming · Graphics", NeedsRestart: true),
            ];
        }

        public SpotTestResult StartSpotTest(string gameId, string tweakId)
        {
            LastCall = $"StartSpotTest {gameId} {tweakId}";
            return SpotTested;
        }

        public async Task<SpotTestResult> RunSpotTestAsync(IProgress<SpotRunProgress>? progress = null, CancellationToken cancellation = default)
        {
            LastCall = "RunSpotTest";
            LongJobStarted.TrySetResult();
            progress?.Report(new(3, 7, SpotSide.On, WarmUp: false, Ended: false));
            if (HoldLongJob is not null)
                await HoldLongJob.Task.WaitAsync(cancellation);
            progress?.Report(new(3, 7, SpotSide.On, WarmUp: false, Ended: true));
            return SpotTested;
        }

        public SpotTestResult RunSpotTestAgain(string gameId, int run)
        {
            LastCall = $"RunSpotTestAgain {gameId} {run}";
            return SpotTested;
        }

        public SpotTestResult EndSpotTest()
        {
            LastCall = "EndSpotTest";
            return SpotTested;
        }

        public MousePollingResult SaveMousePolling(MousePollingResult result)
        {
            LastCall = "SaveMousePolling";
            LastMousePolling = result;
            return result with { Mice = [.. result.Mice, new MouseRate("Kept by the service", 500, 999)] };
        }

        public async Task<DriverLatencyResult> RunDriverLatencyTestAsync(IProgress<TestProgress>? progress = null, CancellationToken cancellation = default)
        {
            LastCall = "RunDriverLatencyTest";
            LongJobStarted.TrySetResult();
            progress?.Report(new(TestIds.DriverLatency, "Timing each driver", 60, 0));
            if (HoldLongJob is not null)
                await HoldLongJob.Task.WaitAsync(cancellation);
            return DriverLatencyTested;
        }

        public MeasuredGame? MeasuredGameFor(string exePath) => throw new NotSupportedException("The recorder's command never goes over the pipe.");

        public void SavePlaySession(PlaySession session, IReadOnlyList<float> frameTimesMs, PlayReadings? play = null) =>
            throw new NotSupportedException("The recorder's command never goes over the pipe.");

        public Task<SignInReading?> RecordBackgroundLoadAsync(DateTimeOffset signedInAt, CancellationToken cancellation = default) =>
            throw new NotSupportedException("This PC's readings are the service's own: they never go over the pipe.");

        public void RecordBoots() => throw new NotSupportedException("This PC's readings are the service's own: they never go over the pipe.");

        public IReadOnlyList<SearchResult> Search(string query)
        {
            LastCall = $"Search {query}";
            return
            [
                new(SearchResultKind.Tweak, "some.tweak", "Some tweak", Sections.Gaming, "Does a thing in one line."),
                new(SearchResultKind.RepairTool, RepairToolIds.SystemFiles, "Repair Windows system files", Sections.Repair, "Runs DISM, then SFC."),
                new(SearchResultKind.App, "Valve.Steam", "Steam", Sections.Apps, null),
            ];
        }

        public DriverReport GetDrivers() => new(
            [new InstalledGpu("NVIDIA GeForce RTX 4070", @"PCI\VEN_10DE&DEV_2786", GpuVendor.Nvidia, "591.74", "32.0.15.9174")],
            "A problem.");

        public DriverRequest? LastDriverRequest { get; private set; }

        private static readonly DriverOffer Offer = new(
            "617.42", DriverBranch.Studio, new Uri("https://us.download.nvidia.com/Windows/617.42/x.exe"),
            new DateTimeOffset(2026, 10, 1, 0, 0, 0, TimeSpan.Zero), "ab12");

        public DriverCheck CheckDriver(DriverRequest request)
        {
            LastDriverRequest = request;
            return new DriverCheck(true, "Newer.", GetDrivers().Gpus[0], Offer, true, "https://www.nvidia.com/en-us/drivers/");
        }

        public static readonly IReadOnlyList<DriverInstallProgress> DriverSteps =
        [
            new(DriverInstallStage.Downloading, "Downloading driver 617.42…"),
            new(DriverInstallStage.Installing, "Installing driver 617.42…"),
        ];

        public DriverInstallResult InstallDriver(DriverRequest request, IProgress<DriverInstallProgress>? progress = null)
        {
            LastDriverRequest = request;
            foreach (var step in DriverSteps)
                progress?.Report(step);
            HoldLikeALongJob();
            return new DriverInstallResult(true, RebootNeeded: true, "Restart to finish.", "617.42", "https://www.nvidia.com/en-us/drivers/");
        }

        public DriverCleanRequest? LastCleanRequest { get; private set; }
        public string? LastRestoredBackup { get; private set; }

        public DriverCleaningReport GetDriverCleaning() => new(
            [new DriverBackup("20261016-120000-Nvidia", GpuVendor.Nvidia, new DateTimeOffset(2026, 10, 16, 12, 0, 0, TimeSpan.Zero), ["nv_dispi.inf 32.0.15.9174"])],
            [new ProblemDriver("Samsung NVMe storage driver", "secnvme.sys", "3.3.0.2003", "Stops Valorant from launching.")],
            "DDU is a third-party tool.");

        public DriverCleanResult CleanDrivers(DriverCleanRequest request)
        {
            LastCleanRequest = request;
            HoldLikeALongJob();
            return new DriverCleanResult(true, RebootNeeded: true, "Cleaned.", "20261016-120000-Nvidia", "https://www.wagnardsoft.com/");
        }

        public DriverCleanResult RestoreDrivers(string backupId)
        {
            LastRestoredBackup = backupId;
            HoldLikeALongJob();
            return new DriverCleanResult(true, false, "Restored.", backupId);
        }

        private static readonly InstalledGame Game = new(
            "Counter-Strike 2", GameLauncher.Steam, @"C:\Steam\steamapps\common\Counter-Strike Global Offensive", @"C:\Steam\cs2.exe", [AntiCheat.FaceIt]);

        public IReadOnlyList<InstalledGame> ListGames() => [Game];

        public GameCommandResult AddGame(string exePath)
        {
            LastCall = $"AddGame {exePath}";
            return new GameCommandResult(true, "Added.", Game with { Launcher = GameLauncher.Manual });
        }

        public GameCommandResult RemoveGame(string exePath)
        {
            LastCall = $"RemoveGame {exePath}";
            return new GameCommandResult(true, "Removed.", null);
        }

        public static readonly GameProfile Profile = new(@"C:\Steam\cs2.exe")
        {
            TweakIds = ["gaming.game-mode-on", "gaming.high-performance-plan"],
            AppsToClose = [@"C:\Users\Aden\AppData\Local\Discord\Discord.exe"],
            Priority = GamePriority.High,
            RaiseTimerResolution = true,
            GpuTuning = [new("amd:0", new Dictionary<string, int> { [GpuControls.Voltage] = 1100, [GpuControls.MaxClock] = 2600 })],
            CpuTuning = new(new CpuTune(CurveOptimizer: -20, PptWatts: 120), Advanced: true),
            LowerBackgroundPriority = true,
            KeepOutOfEfficiencyMode = true,
            Cores = CoreChoice.VCache,
        };

        public CoreChoice ProfileCoreChoice() => CoreChoice.VCache;

        public IReadOnlyList<GameProfile> ListProfiles() => [Profile];

        public ProfileResult CheckProfile(GameProfile profile)
        {
            LastCall = $"CheckProfile {profile.ExePath} {profile.CpuTuning?.Tune.CurveOptimizer} {profile.GpuTuning.Single().Values[GpuControls.Voltage]}";
            return new ProfileResult(true, "This profile can be saved.", profile, ["CPU tuning: FACEIT blocks PawnIO (test)."]);
        }

        public ProfileResult SaveProfile(GameProfile profile)
        {
            LastCall = $"SaveProfile {profile.ExePath}";
            return new ProfileResult(true, "Saved.", profile, ["Game Mode: FACEIT in Counter-Strike 2 (test)."]);
        }

        public ProfileResult DeleteProfile(string exePath)
        {
            LastCall = $"DeleteProfile {exePath}";
            return new ProfileResult(true, "Deleted.", null, []);
        }

        public IReadOnlyList<ProfileNote> TakeProfileNotes() =>
            [
                new ProfileNote("S-1-5-21-test", ProfileNoteKind.Skipped, "Profile skipped", "cs2's profile was skipped."),
                new ProfileNote("S-1-5-21-test", ProfileNoteKind.Verdict, "New result in VALORANT", "Better after Game Mode.")
                {
                    GameId = @"C:\Riot Games\VALORANT\live\VALORANT.exe",
                },
                new ProfileNote("S-1-5-21-test", ProfileNoteKind.Problem, "Profile applied", "cs2 refused the priority change.")
                {
                    TweakId = "gaming.high-priority-at-launch",
                },
            ];

        public static readonly OnOffTestView OnOffTest = new(
            Guid.Parse("6f1c2b3a-0000-4000-8000-000000000129"), @"C:\Steam\cs2.exe", "Counter-Strike 2", "gaming.best-performance-power-mode",
            "Best performance power mode", new DateTimeOffset(2026, 11, 20, 18, 0, 0, TimeSpan.Zero), new ComparedPlay(3, 24), new ComparedPlay(2, 15))
        {
            Running = true,
            AboutSessions = 8,
        };

        public ProfileResult StartOnOffTest(string exePath, string tweakId)
        {
            LastCall = $"StartOnOffTest {exePath} {tweakId}";
            return new ProfileResult(true, "Started an on-off test.", Profile with { OnOffTest = new(OnOffTest.Id, tweakId, OnOffTest.StartedAt, WasOn: true) }, []);
        }

        public ProfileResult StopOnOffTest(string exePath)
        {
            LastCall = $"StopOnOffTest {exePath}";
            return new ProfileResult(true, "Stopped the on-off test.", Profile, []);
        }

        public IReadOnlyList<OnOffTestView> ListOnOffTests()
        {
            LastCall = "ListOnOffTests";
            return [OnOffTest];
        }

        // Service-side commands with no pipe request: on IEngine so the service reaches them through the seam.
        public GameProfile? ProfileFor(string exePath) => null;

        public ProfileRunResult StartProfile(string exePath, int processId) => new(true, "Started.", []);

        public ProfileRunResult StopProfile(string exePath) => new(true, "Stopped.", []);

        public ProfileRunResult RecoverTemporaryChanges() => new(true, "Nothing left behind.", []);

        public Task<CleanupReport?> RunWeeklyCleanupIfDueAsync(CancellationToken cancellation = default) =>
            Task.FromResult<CleanupReport?>(null);

        private static readonly GpuTuningView Gpu = new(
            "amd:0", "AMD Radeon RX 7800 XT", GpuVendor.Amd,
            [new TuningControl(GpuControls.MaxClock, "Max GPU clock", "MHz", 500, 3000, 5, 2500, 2600)],
            [AutoTuneKind.OverclockGpu, AutoTuneKind.UndervoltGpu],
            AtDefaults: false,
            RevertsAt: new DateTimeOffset(2026, 10, 16, 12, 0, 15, TimeSpan.Zero),
            Notice: "Waiting.");

        private static readonly GpuTuningView Nvidia = new(
            "nvidia:GPU-1234", "NVIDIA GeForce RTX 4070", GpuVendor.Nvidia,
            [new TuningControl(GpuControls.CoreClockOffset, "Core clock offset", "MHz", -500, 1000, 1, 0, 150)],
            [],
            AtDefaults: false,
            RevertsAt: null,
            Notice: null,
            Readouts: [new GpuReadout("Temperature", 61, "°C"), new GpuReadout("Power draw", 187, "W")]);

        public GpuTuningReport GetGpuTuning() => new([Gpu, IntelGpu, Nvidia], "A page note.");

        public TuningResult SetGpuTuning(string deviceId, IReadOnlyDictionary<string, int> values)
        {
            LastCall = $"SetGpuTuning {deviceId} " + string.Join(",", values.OrderBy(v => v.Key).Select(v => $"{v.Key}={v.Value}"));
            return new TuningResult(true, "Changed.", Gpu);
        }

        public TuningResult AutoTuneGpu(string deviceId, AutoTuneKind kind)
        {
            LastCall = $"AutoTuneGpu {deviceId} {kind}";
            return new TuningResult(true, "Changed.", Gpu);
        }

        public TuningResult ConfirmGpuTuning(string deviceId)
        {
            LastCall = $"ConfirmGpuTuning {deviceId}";
            return new TuningResult(true, "Kept.", Gpu);
        }

        public TuningResult RevertGpuTuning(string deviceId)
        {
            LastCall = $"RevertGpuTuning {deviceId}";
            return new TuningResult(true, "Put back.", Gpu);
        }

        private static readonly CpuTuningReport Cpu = new(
            true, "AMD Ryzen 7 7800X3D", CpuMaker.Amd,
            [new TuningControl(CpuControls.CurveOptimizer, "Curve Optimizer (all cores)", "counts", -15, 0, 1, 0, -10)],
            new CpuTune(CurveOptimizer: -10), new CpuTune(CurveOptimizer: -10, PptWatts: 120),
            new DateTimeOffset(2026, 10, 19, 12, 1, 0, TimeSpan.Zero), true, false, 1, false, false,
            new CpuTune(Pl1Watts: 125, Pl2Watts: 253), ["FACEIT's anti-cheat blocks PawnIO."], "A note.");

        public CpuTuningReport GetCpuTuning(bool advanced)
        {
            LastCall = $"GetCpuTuning {advanced}";
            return Cpu;
        }

        public CpuTuningResult SetCpuTuning(CpuTune tune, CpuTuningOptions options)
        {
            LastCall = $"SetCpuTuning {tune} {options}";
            return new CpuTuningResult(true, "Changed.", Cpu);
        }

        public CpuTuningResult ConfirmCpuTuning()
        {
            LastCall = "ConfirmCpuTuning";
            return new CpuTuningResult(true, "Kept.", Cpu);
        }

        public CpuTuningResult RevertCpuTuning()
        {
            LastCall = "RevertCpuTuning";
            return new CpuTuningResult(true, "Put back.", Cpu with { Active = null });
        }

        public CpuTuningResult ResetCpuTuning()
        {
            LastCall = "ResetCpuTuning";
            return new CpuTuningResult(true, "Reset.", Cpu with { Kept = null });
        }

        public CpuTuningResult RunCpuStressTest(CancellationToken cancellation = default)
        {
            LastCall = "RunCpuStressTest";
            HoldLikeALongJob();
            return new CpuTuningResult(false, "Core 3 returned a wrong result.", Cpu);
        }

        public CpuTuningResult SetCpuAutoApply(bool on)
        {
            LastCall = $"SetCpuAutoApply {on}";
            return new CpuTuningResult(true, "On.", Cpu with { AutoApply = on });
        }

        private static readonly PawnIoReport PawnIo = new(
            true, true, "2.0.1", "FACEIT's anti-cheat blocks PawnIO.", ["Counter-Strike 2"], "PawnIO 2.0.1 is installed.");

        public PawnIoReport GetPawnIo() => PawnIo;

        public PawnIoResult InstallPawnIo(bool acceptFaceitWarning)
        {
            LastCall = $"InstallPawnIo {acceptFaceitWarning}";
            HoldLikeALongJob();
            return new PawnIoResult(true, "Installed PawnIO 2.0.1.", PawnIo, RebootNeeded: true);
        }

        public PawnIoResult UninstallPawnIo()
        {
            LastCall = "UninstallPawnIo";
            HoldLikeALongJob();
            return new PawnIoResult(true, "Uninstalled PawnIO.", PawnIo with { Installed = false, Version = null });
        }

        public SensorReport GetSensors() => new(
            [
                new SensorView(SensorIds.CpuTemperature, "CPU temperature", SensorKind.Temperature, 61.5, "°C", "PawnIO"),
                new SensorView("gpu0.clock", "GPU clock", SensorKind.Clock, 2610, "MHz", "NVIDIA NVML"),
            ],
            FromPawnIo: true,
            Note: null);

        public TuningResult ResetGpuTuning(string deviceId)
        {
            LastCall = $"ResetGpuTuning {deviceId}";
            return new TuningResult(true, "Reset.", Gpu with { AtDefaults = true, RevertsAt = null });
        }

        public TuningResult AcceptGpuWarning(string deviceId)
        {
            LastCall = $"AcceptGpuWarning {deviceId}";
            return new TuningResult(true, "Unlocked.", IntelGpu with { Locked = false });
        }

        private static readonly GpuTuningView IntelGpu = new(
            "intel:0", "Intel Arc A770", GpuVendor.Intel,
            [new TuningControl(GpuControls.ClockOffset, "GPU clock offset", "MHz", 0, 250, 1, 0, 0)],
            [],
            AtDefaults: true,
            RevertsAt: null,
            Notice: null,
            Warning: "Overclocking may damage your GPU.",
            Locked: true);

        public CommandResult UndoTweak(string tweakId)
        {
            LastCall = $"UndoTweak {tweakId}";
            return new CommandResult(false, "Nothing to undo.", View with { State = TweakState.Off });
        }

        public CommandResult UndoChange(Guid changeId)
        {
            LastCall = $"UndoChange {changeId}";
            return new CommandResult(true, "Turned off.", View with { State = TweakState.Off, CanUndo = false });
        }

        public RestoreResult RestoreEverything()
        {
            LastCall = "RestoreEverything";
            return new RestoreResult(false, "Put back 1 of 2 changes.",
            [
                new(Change, "Some tweak", true, "Turned off."),
                new(Guid.Empty, "Other tweak", false, "Something else changed it since."),
            ]);
        }

        private static readonly StartupItemView StartupItem = new(
            "run:HKCU:Discord", "Discord", StartupSource.RunKey, @"HKCU\Software\Microsoft\Windows\CurrentVersion\Run",
            @"""C:\Discord\Update.exe"" --processStart Discord.exe", "Discord Inc.", SignatureStatus.Signed, StartupImpact.High,
            Enabled: false, CanSwitch: true, CanDelete: true)
        {
            CanUndo = true,
            Note = "A note.",
        };

        public IReadOnlyList<StartupItemView> ListStartupItems() => [StartupItem];

        public StartupCommandResult SetStartupItemEnabled(string itemId, bool enabled)
        {
            LastCall = $"SetStartupItemEnabled {itemId} {enabled}";
            return new StartupCommandResult(true, "Turned off.", StartupItem);
        }

        public IReadOnlyList<StartupItemView> CheckNewStartupItems()
        {
            LastCall = "CheckNewStartupItems";
            return [StartupItem with { Enabled = true }];
        }

        public StartupCommandResult DeleteStartupItem(string itemId, bool confirmDestructive)
        {
            LastCall = $"DeleteStartupItem {itemId} {confirmDestructive}";
            return new StartupCommandResult(true, "Deleted.", null);
        }
        private static readonly UpdateRunStatus UpdateStatus = new(
            UpdatePhase.Finished, "Installed 1 of 2 updates. Restart to finish installing.", 1, 2, null, RebootRequired: true,
            Installed: ["2026-10 Cumulative Update"], NotInstalled: ["Defender update"], Skipped: ["NVIDIA - Display"]);

        public UpdateRunStatus StartWindowsUpdate()
        {
            LastCall = "StartWindowsUpdate";
            return UpdateStatus with { Phase = UpdatePhase.Installing, Current = "2026-10 Cumulative Update" };
        }

        public UpdateRunStatus GetWindowsUpdateStatus() => UpdateStatus;

        public IReadOnlyList<ChangeView> ListHistory() =>
        [
            new(Change, "some.tweak", "Some tweak", new DateTimeOffset(2026, 10, 16, 9, 0, 0, TimeSpan.FromHours(2)),
                ChangeState.Undone, new DateTimeOffset(2026, 10, 16, 9, 5, 0, TimeSpan.FromHours(2)), CanUndo: false),
            new(Guid.Parse("7d4f8a2e-55b1-4c3e-9a0d-2f6e1b8c9d04"), "some.destructive", "Some destructive tweak",
                new DateTimeOffset(2026, 10, 16, 9, 10, 0, TimeSpan.FromHours(2)), ChangeState.Applied, null, CanUndo: false)
            {
                Destructive = true,
            },
        ];

        /// <summary>When set, a long job (a repair, a clean, a driver install…) runs until this is set too.</summary>
        public TaskCompletionSource? HoldLongJob { get; set; }

        /// <summary>Set once a long job is running, holding the long-running lane.</summary>
        public TaskCompletionSource LongJobStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>For the long jobs IEngine runs synchronously: marks one running, then holds it like a repair.</summary>
        private void HoldLikeALongJob()
        {
            LongJobStarted.TrySetResult();
            // Bounded, so a failed test can't leave the server waiting for ever.
            if (HoldLongJob is { } hold && !hold.Task.Wait(TimeSpan.FromSeconds(30)))
                throw new TimeoutException("The test never let the long job finish.");
        }

        public static readonly IReadOnlyList<RepairProgress> RepairSteps =
        [
            new("some.repair", 1, 2, "First", null, null),
            new("some.repair", 1, 2, "First", 42.5, "[=== 42.5% ===]"),
            new("some.repair", 2, 2, "Second", null, "Done with it."),
        ];

        public static readonly RepairResult Repaired = new(
            "some.repair", true, "Done. Restart the PC to finish.\n• First: ok", true, "some.follow-up", @"C:\logs\repair.log", "the log");

        public IReadOnlyList<RepairToolView> ListRepairTools() =>
        [
            new("some.repair", Sections.Repair, "Some repair", "Repairs a thing.", ["Run thing.exe /fix"], RestartNeed.Restart,
                "Needs a restart.", "Are you sure?", IsFollowUp: false, Available: false, "Not on this PC.") { RunTime = "1–5 min" },
        ];

        public static readonly IReadOnlyList<CleanupProgress> CleanupSteps =
        [
            new(CleanupPhase.Scanning, "cleanup.temp", "Temporary files", 1, 2),
            new(CleanupPhase.Cleaning, "cleanup.recycle-bin", "Recycle Bin", 2, 2),
        ];

        public static readonly CleanupScan Scan = new(
        [
            new("cleanup.temp", "Temporary files", "Deletes leftovers.", CleanupKind.Safe, null, 3_500, 3, [@"C:\Windows\Temp"], null, Ticked: true),
            new("cleanup.component-store", "ResetBase", "DISM.", CleanupKind.Destructive, "Can't uninstall updates.", null, 0, [], "Busy.", Ticked: false),
        ]);

        public static readonly CleanupReport Cleaned = new(false, "Freed 3 KB.", 3_500,
        [
            new("cleanup.temp", "Temporary files", true, 3_500, 3, 1, "Freed 3 KB. 1 in use were left alone."),
            new("cleanup.recycle-bin", "Recycle Bin", false, 0, 0, 0, "Couldn't clean this."),
        ]);

        private CleanupSchedule _schedule = new(false, new DateTimeOffset(2026, 10, 9, 3, 0, 0, TimeSpan.Zero));

        public Task<CleanupScan> ScanCleanupAsync(IProgress<CleanupProgress>? progress = null, CancellationToken cancellation = default)
        {
            LastCall = "ScanCleanup";
            foreach (var p in CleanupSteps)
                progress?.Report(p);
            return Task.FromResult(Scan);
        }

        public async Task<CleanupReport> CleanAsync(IReadOnlyList<string> categoryIds, bool confirmDestructive, IProgress<CleanupProgress>? progress = null, CancellationToken cancellation = default)
        {
            LastCall = $"Clean {string.Join(",", categoryIds)} {confirmDestructive}";
            LongJobStarted.TrySetResult();
            foreach (var p in CleanupSteps)
                progress?.Report(p);
            if (HoldLongJob is not null)
                await HoldLongJob.Task.WaitAsync(cancellation);
            return Cleaned;
        }

        public static readonly Drift.DriftReport DriftFound = new(
            Drift.DriftCheckKind.Full, "26200.1",
            [new("debloat.remove-copilot", "Remove Copilot", Drift.DriftKind.AppReturned, ["Uninstall Copilot"], false, false)],
            [new("debloat.start-recommendations-off", "Start recommendations", Drift.DriftKind.SettingChanged, ["Set it"], false, false)],
            [new("privacy.remove-recall", "Remove Recall", "Gone.")],
            "Windows undid 1 change: Remove Copilot. Re-apply it?");

        public static readonly Drift.ReapplyResult Reapplied = new(true, "Re-applied 1 change.",
            [new("debloat.remove-copilot", "Remove Copilot", true, "Re-applied.")]);

        private Drift.DriftSettings _driftSettings = new(false);

        public Drift.DriftReport CheckDrift() => DriftFound;

        /// <summary>A count the service could have reached, more than a whole number holds.</summary>
        public const long DriverChanges = 5_000_000_000;

        public long DriverSettingsChanges() => DriverChanges;

        public Drift.ReapplyResult ReapplyDrift(IReadOnlyList<string>? tweakIds, bool confirmDestructive = false)
        {
            LastCall = $"ReapplyDrift {(tweakIds is null ? "<all>" : string.Join(",", tweakIds))} {confirmDestructive}";
            return Reapplied;
        }

        public Drift.DriftSettings GetDriftSettings() => _driftSettings;

        public Drift.DriftSettings SetAutoReapply(bool enabled) => _driftSettings = new(enabled);

        public CleanupSchedule GetCleanupSchedule() => _schedule;

        public CleanupSchedule SetWeeklyCleanup(bool enabled)
        {
            LastCall = $"SetWeeklyCleanup {enabled}";
            return _schedule = _schedule with { WeeklyEnabled = enabled };
        }

        public async Task<RepairResult> RunRepairAsync(string toolId, bool confirmed, IProgress<RepairProgress>? progress = null, CancellationToken cancellation = default)
        {
            LastCall = $"RunRepair {toolId} {confirmed}";
            LongJobStarted.TrySetResult();
            foreach (var p in RepairSteps)
                progress?.Report(p);
            if (HoldLongJob is not null)
                await HoldLongJob.Task.WaitAsync(cancellation);
            return Repaired;
        }
    }
}
