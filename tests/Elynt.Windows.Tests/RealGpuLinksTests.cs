using Elynt.Core.Checks;

namespace Elynt.Windows.Tests;

/// <summary>
/// The real Resizable BAR and PCIe link reads behind the PC checks. Without a vendor's driver or bridge (such as on a
/// CI runner) each lists nothing instead of failing; with one, it reads without failing. Whether the readings are
/// right needs each vendor's card and is on the real-PC list.
/// </summary>
public sealed class RealGpuLinksTests
{
    public RealGpuLinksTests() =>
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Needs Windows.");

    [Fact]
    public void NVIDIA_cards_read_through_NVML_say_cant_tell_for_Resizable_BAR_until_the_BAR1_rule_is_checked()
    {
        using var nvml = new NvmlLibrary();
        var cards = new NvidiaGpuLinks(nvml).Cards();
        if (nvml.UnavailableReason is not null)
        {
            Assert.Empty(cards);
            return;
        }

        Assert.NotEmpty(cards);
        Assert.All(cards, card => Assert.Equal(ResizableBarState.Unknown, card.ResizableBar));
    }

    [Fact]
    public void AMD_cards_are_read_through_the_ADLX_bridge_and_none_are_listed_without_it()
    {
        using var adlx = new AdlxGpuTuning();
        // Set at this point only when the bridge or AMD's driver didn't start.
        var didntStart = adlx.UnavailableReason is not null;

        var cards = adlx.Cards();

        if (didntStart)
            Assert.Empty(cards);
        Assert.All(cards, card => Assert.StartsWith("amd:", card.Id));
    }

    [Fact]
    public void Intel_cards_are_read_through_the_IGCL_bridge_and_none_are_listed_without_it()
    {
        using var igcl = new IgclGpuTuning();
        // Set at this point only when the bridge or Intel's driver didn't start.
        var didntStart = igcl.UnavailableReason is not null;

        var cards = igcl.Cards();

        if (didntStart)
            Assert.Empty(cards);
        // The slot's side of an Arc card's link waits for a check on a real Arc card.
        Assert.All(cards, card => Assert.Null(card.WithSlotBest));
    }

    [Fact]
    public void A_device_Windows_doesnt_know_has_no_links()
    {
        Assert.Equal((null, null), WindowsPcieLinks.Read(@"PCI\VEN_FFFF&DEV_FFFF\0&0&0"));
    }
}
