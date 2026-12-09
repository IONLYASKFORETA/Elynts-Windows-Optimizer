using Elynt.Core.Drivers;

namespace Elynt.Core.Checks;

/// <summary>Whether a graphics card's Resizable BAR is on, as its driver reports it.</summary>
public enum ResizableBarState
{
    /// <summary>The driver didn't say, or the app doesn't trust its reading yet.</summary>
    Unknown,
    On,
    Off,
    /// <summary>The card or this PC can't use it, so there is nothing to turn on.</summary>
    NotSupported,
}

/// <summary>A PCIe link at its best: its generation ("PCIe 4.0" is 4) and its lanes ("x16").</summary>
/// <param name="Lanes">How many lanes, or null when the driver doesn't say.</param>
public sealed record PcieLink(int Generation, int? Lanes = null)
{
    /// <summary>The link as people write it: "PCIe 4.0 x16", or "PCIe 4.0" without its lanes.</summary>
    public string Label => Lanes is { } lanes ? $"PCIe {Generation}.0 x{lanes}" : $"PCIe {Generation}.0";
}

/// <summary>
/// One graphics card as its driver describes it to the PC checks: whether Resizable BAR is on, and its PCIe link at
/// its best. Never the live link, which drops while the card idles.
/// </summary>
/// <param name="Id">A stable id for the card, e.g. "nvidia:GPU-3f1c…", which its rows' keys end with.</param>
/// <param name="Name">The card's name as its driver gives it, e.g. "NVIDIA GeForce RTX 3080".</param>
public sealed record GpuLinkReading(string Id, string Name, GpuVendor Vendor)
{
    public ResizableBarState ResizableBar { get; init; }

    /// <summary>What the driver read for Resizable BAR, in words, for the detail pane.</summary>
    public string ResizableBarRead { get; init; } = "";

    /// <summary>The most the card itself supports, or null when it couldn't be read.</summary>
    public PcieLink? CardBest { get; init; }

    /// <summary>The most this card and its slot reach together, or null when it couldn't be read.</summary>
    public PcieLink? WithSlotBest { get; init; }

    /// <summary>Why the links couldn't be read, when they couldn't.</summary>
    public string? LinkUnknownBecause { get; init; }
}

/// <summary>
/// Reads the graphics cards' Resizable BAR and best PCIe links from one vendor's driver, for the PC checks. One per
/// vendor (NVML, ADLX, IGCL); it only reads.
/// </summary>
public interface IGpuLinks
{
    /// <summary>The graphics cards (not the processor's own graphics) this driver lists; none when it isn't installed.</summary>
    IReadOnlyList<GpuLinkReading> Cards();
}
