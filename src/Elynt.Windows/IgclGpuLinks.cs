using System.Runtime.InteropServices;
using Elynt.Core.Checks;
using Elynt.Core.Drivers;

namespace Elynt.Windows;

/// <summary>
/// For the PC checks: each Intel Arc card's Resizable BAR and the fastest link the card supports, from IGCL's PCI
/// properties. Only reads. Arc cards hold a PCIe switch of their own, so the GPU's own link shows as PCIe 1.0 x1 and
/// the slot's side of the link has to be read from the bridge above it; until that is checked on a real Arc card, the
/// slot's side stays unknown. A bridge built before these reads (without <c>elynt_igcl_pci</c>) leaves both unknown
/// instead of failing. Not yet verified on real Intel hardware.
/// </summary>
public sealed partial class IgclGpuTuning : IGpuLinks
{
    private const string BridgeOutOfDate =
        "The app's bridge to Intel's driver is too old to read this. It is read once the bridge is rebuilt.";

    private const string SlotUnread =
        "Intel Arc cards hold a PCIe switch of their own, so the slot's side of the link is read from the bridge above " +
        "it, which waits for a check on a real Arc card.";

    public IReadOnlyList<GpuLinkReading> Cards()
    {
        // The GPUs the bridge lists are the ones that can be tuned, which leaves out the processor's own graphics.
        var gpus = Devices();
        try
        {
            lock (_gate)
            {
                return [.. gpus.Select(ReadLinks)];
            }
        }
        catch (EntryPointNotFoundException)
        {
            return [.. gpus.Select(gpu => new GpuLinkReading(gpu.Id, gpu.Name, GpuVendor.Intel)
            {
                ResizableBarRead = BridgeOutOfDate,
                LinkUnknownBecause = BridgeOutOfDate,
            })];
        }
    }

    private GpuLinkReading ReadLinks(Elynt.Core.Tuning.GpuDevice gpu)
    {
        if (elynt_igcl_pci(_indexById[gpu.Id], out var pci) != 0)
            return new GpuLinkReading(gpu.Id, gpu.Name, GpuVendor.Intel)
            {
                ResizableBarRead = "Intel's driver didn't report the card's PCI properties.",
                LinkUnknownBecause = "Intel's driver didn't report the card's PCI properties.",
            };

        return new GpuLinkReading(gpu.Id, gpu.Name, GpuVendor.Intel)
        {
            ResizableBar = pci.BarSupported == 0 ? ResizableBarState.NotSupported
                : pci.BarEnabled != 0 ? ResizableBarState.On
                : ResizableBarState.Off,
            ResizableBarRead = pci.BarSupported == 0 ? $"Intel's driver reports that {gpu.Name} or this PC can't use Resizable BAR."
                : $"Intel's driver reports Resizable BAR {(pci.BarEnabled != 0 ? "on" : "off")} for {gpu.Name}.",
            CardBest = pci.Generation > 0 ? new PcieLink(pci.Generation, pci.Width > 0 ? pci.Width : null) : null,
            LinkUnknownBecause = SlotUnread,
        };
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePci
    {
        public int BarSupported;
        public int BarEnabled;
        public int Generation;
        public int Width;
    }

    [LibraryImport(Bridge)]
    private static partial int elynt_igcl_pci(int index, out NativePci pci);
}
