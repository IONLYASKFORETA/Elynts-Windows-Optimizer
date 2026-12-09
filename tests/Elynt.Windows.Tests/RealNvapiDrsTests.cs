using Elynt.Core.Drivers;

namespace Elynt.Windows.Tests;

/// <summary>
/// The real NVAPI driver settings adapter. On a PC without an NVIDIA driver (a CI runner, or any OS but Windows) every
/// call must say why the settings are unavailable instead of failing some other way; with one, reading must work. It
/// never saves: changing settings is tested by hand.
/// </summary>
public sealed class RealNvapiDrsTests
{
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
