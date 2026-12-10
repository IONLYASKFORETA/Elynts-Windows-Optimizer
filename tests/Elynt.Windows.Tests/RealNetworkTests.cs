using System.Diagnostics;
using System.Management;
using System.Net;
using System.Net.Sockets;
using System.Security.Principal;
using Elynt.Core.Connection;

namespace Elynt.Windows.Tests;

/// <summary>
/// The connection check's real adapters: Windows' ping, the routing table, and the kernel network events read from the
/// app's own trace session. Pinging a real server, and the session beside PresentMon in a real game, are checked on a
/// real PC.
/// </summary>
public sealed class RealNetworkTests
{
    public RealNetworkTests() => Assert.SkipUnless(OperatingSystem.IsWindows(), "Needs Windows' own network stack.");

    [Fact(Timeout = 30_000)]
    public async Task A_ping_to_this_pc_is_answered_and_timed()
    {
        var answer = await new WindowsPinger().PingAsync(IPAddress.Loopback, 128, TimeSpan.FromSeconds(1), TestContext.Current.CancellationToken);

        Assert.Equal((PingOutcome.Reply, IPAddress.Loopback), (answer.Outcome, answer.From));
        Assert.InRange(answer.RoundTripMs, 0, 1000);
    }

    [Fact]
    public void The_router_is_read_from_the_routing_table_without_failing()
    {
        var gateway = new WindowsNetworkInterfaces().DefaultGateway();

        if (gateway is not null)
            Assert.False(IPAddress.IsLoopback(gateway));
    }

    [Fact]
    public void The_adapters_are_read_from_Windows_interface_table_as_dotnet_names_them_and_only_one_carries_internet()
    {
        var adapters = new WindowsNetworkInterfaces().Adapters();

        // Read at the right places in each row: every adapter .NET lists is there under its own name, of the same kind.
        // A filter layered on an adapter (.NET lists it as "<adapter>-<filter>-0000") isn't an adapter, so it's left out.
        var listed = System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces();
        Assert.NotEmpty(listed);
        foreach (var adapter in listed.Where(a => !System.Text.RegularExpressions.Regex.IsMatch(a.Description, @"-\d{4}$")))
        {
            var read = adapters.FirstOrDefault(a => a.Name == adapter.Description);
            Assert.True(read is not null, $"{adapter.Description} wasn't read from the interface table.");
            if (adapter.NetworkInterfaceType == System.Net.NetworkInformation.NetworkInterfaceType.Wireless80211)
                Assert.Equal(NetworkMedium.WiFi, read.Medium);
            if (adapter.NetworkInterfaceType == System.Net.NetworkInformation.NetworkInterfaceType.Loopback)
                Assert.False(read.Physical);
        }
        Assert.InRange(adapters.Count(a => a.CarriesInternet), 0, 1);
    }

    [Fact(Timeout = 30_000)]
    public async Task The_kernel_network_session_reads_this_processs_own_packets_and_can_start_again_after_stopping()
    {
        Assert.SkipUnless(new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator),
            "A kernel trace session needs admin rights, as the service has.");
        var ct = TestContext.Current.CancellationToken;
        var events = new KernelNetworkEvents();
        var seen = new TaskCompletionSource<NetworkPacket>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var listener = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var port = ((IPEndPoint)listener.Client.LocalEndPoint!).Port;

        using (events.Start(p =>
               {
                   if (p is { Protocol: PacketProtocol.Udp, Direction: PacketDirection.Sent } && p.ProcessId == Environment.ProcessId && p.RemotePort == port)
                       seen.TrySetResult(p);
               }))
        {
            using var sender = new UdpClient();
            // Buffers reach the reader at least once a second; keep sending until one does.
            while (!seen.Task.IsCompleted)
            {
                await sender.SendAsync(new byte[64], new IPEndPoint(IPAddress.Loopback, port), ct);
                await Task.WhenAny(seen.Task, Task.Delay(200, ct));
            }
        }

        var packet = await seen.Task;
        Assert.Equal(IPAddress.Loopback, packet.Remote);
        Assert.InRange(packet.At, DateTimeOffset.Now.AddMinutes(-1), DateTimeOffset.Now.AddMinutes(1));
        // Stopped cleanly: the app's session name is free for the next game.
        using (events.Start(_ => { }))
        {
        }
    }

    [Fact]
    public void A_running_program_is_named_from_its_exe_and_one_that_has_closed_isnt()
    {
        var events = new KernelNetworkEvents();
        int closed;
        using (var child = Process.Start(new ProcessStartInfo("cmd.exe", "/c exit") { CreateNoWindow = true, UseShellExecute = false })!)
        {
            child.WaitForExit();
            closed = child.Id;
        }

        var self = events.ProgramOf(Environment.ProcessId);
        var system = events.ProgramOf(4);

        Assert.Equal(Environment.ProcessPath, self?.ExePath, ignoreCase: true);
        Assert.Empty(self!.Services);
        Assert.Equal((null, "Windows"), (system?.ExePath, system?.Description));
        Assert.Null(events.ProgramOf(closed));
    }

    [Fact]
    public void A_service_host_is_named_with_the_services_windows_lists_in_it()
    {
        Assert.SkipUnless(new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator),
            "Reading a service's process needs admin rights, as the service has.");
        // The Windows Event Log always runs, in a Service Host of its own or shared.
        using var searcher = new ManagementObjectSearcher("SELECT ProcessId FROM Win32_Service WHERE Name = 'EventLog'");
        using var found = searcher.Get();
        var host = Convert.ToInt32(found.Cast<ManagementObject>().Single()["ProcessId"], System.Globalization.CultureInfo.InvariantCulture);

        var program = new KernelNetworkEvents().ProgramOf(host);

        Assert.Equal("svchost.exe", Path.GetFileName(program?.ExePath), ignoreCase: true);
        Assert.Contains(program!.Services, service => service.Name.Equals("EventLog", StringComparison.OrdinalIgnoreCase) && service.DisplayName.Length > 0);
    }
}
