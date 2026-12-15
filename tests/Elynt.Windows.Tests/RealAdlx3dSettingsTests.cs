using Elynt.Core.Drivers;

namespace Elynt.Windows.Tests;

/// <summary>
/// The real AMD driver settings adapter. On a PC without AMD graphics or the ADLX bridge (a CI runner, or any OS but
/// Windows) every call must say why the settings are unavailable instead of failing some other way; with them, reading
/// must work. It never sets anything: changing settings is tested by hand on a PC with AMD graphics.
/// </summary>
public sealed class RealAdlx3dSettingsTests
{
    private static readonly uint[] Features =
    [
        AmdAdlxSettings.AntiLag, AmdAdlxSettings.Chill, AmdAdlxSettings.Boost, AmdAdlxSettings.EnhancedSync,
        AmdAdlxSettings.WaitForVerticalRefresh, AmdAdlxSettings.FrameRateTargetControl,
    ];

    [Fact]
    public void Without_AMD_graphics_or_the_bridge_every_call_says_why_the_settings_are_unavailable()
    {
        using var adlx = new AdlxGpuTuning();
        IAdlx3dSettings settings = adlx;
        Assert.SkipWhen(settings.UnavailableReason is null, "This PC has AMD graphics whose driver settings can be read.");

        Assert.Equal(settings.UnavailableReason, new AmdDriverSettings(settings).UnavailableReason);
        Assert.Equal(settings.UnavailableReason, Assert.Throws<InvalidOperationException>(() => settings.Get(AmdAdlxSettings.AntiLag)).Message);
        Assert.Equal(0, settings.ChangesReported);
    }

    [Fact]
    public void With_AMD_graphics_every_offered_setting_and_its_clash_group_can_be_read()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Needs Windows.");
        using var adlx = new AdlxGpuTuning();
        IAdlx3dSettings settings = adlx;
        Assert.SkipWhen(settings.UnavailableReason is not null, settings.UnavailableReason ?? "");

        var amd = new AmdDriverSettings(settings);
        var offered = Features.Where(feature => amd.WhyNotOffered(feature, game: null) is null).ToList();
        Assert.NotEmpty(offered);
        foreach (var feature in offered)
        {
            amd.Read(feature, game: null);
            foreach (var other in amd.Clashes(feature))
                amd.Read(other, game: null);
        }
        Assert.True(settings.ChangesReported >= 0);
    }
}
