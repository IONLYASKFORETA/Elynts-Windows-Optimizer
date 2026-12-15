using Elynt.Core.Checks;
using Elynt.Core.Drivers;

namespace Elynt.Core.Tests.Checks;

/// <summary>One GPU vendor's driver as the PC checks read it: the cards it lists, each as scripted.</summary>
public sealed class FakeGpuLinks : IGpuLinks
{
    public List<GpuLinkReading> Listed { get; } = [];

    /// <summary>The next reads fail with this, as a driver that stops answering would.</summary>
    public Exception? Fail { get; set; }

    /// <summary>Adds a card with Resizable BAR in <paramref name="bar"/> and its best links.</summary>
    public FakeGpuLinks Card(
        string name, GpuVendor vendor, ResizableBarState bar = ResizableBarState.On, PcieLink? best = null, PcieLink? withSlot = null)
    {
        Listed.Add(new GpuLinkReading($"{vendor}:{Listed.Count}".ToLowerInvariant(), name, vendor)
        {
            ResizableBar = bar,
            ResizableBarRead = $"{name}'s driver reports Resizable BAR as {bar}.",
            CardBest = best,
            WithSlotBest = withSlot,
            LinkUnknownBecause = best is null || withSlot is null ? $"{name}'s driver didn't report its PCIe link." : null,
        });
        return this;
    }

    public IReadOnlyList<GpuLinkReading> Cards() => Fail is null ? Listed : throw Fail;
}
