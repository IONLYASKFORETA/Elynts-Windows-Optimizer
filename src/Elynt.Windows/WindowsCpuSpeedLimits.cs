using System.Diagnostics.Eventing.Reader;
using Elynt.Core.Checks;

namespace Elynt.Windows;

/// <summary>
/// Windows' own note that firmware limited the processor's speed: Kernel-Processor-Power event 37 in the System log
/// ("The speed of processor N in group M is being limited by system firmware"). Not yet verified on a throttling
/// laptop.
/// </summary>
public sealed class WindowsCpuSpeedLimits : ICpuSpeedLimits
{
    public int FirmwareLimitsBetween(DateTimeOffset from, DateTimeOffset to)
    {
        var xpath = "*[System[Provider[@Name='Microsoft-Windows-Kernel-Processor-Power'] and EventID=37 and " +
                    $"TimeCreated[@SystemTime>='{Time(from)}' and @SystemTime<='{Time(to)}']]]";
        using var reader = new EventLogReader(new EventLogQuery("System", PathType.LogName, xpath));
        var count = 0;
        while (reader.ReadEvent() is { } record)
        {
            record.Dispose();
            count++;
        }
        return count;
    }

    private static string Time(DateTimeOffset when) =>
        when.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", System.Globalization.CultureInfo.InvariantCulture);
}
