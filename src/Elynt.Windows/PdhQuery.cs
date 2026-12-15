using System.Runtime.InteropServices;

namespace Elynt.Windows;

/// <summary>
/// A query over Windows' performance counters (PDH), as Task Manager and Performance Monitor read them. Counters are
/// added by their English path, so they are found on every display language. A rate counter (CPU use) needs two
/// collections: its value is the rate between them. Not thread-safe: its owner takes turns.
/// </summary>
internal sealed unsafe class PdhQuery : IDisposable
{
    private const uint PdhFmtDouble = 0x00000200;
    private const int PdhMoreData = unchecked((int)0x800007D2);

    private nint _query;

    public PdhQuery()
    {
        if (PdhOpenQueryW(null, 0, out _query) != 0)
            _query = 0;
    }

    /// <summary>Adds a counter by its English path, or gives 0 when this PC doesn't have it.</summary>
    public nint Add(string path) => _query != 0 && PdhAddEnglishCounterW(_query, path, 0, out var counter) == 0 ? counter : 0;

    /// <summary>Takes a reading of every counter. False when the query couldn't open or the reading failed.</summary>
    public bool Collect() => _query != 0 && PdhCollectQueryData(_query) == 0;

    /// <summary>A counter's value at the last collection, or null when it has none.</summary>
    public static double? Single(nint counter)
    {
        if (counter == 0)
            return null;
        PdhFmtCounterValue value;
        return PdhGetFormattedCounterValue(counter, PdhFmtDouble, null, &value) == 0 && value.CStatus == 0 ? value.DoubleValue : null;
    }

    /// <summary>Each instance's value of a counter with a wildcard instance, at the last collection.</summary>
    public static List<double> Many(nint counter) => [.. Named(counter).Select(instance => instance.Value)];

    /// <summary>
    /// Each instance's name and value of a counter with a wildcard instance, at the last collection. The instances are
    /// those there at that collection: a program that started since shows, one that closed doesn't.
    /// </summary>
    public static List<(string Name, double Value)> Named(nint counter)
    {
        var values = new List<(string, double)>();
        if (counter == 0)
            return values;
        uint size = 0, count = 0;
        if (PdhGetFormattedCounterArrayW(counter, PdhFmtDouble, ref size, ref count, null) != PdhMoreData || size == 0)
            return values;
        var buffer = new byte[size];
        fixed (byte* data = buffer)
        {
            if (PdhGetFormattedCounterArrayW(counter, PdhFmtDouble, ref size, ref count, data) != 0)
                return values;
            var items = (PdhFmtCounterValueItem*)data;
            for (var i = 0; i < count; i++)
                if (items[i].Value.CStatus == 0)
                    values.Add((Marshal.PtrToStringUni(items[i].Name) ?? "", items[i].Value.DoubleValue));
        }
        return values;
    }

    public void Dispose()
    {
        if (_query != 0)
            PdhCloseQuery(_query);
        _query = 0;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct PdhFmtCounterValue
    {
        [FieldOffset(0)] public uint CStatus;
        [FieldOffset(8)] public double DoubleValue;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PdhFmtCounterValueItem
    {
        public nint Name;
        public PdhFmtCounterValue Value;
    }

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern int PdhOpenQueryW(string? dataSource, nint userData, out nint query);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern int PdhAddEnglishCounterW(nint query, string fullCounterPath, nint userData, out nint counter);

    [DllImport("pdh.dll")]
    private static extern int PdhCollectQueryData(nint query);

    [DllImport("pdh.dll")]
    private static extern int PdhGetFormattedCounterValue(nint counter, uint format, uint* type, PdhFmtCounterValue* value);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern int PdhGetFormattedCounterArrayW(nint counter, uint format, ref uint bufferSize, ref uint itemCount, byte* itemBuffer);

    [DllImport("pdh.dll")]
    private static extern int PdhCloseQuery(nint query);
}
