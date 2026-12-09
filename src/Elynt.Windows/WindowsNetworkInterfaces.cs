using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using Elynt.Core.Connection;

namespace Elynt.Windows;

/// <summary>
/// The PC's network adapters, from .NET's view of them and Windows' interface table. The router is the gateway of the
/// adapter Windows would send internet traffic through (the routing table's choice), so a second adapter or a VPN
/// doesn't mislead it. Nothing here asks for Wi-Fi details (WlanQueryInterface), which since Windows 11 24H2 need
/// location permission and can raise a prompt.
/// </summary>
public sealed partial class WindowsNetworkInterfaces : INetworkInterfaces
{
    /// <summary>
    /// A public address, only looked up in the routing table to find the adapter internet traffic leaves through.
    /// Nothing is sent to it.
    /// </summary>
    private static readonly uint InternetAddress = BitConverter.ToUInt32(IPAddress.Parse("8.8.8.8").GetAddressBytes());

    public IPAddress? DefaultGateway()
    {
        var adapters = NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up
                && n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel))
            .ToList();
        var used = GetBestInterface(InternetAddress, out var index) == 0
            ? adapters.FirstOrDefault(n => n.Supports(NetworkInterfaceComponent.IPv4) && n.GetIPProperties().GetIPv4Properties()?.Index == index)
            : null;
        // IPv4 first: a home router answers ping there, and its IPv6 gateway is a link-local address.
        return (used is null ? adapters : [used])
            .SelectMany(n => n.GetIPProperties().GatewayAddresses.Select(g => g.Address))
            .Where(a => !a.Equals(IPAddress.Any) && !a.Equals(IPAddress.IPv6Any))
            .OrderBy(a => a.AddressFamily == AddressFamily.InterNetwork ? 0 : 1)
            .FirstOrDefault();
    }

    /// <summary>
    /// Every interface in Windows' interface table (GetIfTable2), but the filter drivers' copies of real adapters.
    /// Physical means a hardware interface with a connector: Hyper-V's vEthernet, VPNs, Docker and Bluetooth's network
    /// also call themselves Ethernet, and none of them has a connector.
    /// </summary>
    public unsafe IReadOnlyList<NetworkAdapterReading> Adapters()
    {
        uint? internet = GetBestInterface(InternetAddress, out var best) == 0 ? best : null;
        var error = GetIfTable2(out var table);
        if (error != 0)
            throw new InvalidOperationException($"Windows didn't list the network adapters (error {error}).");
        try
        {
            var count = *(uint*)table;
            // The rows start after the count, aligned for their 64-bit fields.
            var rows = (MibIfRow2*)(table + 8);
            var adapters = new List<NetworkAdapterReading>();
            for (var i = 0; i < count; i++)
            {
                var row = rows[i];
                if ((row.Flags & FilterInterface) != 0)
                    continue;
                adapters.Add(new(
                    new string(row.Description),
                    Medium(row.Type, row.PhysicalMediumType),
                    Physical: (row.Flags & (HardwareInterface | ConnectorPresent)) == (HardwareInterface | ConnectorPresent),
                    Connected: row.MediaConnectState == MediaConnectStateConnected,
                    CarriesInternet: row.InterfaceIndex == internet));
            }
            return adapters;
        }
        finally
        {
            FreeMibTable(table);
        }
    }

    /// <summary>
    /// Wi-Fi by its IANA interface type; Ethernet by its type, unless the medium underneath is something else that
    /// borrows Ethernet's type (Bluetooth's network, mobile broadband).
    /// </summary>
    private static NetworkMedium Medium(uint type, int physicalMedium) => type switch
    {
        IfTypeIeee80211 => NetworkMedium.WiFi,
        IfTypeEthernet when physicalMedium is PhysicalMediumUnspecified or PhysicalMedium8023 => NetworkMedium.Ethernet,
        _ => NetworkMedium.Other,
    };

    // IANA interface types (ipifcons.h).
    private const uint IfTypeEthernet = 6;
    private const uint IfTypeIeee80211 = 71;

    // NDIS_PHYSICAL_MEDIUM (ntddndis.h).
    private const int PhysicalMediumUnspecified = 0;
    private const int PhysicalMedium8023 = 14;

    // MIB_IF_ROW2.InterfaceAndOperStatusFlags, a byte of bit fields.
    private const byte HardwareInterface = 1 << 0;
    private const byte FilterInterface = 1 << 1;
    private const byte ConnectorPresent = 1 << 2;

    // NET_IF_MEDIA_CONNECT_STATE.
    private const int MediaConnectStateConnected = 1;

    /// <summary>The parts of netioapi.h's MIB_IF_ROW2 the Wi-Fi check reads, at their offsets in its 1,352 bytes.</summary>
    [StructLayout(LayoutKind.Explicit, Size = 1352)]
    private unsafe struct MibIfRow2
    {
        [FieldOffset(8)] public uint InterfaceIndex;
        [FieldOffset(542)] public fixed char Description[257];
        [FieldOffset(1128)] public uint Type;
        [FieldOffset(1140)] public int PhysicalMediumType;
        [FieldOffset(1152)] public byte Flags;
        [FieldOffset(1164)] public int MediaConnectState;
    }

    [LibraryImport("iphlpapi.dll")]
    private static partial uint GetBestInterface(uint destination, out uint index);

    [LibraryImport("iphlpapi.dll")]
    private static partial uint GetIfTable2(out nint table);

    [LibraryImport("iphlpapi.dll")]
    private static partial void FreeMibTable(nint memory);
}
