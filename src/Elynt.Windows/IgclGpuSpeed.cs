using System.Runtime.InteropServices;
using Elynt.Core.Checks;
using Elynt.Core.Drivers;

namespace Elynt.Windows;

/// <summary>
/// For the checks during a game: each Intel Arc card's clock, temperature and the driver's reasons for slowing it, from
/// IGCL's GPU frequency domain (<c>ctlFrequencyGetState</c>) and temperature sensor. Only reads. IGCL gives no load, so
/// every moment counts as busy. A bridge built before these reads (without <c>elynt_igcl_speed</c>) lists nothing
/// instead of failing. Not yet verified on real Intel hardware.
/// </summary>
public sealed partial class IgclGpuTuning : IGpuSpeed
{
    // ctl_freq_throttle_reason_flag_t. The software and hardware frequency ranges (bits 5 and 6) only say the clock is
    // held within its allowed range, which is no finding.
    private const uint AveragePowerCap = 1 << 0;
    private const uint BurstPowerCap = 1 << 1;
    private const uint CurrentLimit = 1 << 2;
    private const uint ThermalLimit = 1 << 3;
    private const uint PowerSupplyAlert = 1 << 4;

    IReadOnlyList<GpuSpeedReading> IGpuSpeed.Read()
    {
        // The GPUs the bridge lists are the ones that can be tuned, which leaves out the processor's own graphics.
        var gpus = Devices();
        try
        {
            lock (_gate)
            {
                return [.. gpus
                    .Select(gpu => elynt_igcl_speed(_indexById[gpu.Id], out var speed) == 0
                        ? SpeedFrom(gpu.Id, gpu.Name, speed.ActualMhz, speed.ThrottleReasons, speed.TemperatureC)
                        : null)
                    .OfType<GpuSpeedReading>()];
            }
        }
        catch (EntryPointNotFoundException)
        {
            return [];
        }
    }

    /// <summary>IGCL's throttle reasons in the words every vendor's reasons map to.</summary>
    public static GpuSlowdowns SlowdownsFrom(uint reasons) =>
        ((reasons & (AveragePowerCap | BurstPowerCap)) != 0 ? GpuSlowdowns.PowerCap : GpuSlowdowns.None) |
        ((reasons & ThermalLimit) != 0 ? GpuSlowdowns.Heat : GpuSlowdowns.None) |
        ((reasons & (CurrentLimit | PowerSupplyAlert)) != 0 ? GpuSlowdowns.PowerSupply : GpuSlowdowns.None);

    /// <summary>
    /// One card's reading from what the bridge gave: a clock of zero or less and a temperature below absolute zero
    /// mean the driver didn't say.
    /// </summary>
    public static GpuSpeedReading SpeedFrom(string id, string name, double actualMhz, uint reasons, double temperatureC) =>
        new(id, name, GpuVendor.Intel, SlowdownsFrom(reasons),
            TemperatureC: temperatureC > -273 ? (int)Math.Round(temperatureC) : null,
            ClockMHz: actualMhz > 0 ? (int)Math.Round(actualMhz) : null);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeSpeed
    {
        public double ActualMhz;
        public uint ThrottleReasons;
        public double TemperatureC;
    }

    [LibraryImport(Bridge)]
    private static partial int elynt_igcl_speed(int index, out NativeSpeed speed);
}
