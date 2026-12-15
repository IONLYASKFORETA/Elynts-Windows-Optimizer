using System.Runtime.InteropServices;
using Elynt.Core.Checks;
using Elynt.Core.Drivers;

namespace Elynt.Windows;

/// <summary>
/// For the PC checks: each AMD graphics card's Smart Access Memory (AMD's name for Resizable BAR) from ADLX, and its
/// best PCIe links from Windows, found by the card's Plug and Play id. Only reads. A bridge built before these reads
/// (without <c>elynt_adlx_gpu_links</c>) leaves both unknown instead of failing. Not yet verified on real AMD hardware.
/// </summary>
public sealed partial class AdlxGpuTuning : IGpuLinks
{
    private const string BridgeOutOfDate =
        "The app's bridge to AMD's driver is too old to read this. It is read once the bridge is rebuilt.";

    public IReadOnlyList<GpuLinkReading> Cards()
    {
        if (!_initialized)
            return [];
        try
        {
            lock (_gate)
            {
                return ReadLinks();
            }
        }
        catch (EntryPointNotFoundException)
        {
            // The tunable GPUs stand in for the graphics cards: the processor's own graphics can't be tuned.
            return [.. Devices().Select(gpu => new GpuLinkReading(gpu.Id, gpu.Name, GpuVendor.Amd)
            {
                ResizableBarRead = BridgeOutOfDate,
                LinkUnknownBecause = BridgeOutOfDate,
            })];
        }
    }

    private List<GpuLinkReading> ReadLinks()
    {
        var cards = new List<GpuLinkReading>();
        var count = elynt_adlx_gpu_count();
        for (var index = 0; index < count; index++)
        {
            if (elynt_adlx_gpu_links(index, out var links) != 0 || links.Discrete == 0)
                continue;
            var nameBuffer = new byte[256];
            elynt_adlx_gpu_name(index, nameBuffer, nameBuffer.Length);
            var name = NameFrom(nameBuffer);
            elynt_adlx_gpu_unique_id(index, out var uniqueId);
            var pnp = new byte[512];
            var (best, withSlot) = elynt_adlx_gpu_pnp(index, pnp, pnp.Length) == 0 && Text(pnp) is { Length: > 0 } instanceId
                ? WindowsPcieLinks.Read(instanceId)
                : (null, null);

            cards.Add(new GpuLinkReading($"amd:{uniqueId}", name, GpuVendor.Amd)
            {
                ResizableBar = links.SmartAccessMemory switch
                {
                    SamOn => ResizableBarState.On,
                    SamOff => ResizableBarState.Off,
                    SamNotSupported => ResizableBarState.NotSupported,
                    _ => ResizableBarState.Unknown,
                },
                ResizableBarRead = links.SmartAccessMemory switch
                {
                    SamOn => $"AMD's driver reports Smart Access Memory (AMD's name for Resizable BAR) on for {name}.",
                    SamOff => $"AMD's driver reports that {name} and this PC can use Smart Access Memory (AMD's name for Resizable BAR), and that it is off.",
                    SamNotSupported => $"AMD's driver reports that {name} or this PC can't use Smart Access Memory (AMD's name for Resizable BAR).",
                    _ => "AMD's driver didn't say whether Smart Access Memory (AMD's name for Resizable BAR) is on. An older driver doesn't report it.",
                },
                CardBest = best,
                WithSlotBest = withSlot,
                LinkUnknownBecause = best is null || withSlot is null ? "Windows didn't record the card's or its slot's best PCIe link." : null,
            });
        }
        return cards;
    }

    private static string Text(byte[] buffer)
    {
        var end = Array.IndexOf(buffer, (byte)0);
        return System.Text.Encoding.UTF8.GetString(buffer, 0, end < 0 ? buffer.Length : end).Trim();
    }

    // The bridge's Smart Access Memory codes; 0 is unknown.
    private const int SamOn = 1;
    private const int SamOff = 2;
    private const int SamNotSupported = 3;

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeLinks
    {
        public int Discrete;
        public int SmartAccessMemory;
    }

    [LibraryImport(Bridge)]
    private static partial int elynt_adlx_gpu_links(int index, out NativeLinks links);

    [LibraryImport(Bridge)]
    private static partial int elynt_adlx_gpu_pnp(int index, [Out] byte[] buffer, int length);
}
