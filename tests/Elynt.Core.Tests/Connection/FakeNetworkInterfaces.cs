using System.Net;
using Elynt.Core.Connection;

namespace Elynt.Core.Tests.Connection;

/// <summary>The PC's network adapters, with the router the test gives.</summary>
public sealed class FakeNetworkInterfaces(string? gateway) : INetworkInterfaces
{
    public IPAddress? Gateway { get; set; } = gateway is null ? null : IPAddress.Parse(gateway);

    /// <summary>The adapters Windows lists, in order.</summary>
    public List<NetworkAdapterReading> Readings { get; } = [];

    public IPAddress? DefaultGateway() => Gateway;

    public IReadOnlyList<NetworkAdapterReading> Adapters() => [.. Readings];

    /// <summary>Adds an adapter: a physical one unless said otherwise, not connected and not carrying internet traffic.</summary>
    public FakeNetworkInterfaces Adapter(string name, NetworkMedium medium, bool physical = true, bool connected = false, bool internet = false)
    {
        Readings.Add(new(name, medium, physical, connected, internet));
        return this;
    }
}
