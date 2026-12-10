using Elynt.Core.Drivers;

namespace Elynt.Windows.Tests;

/// <summary>
/// The real NVAPI driver settings adapter, and its reasons the driver slowed each card. On a PC without an NVIDIA driver
/// (a CI runner, or any OS but Windows) every call must say why the settings are unavailable instead of failing some
/// other way, and no slowdown reason is read; with one, reading must work. It never saves: changing settings is tested
/// by hand.
/// </summary>
public sealed class RealNvapiDrsTests
{
    /// <summary>
    /// Every NV_GPU_PERF_DECREASE flag in NVIDIA's public nvapi.h: thermal protection, power control, a switch to
    /// battery, an API, too little power, and unknown.
    /// </summary>
    private const uint PerfDecreaseFlags = 0x1 | 0x2 | 0x4 | 0x8 | 0x10 | 0x80000000;

    [Fact]
    public void Without_an_NVIDIA_driver_every_call_says_why_the_settings_are_unavailable()
    {
        using var drs = new NvapiDrs();
        Assert.SkipWhen(drs.UnavailableReason is null, "This PC has an NVIDIA driver.");

        Assert.Equal(drs.UnavailableReason, Assert.Throws<InvalidOperationException>(drs.Load).Message);
        Assert.Equal(drs.UnavailableReason, Assert.Throws<InvalidOperationException>(drs.Save).Message);
        Assert.Equal(drs.UnavailableReason, Assert.Throws<InvalidOperationException>(() => drs.GlobalProfile()).Message);
    }

    [Fact]
    public void Without_an_NVIDIA_driver_no_slowdown_reason_is_read_and_it_says_why()
    {
        using var nvapi = new NvapiDrs();
        Assert.SkipWhen(nvapi.UnavailableReason is null, "This PC has an NVIDIA driver.");

        Assert.False(string.IsNullOrWhiteSpace(nvapi.UnavailableReason));
        Assert.Empty(nvapi.Reasons());
    }

    [Fact]
    public void With_an_NVIDIA_driver_each_card_reads_its_slowdown_reasons()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Needs Windows.");
        using var nvapi = new NvapiDrs();
        Assert.SkipWhen(nvapi.UnavailableReason is not null, nvapi.UnavailableReason ?? "");

        var reasons = nvapi.Reasons();

        Assert.NotEmpty(reasons);
        Assert.All(reasons, flags => Assert.Equal(0u, flags & ~PerfDecreaseFlags));
        Assert.Equal(reasons.Count, nvapi.Reasons().Count);
    }

    [Fact]
    public void With_an_NVIDIA_driver_the_settings_can_be_read()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Needs Windows.");
        using var drs = new NvapiDrs();
        Assert.SkipWhen(drs.UnavailableReason is not null, drs.UnavailableReason ?? "");

        var settings = new NvidiaDriverSettings(drs);
        drs.Load();
        Assert.NotEmpty(drs.GlobalProfile());
        Assert.Null(drs.FindApplication(@"C:\ElyntOptimizerTests\no-such-game.exe"));
        foreach (var setting in NvidiaDrsSettings.Defaults.Keys)
        {
            settings.Read(setting, game: null);
            Assert.Equal(DriverSettingSource.Inherited, settings.Read(setting, @"C:\ElyntOptimizerTests\no-such-game.exe").Source);
        }
    }
}
