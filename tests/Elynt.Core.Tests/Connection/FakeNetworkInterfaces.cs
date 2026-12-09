using System.Net;
using Elynt.Core.Connection;

namespace Elynt.Core.Tests.Connection;

/// <summary>The PC's network adapters, with the router the test gives.</summary>
public sealed class FakeNetworkInterfaces(string? gateway) : INetworkInterfaces
{
    public IPAddress? Gateway { get; set; } = gateway is null ? null : IPAddress.Parse(gateway);

    public IPAddress? DefaultGateway() => Gateway;
}
