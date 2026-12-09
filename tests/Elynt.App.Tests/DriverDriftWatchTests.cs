using System.IO.Pipes;
using Elynt.App.ViewModels;
using Elynt.Core;
using Elynt.Core.Drivers;
using Elynt.Core.Ipc;
using Elynt.Core.Journal;
using Elynt.Core.Tests;
using Elynt.Core.Tweaks;

namespace Elynt.App.Tests;

/// <summary>
/// The window's live look at AMD's driver settings, over a real pipe to an engine on fake ADLX: when ADLX reports a
/// change, the window checks for drift straight away and has a tray note only for something it hadn't listed yet.
/// </summary>
public sealed class DriverDriftWatchTests : IAsyncLifetime
{
    private readonly string _pipeName = $"elynt-test-{Guid.NewGuid():N}";
    private readonly CancellationTokenSource _stop = new();
    private readonly FakeAdlx3dSettings _amd = new();
    private readonly Engine _engine;
    private Task _server = Task.CompletedTask;
    private EnginePipeClient _client = null!;

    public DriverDriftWatchTests() =>
        _engine = new Engine(
            Catalogue.Default,
            new SystemAdapters(new FakeRegistry(), new FakeSystemInfo { Hardware = HardwareTraits.AmdGpu | HardwareTraits.AmdCpu })
            {
                DriverSettings = [new AmdDriverSettings(_amd)],
            },
            new ChangeJournal(new InMemoryJournalStore()),
            "S-1-5-21-test");

    public async ValueTask InitializeAsync()
    {
        var server = new EnginePipeServer(
            () => new NamedPipeServerStream(_pipeName, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte, PipeOptions.Asynchronous),
            _ => _engine,
            new FakeAdministratorCheck());
        _server = server.RunAsync(_stop.Token);
        _client = await EnginePipeClient.ConnectAsync(_pipeName, cancellation: TestContext.Current.CancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        await _client.DisposeAsync();
        await _stop.CancelAsync();
        await _server;
    }

    private DriftViewModel Drift() => new(() => _client, _ => true, () => Task.CompletedTask);

    private static Task<Core.Drift.DriftReport?> Look(DriftViewModel drift, CancellationToken cancellation) =>
        drift.CheckAfterDriverChangeAsync().WaitAsync(cancellation);

    [Fact(Timeout = 10_000)]
    public async Task The_first_look_only_takes_note_and_no_change_means_no_drift_check()
    {
        var cancellation = TestContext.Current.CancellationToken;
        _engine.Apply(AmdDriverTweaks.AntiLagOn.Id);
        _amd.SetInAmdSoftware(AmdAdlxSettings.Chill, enabled: true);
        var drift = Drift();

        Assert.Null(await Look(drift, cancellation));
        Assert.Null(await Look(drift, cancellation));
        Assert.False(drift.HasDrift);
    }

    [Fact(Timeout = 10_000)]
    public async Task A_change_in_AMD_Software_lists_the_drift_straight_away_with_one_tray_note()
    {
        var cancellation = TestContext.Current.CancellationToken;
        _engine.Apply(AmdDriverTweaks.AntiLagOn.Id);
        var drift = Drift();
        await Look(drift, cancellation);

        _amd.SetInAmdSoftware(AmdAdlxSettings.Chill, enabled: true);
        var report = await Look(drift, cancellation);

        Assert.NotNull(report);
        Assert.Equal([AmdDriverTweaks.AntiLagOn.Name], drift.Items.Select(i => i.Name));

        // Another change in AMD Software finds the same drift, already listed: no second note.
        _amd.SetInAmdSoftware(AmdAdlxSettings.FrameRateTargetControl, enabled: true, 90);

        Assert.Null(await Look(drift, cancellation));
        Assert.Equal([AmdDriverTweaks.AntiLagOn.Name], drift.Items.Select(i => i.Name));
    }

    [Fact(Timeout = 10_000)]
    public async Task The_apps_own_change_fires_ADLXs_event_but_finds_nothing_to_tell()
    {
        var cancellation = TestContext.Current.CancellationToken;
        var drift = Drift();
        await Look(drift, cancellation);

        await _client.ApplyAsync(AmdDriverTweaks.EnhancedSyncOn.Id, cancellation: cancellation);

        Assert.Null(await Look(drift, cancellation));
        Assert.False(drift.HasDrift);
    }
}
