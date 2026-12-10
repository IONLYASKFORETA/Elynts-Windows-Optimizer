using System.Buffers.Binary;
using System.Diagnostics;
using System.Management;
using System.Net;
using System.Net.NetworkInformation;
using Elynt.Core.Connection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Elynt.Windows;

/// <summary>
/// Every program's TCP and UDP packets, from Windows' kernel network events in the app's own trace session
/// ("ElyntNetwork"): the feed Resource Monitor's network view reads. It is operating-system telemetry and reads nothing
/// inside any program. Each event is passed on as it is read; none is kept. Each packet's program is named from its
/// .exe's own description and, for a Service Host, the services Windows lists in it.
/// </summary>
public sealed class KernelNetworkEvents(ILogger? logger = null) : INetworkEvents
{
    /// <summary>The trace session's name, the app's own.</summary>
    public const string SessionName = "ElyntNetwork";

    // The kernel's classic event classes for TCP/IP and UDP/IP.
    private static readonly Guid TcpIp = new("9a280ac0-c8e0-11d1-84e2-00c04fb998a2");
    private static readonly Guid UdpIp = new("bf3a50c5-a9c9-4988-a005-2df0b7c80f80");

    // Their event types for a packet sent and received, over IPv4 and IPv6.
    private const byte SendV4 = 10;
    private const byte ReceiveV4 = 11;
    private const byte SendV6 = 26;
    private const byte ReceiveV6 = 27;

    private readonly ILogger _log = logger ?? NullLogger.Instance;

    public INetworkCapture Start(Action<NetworkPacket> packet)
    {
        var local = LocalAddresses();
        var session = new KernelTraceSession(SessionName, KernelTraceSession.NetworkFlag, record => Read(record, local, packet), _log);
        _log.LogInformation("Started reading kernel network events");
        return new Capture(session);
    }

    /// <summary>
    /// One packet event: the process, its size, both addresses and ports (ports in network order), then fields this
    /// doesn't need. The remote end is the destination, unless that is one of this PC's own addresses.
    /// </summary>
    private static unsafe void Read(EventRecord record, HashSet<IPAddress> local, Action<NetworkPacket> packet)
    {
        var protocol = record.ProviderId == TcpIp ? PacketProtocol.Tcp
            : record.ProviderId == UdpIp ? PacketProtocol.Udp
            : (PacketProtocol?)null;
        if (protocol is null)
            return;
        (int AddressBytes, PacketDirection Direction)? kind = record.Opcode switch
        {
            SendV4 => (4, PacketDirection.Sent),
            ReceiveV4 => (4, PacketDirection.Received),
            SendV6 => (16, PacketDirection.Sent),
            ReceiveV6 => (16, PacketDirection.Received),
            _ => null,
        };
        if (kind is not { } k || record.UserDataLength < 12 + 2 * k.AddressBytes)
            return;

        var data = new ReadOnlySpan<byte>(record.UserData, record.UserDataLength);
        var processId = BinaryPrimitives.ReadInt32LittleEndian(data);
        var bytes = BinaryPrimitives.ReadInt32LittleEndian(data[4..]);
        var destination = new IPAddress(data.Slice(8, k.AddressBytes));
        var source = new IPAddress(data.Slice(8 + k.AddressBytes, k.AddressBytes));
        var ports = 8 + 2 * k.AddressBytes;
        var destinationPort = BinaryPrimitives.ReadUInt16BigEndian(data[ports..]);
        var sourcePort = BinaryPrimitives.ReadUInt16BigEndian(data[(ports + 2)..]);

        var remoteIsSource = local.Contains(destination) && !local.Contains(source);
        packet(new NetworkPacket(
            processId,
            remoteIsSource ? source : destination,
            remoteIsSource ? sourcePort : destinationPort,
            bytes,
            k.Direction,
            protocol.Value,
            DateTimeOffset.FromFileTime(record.TimeStamp)));
    }

    /// <summary>This PC's own addresses on every adapter, read as a capture starts.</summary>
    private static HashSet<IPAddress> LocalAddresses()
    {
        try
        {
            return [.. NetworkInterface.GetAllNetworkInterfaces().SelectMany(n => n.GetIPProperties().UnicastAddresses).Select(u => u.Address)];
        }
        catch (NetworkInformationException)
        {
            return [];
        }
    }

    public NetworkProgram? ProgramOf(int processId)
    {
        // The Idle and System processes have no .exe: the kernel's own traffic, such as file sharing.
        if (processId is 0 or 4)
            return new NetworkProgram(null, "Windows", []);
        if (WindowsProcesses.ImagePath(processId) is not { } path)
            return null;
        var services = string.Equals(Path.GetFileName(path), "svchost.exe", StringComparison.OrdinalIgnoreCase) ? ServicesIn(processId) : [];
        return new NetworkProgram(path, Description(path), services);
    }

    /// <summary>The .exe's own description, as Task Manager shows it ("Microsoft OneDrive"); null when it has none.</summary>
    private static string? Description(string path)
    {
        try
        {
            return FileVersionInfo.GetVersionInfo(path).FileDescription is { Length: > 0 } description ? description : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>The services Windows lists as running in a Service Host (WMI's Win32_Service); none when it can't say.</summary>
    private IReadOnlyList<HostedService> ServicesIn(int processId)
    {
        try
        {
            using var searcher = new ManagementObjectSearcher($"SELECT Name, DisplayName FROM Win32_Service WHERE ProcessId = {processId}");
            using var found = searcher.Get();
            return [.. found.Cast<ManagementObject>().Select(service =>
            {
                using (service)
                {
                    var name = service["Name"] as string ?? "";
                    return new HostedService(name, service["DisplayName"] as string ?? name);
                }
            }).Where(service => service.Name.Length > 0).OrderBy(service => service.Name, StringComparer.OrdinalIgnoreCase)];
        }
        catch (Exception ex) when (ex is ManagementException or System.Runtime.InteropServices.COMException or UnauthorizedAccessException)
        {
            _log.LogWarning(ex, "Couldn't list the services in Service Host process {ProcessId}", processId);
            return [];
        }
    }

    private sealed class Capture(KernelTraceSession session) : INetworkCapture
    {
        public void Dispose() => session.Dispose();
    }
}
