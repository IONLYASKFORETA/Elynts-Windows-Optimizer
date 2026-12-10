using System.Globalization;
using System.Text.RegularExpressions;
using Elynt.Core.Checks;

namespace Elynt.Windows;

/// <summary>One instance of Windows' GPU Engine counters: one engine of one graphics chip, as one process uses it.</summary>
/// <param name="Luid">The chip's adapter id (LUID), as DXCore and the display config give it.</param>
/// <param name="EngineType">What the engine does: "3D", "Copy", "VideoDecode", "Compute_0"…</param>
public sealed record GpuEngineInstance(int ProcessId, long Luid, int Engine, string EngineType);

/// <summary>
/// Which graphics chip a program runs on: Windows' GPU Engine performance counters, the ones Task Manager's GPU column
/// reads, with a process id and a chip's adapter id in each instance's name, matched to the graphics chips DXCore lists.
/// Like Task Manager, a program's use of a chip is its busiest engine there. Only reads. The instance names are
/// documented only by example, so they are on the real-PC list.
/// </summary>
public sealed partial class WindowsGameGpuUse : IGameGpuUse, IDisposable
{
    private readonly Lock _gate = new();
    private readonly PdhQuery _pdh = new();
    private readonly nint _utilization;
    private Dictionary<long, Elynt.Core.Checks.GraphicsChip> _chips = [];

    public WindowsGameGpuUse()
    {
        _utilization = _pdh.Add(@"\GPU Engine(*)\Utilization Percentage");
        // A rate counter: the first collection only starts it.
        _pdh.Collect();
    }

    public IReadOnlyList<GpuChipUse> Read(int processId)
    {
        lock (_gate)
        {
            if (_utilization == 0 || !_pdh.Collect())
                throw new InvalidOperationException("Windows' GPU counters couldn't be read.");
            var busiest = new Dictionary<long, double>();
            foreach (var (name, value) in PdhQuery.Named(_utilization))
            {
                if (Parse(name) is { } engine && engine.ProcessId == processId)
                    busiest[engine.Luid] = Math.Max(busiest.GetValueOrDefault(engine.Luid), value);
            }
            // The chips are listed once, and again when a chip turns up that wasn't there (a card woken or plugged in).
            if (_chips.Count == 0 || busiest.Keys.Any(luid => !_chips.ContainsKey(luid)))
                _chips = WindowsDisplays.ReadChips();
            return [.. _chips.Select(chip => new GpuChipUse(chip.Value.Name, chip.Value.Integrated,
                Math.Round(Math.Clamp(busiest.GetValueOrDefault(chip.Key), 0, 100), 1)))];
        }
    }

    /// <summary>
    /// One GPU Engine counter instance's name, e.g. <c>pid_1234_luid_0x00000000_0x0000C2F5_phys_0_eng_0_engtype_3D</c>:
    /// the LUID's high part comes first, then its low part. Null for a name in any other form.
    /// </summary>
    public static GpuEngineInstance? Parse(string instance)
    {
        var match = InstanceName().Match(instance);
        if (!match.Success || !int.TryParse(match.Groups["pid"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var pid))
            return null;
        var high = uint.Parse(match.Groups["high"].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        var low = uint.Parse(match.Groups["low"].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        return new GpuEngineInstance(pid, ((long)(int)high << 32) | low,
            int.Parse(match.Groups["engine"].Value, CultureInfo.InvariantCulture), match.Groups["type"].Value);
    }

    public void Dispose()
    {
        lock (_gate)
            _pdh.Dispose();
    }

    [GeneratedRegex(@"^pid_(?<pid>\d+)_luid_0x(?<high>[0-9A-Fa-f]{8})_0x(?<low>[0-9A-Fa-f]{8})_phys_\d+_eng_(?<engine>\d+)_engtype_(?<type>.+)$")]
    private static partial Regex InstanceName();
}
