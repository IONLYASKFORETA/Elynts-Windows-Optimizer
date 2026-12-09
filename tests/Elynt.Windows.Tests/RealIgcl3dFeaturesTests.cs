using Elynt.Core.Drivers;

namespace Elynt.Windows.Tests;

/// <summary>
/// The real Intel driver settings adapter. On a PC without Intel graphics or the IGCL bridge (a CI runner, or any OS
/// but Windows) every call must say why the settings are unavailable instead of failing some other way; with them,
/// reading must work. It never sets anything: changing settings is tested by hand on a PC with Intel graphics.
/// </summary>
public sealed class RealIgcl3dFeaturesTests
{
    private const string NoSuchGame = @"C:\ElyntOptimizerTests\no-such-game.exe";

    [Fact]
    public void Without_Intel_graphics_or_the_bridge_every_call_says_why_the_settings_are_unavailable()
    {
        using var igcl = new IgclGpuTuning();
        IIntel3dFeatures features = igcl;
        Assert.SkipWhen(features.UnavailableReason is null, "This PC has Intel graphics whose driver settings can be read.");

        Assert.Equal(features.UnavailableReason, new IntelDriverSettings(features).UnavailableReason);
        Assert.Equal(features.UnavailableReason, Assert.Throws<InvalidOperationException>(() => features.Supported()).Message);
        Assert.Equal(features.UnavailableReason, Assert.Throws<InvalidOperationException>(() => features.Get(IntelIgclSettings.LowLatency, "")).Message);
    }

    [Fact]
    public void With_Intel_graphics_every_offered_setting_can_be_read_for_all_games_and_a_game_with_none_of_its_own()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Needs Windows.");
        using var igcl = new IgclGpuTuning();
        IIntel3dFeatures features = igcl;
        Assert.SkipWhen(features.UnavailableReason is not null, features.UnavailableReason ?? "");

        var settings = new IntelDriverSettings(features);
        var offered = features.Supported();
        Assert.NotEmpty(offered);
        // With the switch between a game's own settings and all games', a game Intel has never seen uses all games'.
        var hasSwitch = offered.Any(f => f.Feature == IntelIgclSettings.GlobalOrPerApp);
        foreach (var feature in offered.Where(f => f.Feature != IntelIgclSettings.GlobalOrPerApp))
        {
            settings.Read(feature.Feature, game: null);
            if (feature.PerApp && hasSwitch)
                Assert.Equal(DriverSettingSource.Inherited, settings.Read(feature.Feature, NoSuchGame).Source);
            else if (feature.PerApp)
                settings.Read(feature.Feature, NoSuchGame);
        }
    }
}
