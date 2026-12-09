using System.Globalization;

namespace Elynt.Core.Measuring;

/// <summary>
/// Reads PresentMon's CSV output one line at a time into frames. Columns are found by name from the header line, so
/// the 2.x names and the older ones both work; "NA" means PresentMon has no value for that frame.
/// </summary>
public sealed class PresentMonCsv
{
    // Each value's columns, the preferred one first: the first one the header has is the one read.
    private static readonly string[] FrameTime = ["FrameTime", "MsBetweenPresents"];
    private static readonly string[] DisplayedTime = ["DisplayedTime", "MsBetweenDisplayChange"];
    private static readonly string[] GpuBusy = ["GPUBusy", "MsGPUBusy"];
    private static readonly string[] CpuBusy = ["CPUBusy", "MsCPUBusy"];
    private static readonly string[] ClickToPhoton = ["ClickToPhotonLatency", "MsClickToPhotonLatency"];
    private static readonly string[] PcLatency = ["MsPCLatency"];
    private static readonly string[] PresentMode = ["PresentMode"];
    private static readonly string[] FrameType = ["FrameType"];

    private Dictionary<string, int>? _columns;
    private int _width;

    /// <summary>
    /// The frame on this line, or null for the header, a line before it (PresentMon's warnings) or a row that can't be
    /// read.
    /// </summary>
    public FrameRow? Read(string line)
    {
        var fields = line.Split(',');
        if (_columns is null)
        {
            if (fields.Any(f => FrameTime.Contains(f.Trim(), StringComparer.Ordinal)))
            {
                _columns = fields.Select((name, index) => (Name: name.Trim(), Index: index))
                    .DistinctBy(c => c.Name, StringComparer.Ordinal)
                    .ToDictionary(c => c.Name, c => c.Index, StringComparer.Ordinal);
                _width = fields.Length;
            }
            return null;
        }
        if (fields.Length != _width || Number(fields, FrameTime) is not { } frameTime)
            return null;

        return new FrameRow(
            frameTime,
            DisplayedTimeMs: Number(fields, DisplayedTime),
            GpuBusyMs: Number(fields, GpuBusy),
            CpuBusyMs: Number(fields, CpuBusy),
            InputLagMs: Number(fields, PcLatency) ?? Number(fields, ClickToPhoton),
            PresentMode: Text(fields, PresentMode) ?? "",
            FrameType: Text(fields, FrameType));
    }

    private string? Text(string[] fields, string[] names)
    {
        foreach (var name in names)
        {
            if (_columns!.TryGetValue(name, out var index))
                return fields[index].Trim() is { Length: > 0 } value && value != "NA" ? value : null;
        }
        return null;
    }

    private double? Number(string[] fields, string[] names) =>
        Text(fields, names) is { } text && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            ? value
            : null;
}
