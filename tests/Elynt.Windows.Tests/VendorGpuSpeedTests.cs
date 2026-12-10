using Elynt.Core.Checks;
using Elynt.Core.Drivers;

namespace Elynt.Windows.Tests;

/// <summary>
/// The Intel and AMD readers behind the graphics card throttling check: how each driver's numbers become a reading
/// (anywhere), and on Windows (skipped elsewhere) reading through each bridge without failing. Whether the readings are
/// right needs each vendor's card and is on the real-PC list.
/// </summary>
public sealed class VendorGpuSpeedTests
{
    [Theory]
    [InlineData(0u, GpuSlowdowns.None)]
    [InlineData(1u, GpuSlowdowns.PowerCap)] // its average power cap
    [InlineData(2u, GpuSlowdowns.PowerCap)] // its burst power cap
    [InlineData(4u, GpuSlowdowns.PowerSupply)] // its current limit
    [InlineData(8u, GpuSlowdowns.Heat)] // its thermal limit
    [InlineData(16u, GpuSlowdowns.PowerSupply)] // a power supply alert
    [InlineData(32u | 64u, GpuSlowdowns.None)] // held within the software or hardware frequency range
    [InlineData(1u | 8u, GpuSlowdowns.PowerCap | GpuSlowdowns.Heat)]
    public void IGCL_throttle_reasons_become_the_slowdowns_every_vendor_shares(uint reasons, GpuSlowdowns slowdowns) =>
        Assert.Equal(slowdowns, IgclGpuTuning.SlowdownsFrom(reasons));

    [Fact]
    public void An_Intel_reading_carries_the_clock_and_temperature_the_driver_gave()
    {
        var reading = IgclGpuTuning.SpeedFrom("intel:1A2B", "Intel(R) Arc(TM) A770 Graphics", actualMhz: 2399.6, reasons: 8, temperatureC: 87.4);

        Assert.Equal(new GpuSpeedReading("intel:1A2B", "Intel(R) Arc(TM) A770 Graphics", GpuVendor.Intel, GpuSlowdowns.Heat,
            TemperatureC: 87, ClockMHz: 2400), reading);
    }

    [Fact]
    public void What_Intel_driver_doesnt_report_stays_unknown()
    {
        var reading = IgclGpuTuning.SpeedFrom("intel:1A2B", "Intel(R) Arc(TM) A770 Graphics", actualMhz: -1, reasons: 0, temperatureC: -1000);

        Assert.Equal((GpuSlowdowns.None, (int?)null, (int?)null, (int?)null), (reading.Slowdowns, reading.TemperatureC, reading.ClockMHz, reading.LoadPercent));
    }

    [Fact]
    public void An_AMD_card_is_judged_by_its_hotspot_against_the_top_of_the_hotspot_range()
    {
        var reading = AdlxGpuTuning.SpeedFrom("amd:7", "AMD Radeon RX 7800 XT",
            temperature: 71.2, hotspot: 98.6, temperatureMax: 100, hotspotMax: 110, clockMhz: 2430, usage: 97.4);

        Assert.Equal(new GpuSpeedReading("amd:7", "AMD Radeon RX 7800 XT", GpuVendor.Amd, GpuSlowdowns.None,
            TemperatureC: 99, HottestC: 110, ClockMHz: 2430, LoadPercent: 97), reading);
    }

    [Fact]
    public void Without_a_hotspot_range_an_AMD_card_is_judged_by_its_edge_temperature()
    {
        var reading = AdlxGpuTuning.SpeedFrom("amd:7", "AMD Radeon RX 580",
            temperature: 83.6, hotspot: 95, temperatureMax: 90, hotspotMax: -1, clockMhz: 1257, usage: 100);

        Assert.Equal(((int?)84, (int?)90), (reading.TemperatureC, reading.HottestC));
    }

    [Fact]
    public void Without_any_range_an_AMD_card_shows_its_temperature_and_isnt_judged_by_it()
    {
        var reading = AdlxGpuTuning.SpeedFrom("amd:7", "AMD Radeon RX 580",
            temperature: 83.6, hotspot: -1, temperatureMax: -1, hotspotMax: -1, clockMhz: -1, usage: -1);

        Assert.Equal(((int?)84, (int?)null, (int?)null, (int?)null), (reading.TemperatureC, reading.HottestC, reading.ClockMHz, reading.LoadPercent));
    }

    [Fact]
    public void Intel_cards_are_read_through_the_IGCL_bridge_and_none_are_listed_without_it()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Needs Windows.");
        using var igcl = new IgclGpuTuning();
        // Set at this point only when the bridge or Intel's driver didn't start.
        var didntStart = igcl.UnavailableReason is not null;

        var cards = ((IGpuSpeed)igcl).Read();

        if (didntStart)
            Assert.Empty(cards);
        Assert.All(cards, card => Assert.Equal(GpuVendor.Intel, card.Vendor));
    }

    [Fact]
    public void AMD_cards_are_read_through_the_ADLX_bridge_and_none_are_listed_without_it()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Needs Windows.");
        using var adlx = new AdlxGpuTuning();
        // Set at this point only when the bridge or AMD's driver didn't start.
        var didntStart = adlx.UnavailableReason is not null;

        var cards = ((IGpuSpeed)adlx).Read();

        if (didntStart)
            Assert.Empty(cards);
        Assert.All(cards, card => Assert.StartsWith("amd:", card.Id));
    }
}
