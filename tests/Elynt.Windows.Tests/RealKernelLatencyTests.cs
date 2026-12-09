using System.Net;
using System.Net.Sockets;
using System.Security.Principal;
using Elynt.Core.Checks;
using Elynt.Core.Connection;

namespace Elynt.Windows.Tests;

/// <summary>
/// The driver latency test's real kernel trace: DPC and interrupt events read from the app's own session with each
/// routine's driver named, beside the play sessions' network session. Beside PresentMon and LatencyMon, and the event
/// layouts on a real PC's drivers, are checked on a real PC.
/// </summary>
public sealed class RealKernelLatencyTests
{
    public RealKernelLatencyTests()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Needs Windows' kernel events.");
        Assert.SkipUnless(new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator),
            "A kernel trace session needs admin rights, as the service has.");
    }

    [Fact(Timeout = 30_000)]
    public async Task DPCs_are_timed_and_named_by_their_driver_and_the_trace_can_start_again_after_stopping()
    {
        var ct = TestContext.Current.CancellationToken;
        var events = new KernelLatencyEvents();
        for (var run = 0; run < 2; run++)
        {
            var dpcs = new List<KernelLatencyEvent>();
            using (events.Start(e =>
                   {
                       if (e.Kind == KernelEventKind.Dpc)
                           lock (dpcs)
                               dpcs.Add(e);
                   }))
            {
                // Every PC runs DPCs all the time (the clock, the disk, the network); buffers reach the reader each second.
                while (Count(dpcs) < 20)
                    await Task.Delay(200, ct);
            }

            lock (dpcs)
            {
                Assert.All(dpcs, dpc => Assert.InRange(dpc.Microseconds, 0, 100_000));
                Assert.Contains(dpcs, dpc => dpc.Driver is { } driver &&
                    (driver.File.EndsWith(".sys", StringComparison.OrdinalIgnoreCase) || driver.File.Equals("ntoskrnl.exe", StringComparison.OrdinalIgnoreCase)));
            }
        }
    }

    [Fact(Timeout = 30_000)]
    public async Task The_trace_runs_beside_the_play_sessions_network_session()
    {
        var ct = TestContext.Current.CancellationToken;
        var dpcs = new List<KernelLatencyEvent>();
        var packet = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var listener = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var port = ((IPEndPoint)listener.Client.LocalEndPoint!).Port;

        using (new KernelNetworkEvents().Start(p =>
               {
                   if (p.ProcessId == Environment.ProcessId && p.RemotePort == port)
                       packet.TrySetResult();
               }))
        using (new KernelLatencyEvents().Start(e =>
               {
                   lock (dpcs)
                       dpcs.Add(e);
               }))
        {
            using var sender = new UdpClient();
            while (!packet.Task.IsCompleted || Count(dpcs) == 0)
            {
                await sender.SendAsync(new byte[64], new IPEndPoint(IPAddress.Loopback, port), ct);
                await Task.Delay(200, ct);
            }
        }
    }

    private static int Count(List<KernelLatencyEvent> events)
    {
        lock (events)
            return events.Count;
    }
}
