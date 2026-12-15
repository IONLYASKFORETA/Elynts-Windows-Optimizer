using Elynt.App.ViewModels;
using Elynt.Core.Bios;

namespace Elynt.App.Tests;

/// <summary>The Overclocking page's BIOS guides, as a PC check's "Open the BIOS guide" opens them.</summary>
public sealed class BiosPageTests
{
    private readonly BiosPageViewModel _page = new(BiosAdvisor.Build(new HardwareSnapshot(
        "ASUSTeK COMPUTER INC.", "ROG STRIX B650E-F GAMING WIFI", "AMD Ryzen 7 7800X3D 8-Core Processor", [], ReadoutState.Unknown)));

    [Fact]
    public void The_Resizable_BAR_and_PCIe_slot_guides_sit_beside_the_memory_profile_and_PBO_guides()
    {
        Assert.Equal(
            [BiosGuideIds.MemoryProfile, BiosGuideIds.Pbo, BiosGuideIds.CurveOptimizer, BiosGuideIds.ResizableBar, BiosGuideIds.PcieSlot],
            _page.Guides.Select(g => g.Id));
        Assert.All(_page.Guides, g => Assert.False(g.IsExpanded));
    }

    [Fact]
    public void Opening_a_guide_from_a_finding_unfolds_that_guide_alone()
    {
        var guide = _page.Unfold(BiosGuideIds.ResizableBar);

        Assert.Same(_page.Guides.Single(g => g.Id == BiosGuideIds.ResizableBar), guide);
        Assert.True(guide!.IsExpanded);
        Assert.Single(_page.Guides, g => g.IsExpanded);
    }

    [Fact]
    public void A_guide_this_PC_doesnt_list_unfolds_nothing()
    {
        Assert.Null(_page.Unfold("bios.guide.not-on-this-pc"));
        Assert.DoesNotContain(_page.Guides, g => g.IsExpanded);
    }
}
