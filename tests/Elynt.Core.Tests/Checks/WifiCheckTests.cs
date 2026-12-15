using Elynt.Core.Checks;
using Elynt.Core.Connection;
using Elynt.Core.Journal;
using Elynt.Core.Tests.Connection;
using Elynt.Core.Tweaks;

namespace Elynt.Core.Tests.Checks;

/// <summary>
/// The Wi-Fi finding through the PC checks command: a PC that plays on Wi-Fi though it has an Ethernet port, plugged in
/// or not, is told a cable is better. Virtual adapters that call themselves Ethernet don't count as a port.
/// </summary>
public sealed class WifiCheckTests
{
    private const string WiFi = "Intel(R) Wi-Fi 6E AX211 160MHz";
    private const string Port = "Realtek PCIe 2.5GbE Family Controller";

    private readonly FakeNetworkInterfaces _interfaces = new("192.168.1.1");
    private readonly InMemoryDismissalStore _dismissals = new();

    private Engine NewEngine(bool network = true) => new(
        Catalogue.Default,
        new SystemAdapters(new FakeRegistry(), new FakeSystemInfo())
        {
            Network = network ? new NetworkAdapters(new FakeNetworkEvents(), new FakePinger(), _interfaces) : null,
        },
        new ChangeJournal(new InMemoryJournalStore()),
        "S-1-5-21-test",
        checkDismissals: _dismissals);

    private IReadOnlyList<CheckView> Rows(Engine? engine = null) =>
        [.. (engine ?? NewEngine()).ListChecks(new FakeDisplays().Readings()).Checks.Where(c => c.CheckId == CheckCatalogue.WifiOrCable.Id)];

    [Fact]
    public void Playing_on_WiFi_with_an_Ethernet_port_not_plugged_in_is_found_with_advice_to_use_a_cable()
    {
        _interfaces.Adapter(WiFi, NetworkMedium.WiFi, connected: true, internet: true).Adapter(Port, NetworkMedium.Ethernet);

        var row = Assert.Single(Rows());

        Assert.Equal((CheckState.Found, "This PC plays on Wi-Fi but has an Ethernet port"), (row.State, row.Title));
        Assert.Equal("A cable to the router gives steadier ping than Wi-Fi in online games.", row.Line);
        Assert.Equal("Network", row.Area);
        Assert.Contains($"Internet traffic leaves through {WiFi}, a Wi-Fi adapter.", row.WhatItRead);
        Assert.Contains($"{Port} is an Ethernet port, not plugged in.", row.WhatItRead);
        Assert.Equal((CheckFixKind.Advice, null), (row.Fix.Kind, row.Fix.Button));
        Assert.StartsWith("If you play online, plug a network cable", row.Fix.HowTo);
    }

    [Fact]
    public void Playing_on_WiFi_with_no_Ethernet_port_is_OK()
    {
        _interfaces.Adapter(WiFi, NetworkMedium.WiFi, connected: true, internet: true);

        var row = Assert.Single(Rows());

        Assert.Equal((CheckState.Ok, "On Wi-Fi, with no Ethernet port"), (row.State, row.Title));
    }

    [Fact]
    public void Playing_on_a_cable_is_OK()
    {
        _interfaces.Adapter(WiFi, NetworkMedium.WiFi).Adapter(Port, NetworkMedium.Ethernet, connected: true, internet: true);

        var row = Assert.Single(Rows());

        Assert.Equal((CheckState.Ok, "Playing on Ethernet"), (row.State, row.Title));
        Assert.Equal("A cable: the steadiest way to connect for online games.", row.Line);
    }

    [Fact]
    public void Virtual_adapters_that_call_themselves_Ethernet_are_not_a_port()
    {
        _interfaces.Adapter(WiFi, NetworkMedium.WiFi, connected: true, internet: true)
            .Adapter("Hyper-V Virtual Ethernet Adapter", NetworkMedium.Ethernet, physical: false, connected: true)
            .Adapter("WireGuard Tunnel", NetworkMedium.Ethernet, physical: false)
            .Adapter("Bluetooth Device (Personal Area Network)", NetworkMedium.Ethernet, physical: false);

        Assert.Equal(CheckState.Ok, Assert.Single(Rows()).State);
    }

    [Fact]
    public void Behind_a_VPN_or_a_virtual_switch_the_connected_WiFi_underneath_is_what_counts()
    {
        _interfaces.Adapter("NordLynx Tunnel", NetworkMedium.Other, physical: false, connected: true, internet: true)
            .Adapter(WiFi, NetworkMedium.WiFi, connected: true)
            .Adapter(Port, NetworkMedium.Ethernet);

        var row = Assert.Single(Rows());

        Assert.Equal(CheckState.Found, row.State);
        Assert.Contains($"Internet traffic leaves through NordLynx Tunnel, which runs over {WiFi}, a Wi-Fi adapter.", row.WhatItRead);
    }

    [Fact]
    public void WiFi_that_Windows_doesnt_mark_as_a_physical_port_is_still_WiFi()
    {
        _interfaces.Adapter(WiFi, NetworkMedium.WiFi, physical: false, connected: true, internet: true).Adapter(Port, NetworkMedium.Ethernet);

        Assert.Equal(CheckState.Found, Assert.Single(Rows()).State);
    }

    [Fact]
    public void An_offline_PC_cant_tell()
    {
        _interfaces.Adapter(WiFi, NetworkMedium.WiFi).Adapter(Port, NetworkMedium.Ethernet);

        var row = Assert.Single(Rows());

        Assert.Equal((CheckState.CantTell, "Can't tell how this PC connects"), (row.State, row.Title));
    }

    [Fact]
    public void A_PC_whose_network_cant_be_read_lists_no_row()
    {
        Assert.Empty(Rows(NewEngine(network: false)));
    }

    [Fact]
    public void WiFi_on_purpose_stays_dismissed_until_the_ports_change()
    {
        _interfaces.Adapter(WiFi, NetworkMedium.WiFi, connected: true, internet: true).Adapter(Port, NetworkMedium.Ethernet);
        var engine = NewEngine();
        var row = Assert.Single(Rows(engine));
        Assert.True(engine.DismissCheck(row.Key).Succeeded);

        Assert.Equal(CheckState.Dismissed, Assert.Single(Rows()).State);

        // A dock adds a second port: a different reading, so the finding shows again.
        _interfaces.Adapter("Dell USB-C Dock Ethernet", NetworkMedium.Ethernet);
        Assert.Equal(CheckState.Found, Assert.Single(Rows()).State);
    }
}
