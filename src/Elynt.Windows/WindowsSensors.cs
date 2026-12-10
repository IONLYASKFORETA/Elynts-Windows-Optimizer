using Elynt.Core.Sensors;

namespace Elynt.Windows;

/// <summary>
/// Sensors Windows itself reports through performance counters, with no extra driver: CPU load and clock (as Task
/// Manager computes them) and the ACPI thermal zone, which is often a motherboard sensor rather than the CPU's own.
/// Not yet verified on a real PC.
/// </summary>
public sealed class WindowsSensors : ISensorSource, IDisposable
{
    private readonly Lock _gate = new();
    private readonly PdhQuery _pdh = new();
    private readonly nint _utility;
    private readonly nint _frequency;
    private readonly nint _performance;
    private readonly nint _thermal;

    public WindowsSensors()
    {
        // Rate counters need two samples; take the first now so the first read has values.
        _utility = _pdh.Add(@"\Processor Information(_Total)\% Processor Utility");
        _frequency = _pdh.Add(@"\Processor Information(_Total)\Processor Frequency");
        _performance = _pdh.Add(@"\Processor Information(_Total)\% Processor Performance");
        _thermal = _pdh.Add(@"\Thermal Zone Information(*)\Temperature");
        _pdh.Collect();
    }

    public string Name => "Windows";

    public IReadOnlyList<SensorReading> Read()
    {
        lock (_gate)
        {
            if (!_pdh.Collect())
                return [];

            var readings = new List<SensorReading>();
            if (PdhQuery.Single(_utility) is { } load)
                readings.Add(new(SensorIds.CpuLoad, "CPU load", SensorKind.Load, Math.Round(Math.Min(load, 100), 1), "%"));
            if (PdhQuery.Single(_frequency) is { } mhz && PdhQuery.Single(_performance) is { } performance && mhz > 0)
                readings.Add(new(SensorIds.CpuClock, "CPU clock", SensorKind.Clock, Math.Round(mhz * performance / 100), "MHz"));
            // Thermal zones report kelvin; the hottest zone is the closest to the CPU.
            var zones = PdhQuery.Many(_thermal).Where(k => k > 200).ToList();
            if (zones.Count > 0)
                readings.Add(new(SensorIds.CpuTemperature, "CPU area (ACPI thermal zone)", SensorKind.Temperature, Math.Round(zones.Max() - 273.15, 1), "°C"));
            return readings;
        }
    }

    public void Dispose()
    {
        lock (_gate)
            _pdh.Dispose();
    }
}
