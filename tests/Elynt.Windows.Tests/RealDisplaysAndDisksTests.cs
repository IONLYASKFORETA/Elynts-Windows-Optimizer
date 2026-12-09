using Elynt.Core.Checks;

namespace Elynt.Windows.Tests;

/// <summary>The PC checks' real reads of the monitors and drives, on a real Windows PC. Skipped elsewhere.</summary>
public sealed class RealDisplaysAndDisksTests
{
    public RealDisplaysAndDisksTests() =>
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Needs real Windows display paths and drives.");

    [Fact]
    public void Reads_each_active_monitor_with_a_name_and_the_mode_it_runs_now()
    {
        var setup = new WindowsDisplays().Read();

        foreach (var display in setup.Displays)
        {
            Assert.NotEmpty(display.Id);
            Assert.NotEmpty(display.Name);
            Assert.True(display.Current.Width > 0 && display.Current.Height > 0);
            Assert.All(display.Modes, mode => Assert.True(mode.RefreshHz > 1));
        }
        Assert.All(setup.Chips, chip => Assert.NotEmpty(chip.Name));
        // Windows puts its main display's corner at the desktop's origin, so any desktop has one.
        if (setup.Displays.Count > 0)
            Assert.Contains(setup.Displays, display => display.Main);
    }

    [Fact]
    public void Lists_the_Windows_drive_with_its_free_space()
    {
        var volumes = new WindowsDisks().Volumes();

        var windows = Assert.Single(volumes, volume => volume.HoldsWindows);
        Assert.InRange(windows.FreeBytes, 0, windows.TotalBytes);
        Assert.True(windows.TotalBytes > 0);
    }
}
