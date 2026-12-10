using Elynt.Core.Drivers;
using Elynt.Core.Tuning;

namespace Elynt.Core.Checks;

/// <summary>
/// NVIDIA cards' speed during a game: their temperature, clock and load and NVML's reasons for running below their top
/// clocks, with NVAPI's reasons added for a missing power cable and a switch to battery. NVAPI lists its cards in its
/// own order, so its reasons are matched to NVML's cards by position only when both list the same number of cards.
/// Not yet verified on real NVIDIA hardware.
/// </summary>
/// <param name="nvapi">NVAPI's reasons, or null without NVAPI.</param>
public sealed class NvidiaGpuSpeed(INvml nvml, INvidiaPerfDecrease? nvapi = null) : IGpuSpeed
{
    // NV_GPU_PERF_DECREASE flags (nvapi.h).
    private const uint ThermalProtection = 0x1;
    private const uint AcToBattery = 0x4;
    private const uint InsufficientPower = 0x10;

    public IReadOnlyList<GpuSpeedReading> Read()
    {
        if (nvml.UnavailableReason is not null)
            return [];
        var cards = nvml.Cards();
        IReadOnlyList<uint> decreases = [];
        try
        {
            decreases = nvapi?.Reasons() ?? [];
        }
        catch (Exception ex) when (ex is InvalidOperationException or EntryPointNotFoundException)
        {
            // NVML's reasons still say most of it.
        }
        return [.. cards.Select((card, i) => Read(card, decreases.Count == cards.Count ? decreases[i] : 0))];
    }

    private GpuSpeedReading Read(NvmlCard card, uint decrease)
    {
        var values = nvml.Readings(card.Index);
        var reasons = nvml.ClocksEventReasons(card.Index) ?? 0;
        var slowdowns = GpuSlowdowns.None;
        if ((reasons & NvmlClocksEvent.GpuIdle) != 0)
            slowdowns |= GpuSlowdowns.Idle;
        if ((reasons & NvmlClocksEvent.SwPowerCap) != 0)
            slowdowns |= GpuSlowdowns.PowerCap;
        if ((reasons & (NvmlClocksEvent.SwThermalSlowdown | NvmlClocksEvent.HwThermalSlowdown)) != 0 || (decrease & ThermalProtection) != 0)
            slowdowns |= GpuSlowdowns.Heat;
        if ((reasons & NvmlClocksEvent.HwPowerBrakeSlowdown) != 0)
            slowdowns |= GpuSlowdowns.PowerSupply;
        if ((reasons & NvmlClocksEvent.HwSlowdown) != 0)
            slowdowns |= GpuSlowdowns.Hardware;
        if ((decrease & InsufficientPower) != 0)
            slowdowns |= GpuSlowdowns.PowerCable;
        if ((decrease & AcToBattery) != 0)
            slowdowns |= GpuSlowdowns.Battery;
        var best = nvml.PcieLinks(card.Index);
        return new GpuSpeedReading($"nvidia:{card.Uuid}", card.Name, GpuVendor.Nvidia, slowdowns,
            values.TemperatureC, ClockMHz: values.GraphicsClockMHz, LoadPercent: values.UtilizationPercent)
        {
            Link = nvml.CurrentPcieLink(card.Index) is var (generation, width) ? new PcieLink(generation, width) : null,
            BestLink = best.MaxGeneration is { } reached ? new PcieLink(reached, best.MaxWidth) : null,
        };
    }
}
