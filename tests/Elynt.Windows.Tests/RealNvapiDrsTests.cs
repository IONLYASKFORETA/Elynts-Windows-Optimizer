using Elynt.Core.Drivers;

namespace Elynt.Windows.Tests;

/// <summary>
/// The real NVAPI driver settings adapter. On a PC without an NVIDIA driver (such as a CI runner) it must say why the
/// settings are unavailable instead of failing; with one, reading must work. It never saves: changing settings is
/// tested by hand.
/// </summary>
public sealed class RealNvapiDrsTests
{
    public RealNvapiDrsTests() =>
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Needs Windows.");

    [Fact]
    public void Without_an_NVIDIA_driver_the_settings_are_unavailable_and_with_one_they_can_be_read()
    {
        using var drs = new NvapiDrs();
        if (drs.UnavailableReason is not null)
        {
            Assert.Throws<InvalidOperationException>(drs.Load);
            return;
        }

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
