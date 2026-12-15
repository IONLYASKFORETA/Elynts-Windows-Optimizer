using System.Globalization;
using Elynt.Core.Drivers;
using Elynt.Core.Tuning;

namespace Elynt.Core.Checks;

/// <summary>
/// NVIDIA cards' Resizable BAR and best PCIe links, read through NVML. NVML has no Resizable BAR switch: it reports the
/// BAR1 window the processor reaches the card's memory through, which covers all of the memory when Resizable BAR is
/// on and is about 256 MB when it is off. Judging from that window waits for a check on a real PC, so until
/// <paramref name="judgeBar1"/> is turned on every NVIDIA card says unknown, with the window it read. NVML doesn't say
/// how many lanes the card itself has, so the card's best link has no lanes.
/// </summary>
/// <param name="judgeBar1">Judge Resizable BAR from the BAR1 window. Off until the rule passes on a real PC.</param>
public sealed class NvidiaGpuLinks(INvml nvml, bool judgeBar1 = false) : IGpuLinks
{
    /// <summary>The classic small window: a BAR1 this size or smaller means Resizable BAR is off.</summary>
    private const long SmallWindow = 256L * 1024 * 1024;

    public IReadOnlyList<GpuLinkReading> Cards() =>
        nvml.UnavailableReason is null ? [.. nvml.Cards().Select(Read)] : [];

    private GpuLinkReading Read(NvmlCard card)
    {
        var (bar, barRead) = ResizableBar(card);
        var links = nvml.PcieLinks(card.Index);
        var best = links.GpuMaxGeneration is { } generation ? new PcieLink(generation) : null;
        var withSlot = links.MaxGeneration is { } reached ? new PcieLink(reached, links.MaxWidth) : null;
        return new GpuLinkReading($"nvidia:{card.Uuid}", card.Name, GpuVendor.Nvidia)
        {
            ResizableBar = bar,
            ResizableBarRead = barRead,
            CardBest = best,
            WithSlotBest = withSlot,
            LinkUnknownBecause = best is null || withSlot is null ? "NVIDIA's driver didn't report the card's best PCIe link." : null,
        };
    }

    private (ResizableBarState, string) ResizableBar(NvmlCard card)
    {
        if (nvml.Bar1(card.Index) is not { } bar1)
            return (ResizableBarState.Unknown, $"NVIDIA's driver didn't report {card.Name}'s memory window (BAR1).");

        var read = $"{card.Name} shows the processor a {Size(bar1.Bar1Bytes)} window into its {Size(bar1.MemoryBytes)} of memory. " +
                   "With Resizable BAR on, that window covers all of it.";
        if (!judgeBar1)
            return (ResizableBarState.Unknown, read + " The app doesn't judge NVIDIA cards by this window until that has been checked on a real PC.");
        if (bar1.MemoryBytes > 0 && bar1.Bar1Bytes >= bar1.MemoryBytes * 9 / 10)
            return (ResizableBarState.On, read);
        return bar1.Bar1Bytes <= SmallWindow ? (ResizableBarState.Off, read) : (ResizableBarState.Unknown, read);
    }

    /// <summary>A size in bytes as people say it: "256 MB", "10 GB", "11.9 GB".</summary>
    private static string Size(long bytes) => bytes >= 1L << 30
        ? $"{(bytes / (double)(1L << 30)).ToString("0.#", CultureInfo.InvariantCulture)} GB"
        : $"{bytes >> 20} MB";
}
