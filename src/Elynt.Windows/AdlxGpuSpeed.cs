using System.Runtime.InteropServices;
using Elynt.Core.Checks;
using Elynt.Core.Drivers;

namespace Elynt.Windows;

/// <summary>
/// For the checks during a game: each AMD graphics card's temperature, clock and load from ADLX's performance
/// monitoring, with the top of its temperature range. Only reads. AMD's driver gives no reason for a slowdown, so the
/// check judges heat from a card near that top while its clock falls. The processor's own graphics are left out. A
/// bridge built before these reads (without <c>elynt_adlx_gpu_speed</c>) lists nothing instead of failing. Not yet
/// verified on real AMD hardware.
/// </summary>
public sealed partial class AdlxGpuTuning : IGpuSpeed
{
    IReadOnlyList<GpuSpeedReading> IGpuSpeed.Read()
    {
        if (!_initialized)
            return [];
        try
        {
            lock (_gate)
            {
                var cards = new List<GpuSpeedReading>();
                var count = elynt_adlx_gpu_count();
                for (var index = 0; index < count; index++)
                {
                    if (elynt_adlx_gpu_links(index, out var links) != 0 || links.Discrete == 0 ||
                        elynt_adlx_gpu_speed(index, out var speed) != 0)
                        continue;
                    var name = new byte[256];
                    elynt_adlx_gpu_name(index, name, name.Length);
                    elynt_adlx_gpu_unique_id(index, out var uniqueId);
                    cards.Add(SpeedFrom($"amd:{uniqueId}", NameFrom(name), speed.Temperature, speed.Hotspot,
                        speed.TemperatureMax, speed.HotspotMax, speed.ClockMhz, speed.Usage));
                }
                return cards;
            }
        }
        catch (EntryPointNotFoundException)
        {
            return [];
        }
    }

    /// <summary>
    /// One card's reading from what the bridge gave, where a negative value means the driver didn't say. The hotspot,
    /// the hottest point on the chip, is judged against the top of its own range; without that range the edge
    /// temperature is judged against its own; without either the card shows its temperature but isn't judged by it.
    /// </summary>
    public static GpuSpeedReading SpeedFrom(
        string id, string name, double temperature, double hotspot, double temperatureMax, double hotspotMax, int clockMhz, double usage)
    {
        var (shown, top) =
            hotspot >= 0 && hotspotMax > 0 ? (hotspot, hotspotMax)
            : temperature >= 0 && temperatureMax > 0 ? (temperature, temperatureMax)
            : (temperature >= 0 ? temperature : hotspot, -1);
        return new(id, name, GpuVendor.Amd, GpuSlowdowns.None,
            TemperatureC: shown >= 0 ? (int)Math.Round(shown) : null,
            HottestC: top > 0 ? (int)Math.Round(top) : null,
            ClockMHz: clockMhz > 0 ? clockMhz : null,
            LoadPercent: usage >= 0 ? (int)Math.Round(Math.Min(usage, 100)) : null);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeSpeed
    {
        public double Temperature;
        public double Hotspot;
        public double TemperatureMax;
        public double HotspotMax;
        public int ClockMhz;
        public double Usage;
    }

    [LibraryImport(Bridge)]
    private static partial int elynt_adlx_gpu_speed(int index, out NativeSpeed speed);
}
