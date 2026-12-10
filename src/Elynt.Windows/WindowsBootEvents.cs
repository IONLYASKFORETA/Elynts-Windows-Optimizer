using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using Elynt.Core.Measuring;

namespace Elynt.Windows;

/// <summary>
/// Windows' own record of each start: Diagnostics-Performance event 100 gives how long the start took (BootTime, in
/// ms, up to the desktop being ready to use) and whether it finished installing an update; the Kernel-Boot event 27
/// logged early in the same start gives its boot type (0 a full start, 1 Fast Startup, 2 a resume from hibernation).
/// A start whose boot type is no longer in the System log is left out, since it can't be told apart. The
/// Diagnostics-Performance log needs admin, so the service reads it. Not yet verified on a real PC.
/// </summary>
public sealed class WindowsBootEvents : IBootEvents
{
    private const string PerformanceLog = "Microsoft-Windows-Diagnostics-Performance/Operational";

    public IReadOnlyList<BootRecord> Boots()
    {
        try
        {
            return Match(Starts(), BootTypes());
        }
        catch (EventLogNotFoundException ex)
        {
            throw new InvalidOperationException(
                "This Windows keeps no record of how long each start takes (its Diagnostics-Performance log is missing).", ex);
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new InvalidOperationException("Windows' record of each start can only be read by the app's service, as an administrator.", ex);
        }
    }

    /// <summary>Every Diagnostics-Performance event 100 the log still holds.</summary>
    private static List<LoggedStart> Starts()
    {
        var starts = new List<LoggedStart>();
        using (var reader = new EventLogReader(new EventLogQuery(PerformanceLog, PathType.LogName, "*[System[EventID=100]]")))
        using (var fields = new EventLogPropertySelector(
        [
            "Event/EventData/Data[@Name='BootStartTime']",
            "Event/EventData/Data[@Name='BootTime']",
            "Event/EventData/Data[@Name='BootIsRebootAfterInstall']",
        ]))
        {
            while (reader.ReadEvent() is EventLogRecord record)
            {
                using (record)
                {
                    var values = record.GetPropertyValues(fields);
                    if (record.TimeCreated is not { } logged || Number(values[1]) is not { } ms)
                        continue;
                    var loggedAt = new DateTimeOffset(logged.ToUniversalTime(), TimeSpan.Zero);
                    var startedAt = Time(values[0]) ?? loggedAt - TimeSpan.FromMilliseconds(ms);
                    starts.Add(new LoggedStart(startedAt, loggedAt, ms, Flag(values[2])));
                }
            }
        }
        return starts;
    }

    /// <summary>Every Kernel-Boot event 27 the System log still holds.</summary>
    private static List<KernelStart> BootTypes()
    {
        var types = new List<KernelStart>();
        using (var reader = new EventLogReader(new EventLogQuery(
                   "System", PathType.LogName, "*[System[Provider[@Name='Microsoft-Windows-Kernel-Boot'] and EventID=27]]")))
        using (var fields = new EventLogPropertySelector(["Event/EventData/Data[@Name='BootType']"]))
        {
            while (reader.ReadEvent() is EventLogRecord record)
            {
                using (record)
                {
                    if (record.TimeCreated is { } at && Number(record.GetPropertyValues(fields)[0]) is { } type)
                        types.Add(new KernelStart(new DateTimeOffset(at.ToUniversalTime(), TimeSpan.Zero), (int)type));
                }
            }
        }
        return types;
    }

    /// <summary>
    /// Each start with its kind: its boot type is the newest Kernel-Boot event logged after the start before it was
    /// logged, and no later than this one. A start with none is left out; a full start that finished installing an
    /// update is told apart, since it takes longer than usual.
    /// </summary>
    public static IReadOnlyList<BootRecord> Match(IReadOnlyList<LoggedStart> starts, IReadOnlyList<KernelStart> types)
    {
        var boots = new List<BootRecord>();
        var previous = DateTimeOffset.MinValue;
        foreach (var start in starts.OrderBy(s => s.LoggedAt))
        {
            var after = previous;
            previous = start.LoggedAt;
            if (types.Where(t => t.At > after && t.At <= start.LoggedAt).MaxBy(t => t.At) is not { } type)
                continue;
            var kind = type.BootType != 0 ? BootKind.FastStartup : start.AfterInstall ? BootKind.AfterUpdate : BootKind.Restart;
            boots.Add(new BootRecord(start.StartedAt, TimeSpan.FromMilliseconds(start.BootTimeMs), kind));
        }
        return boots;
    }

    private static double? Number(object? value) => value switch
    {
        null => null,
        IConvertible convertible => Convert.ToDouble(convertible, CultureInfo.InvariantCulture),
        _ => null,
    };

    private static bool Flag(object? value) => value switch
    {
        bool flag => flag,
        string text => bool.TryParse(text, out var flag) && flag,
        _ => false,
    };

    private static DateTimeOffset? Time(object? value) => value switch
    {
        DateTime time => new DateTimeOffset(time.ToUniversalTime(), TimeSpan.Zero),
        string text when DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var time) => time,
        _ => null,
    };
}

/// <summary>A Diagnostics-Performance event 100: when the start began and was logged, how long it took, and whether it finished an update.</summary>
public sealed record LoggedStart(DateTimeOffset StartedAt, DateTimeOffset LoggedAt, double BootTimeMs, bool AfterInstall);

/// <summary>A Kernel-Boot event 27: when it was logged and the start's boot type (0 full, 1 Fast Startup, 2 resume).</summary>
public sealed record KernelStart(DateTimeOffset At, int BootType);
