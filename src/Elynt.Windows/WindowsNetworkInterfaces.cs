using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using Elynt.Core.Connection;

namespace Elynt.Windows;

/// <summary>
/// The PC's network adapters, from .NET's view of them. The router is the gateway of the adapter Windows would send
/// internet traffic through (the routing table's choice), so a second adapter or a VPN doesn't mislead it.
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

    [LibraryImport("iphlpapi.dll")]
    private static partial uint GetBestInterface(uint destination, out uint index);
}
