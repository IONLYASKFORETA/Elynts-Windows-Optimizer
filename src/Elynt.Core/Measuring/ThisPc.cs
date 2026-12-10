using System.Text.Json;
using System.Text.Json.Serialization;

namespace Elynt.Core.Measuring;

/// <summary>How a start of Windows began, as its log of each start tells it.</summary>
public enum BootKind
{
    /// <summary>A real restart, or a start from a full shutdown: Windows started afresh. Only these count for boot time.</summary>
    Restart,

    /// <summary>A start from Fast Startup, which wakes a saved Windows rather than starting it afresh, so it is quicker.</summary>
    FastStartup,

    /// <summary>A restart that finished installing an update, which takes longer than usual.</summary>
    AfterUpdate,
}

/// <summary>One start of Windows from its own log (Diagnostics-Performance event 100).</summary>
/// <param name="StartedAt">When the start began.</param>
/// <param name="Duration">How long Windows took to start, up to the desktop being ready to use.</param>
public sealed record BootRecord(DateTimeOffset StartedAt, TimeSpan Duration, BootKind Kind);

/// <summary>
/// Windows' log of each start (the Diagnostics-Performance log, which needs admin, so the service reads it). Real
/// adapters read event 100 and tell Fast Startup apart; fakes play a script.
/// </summary>
public interface IBootEvents
{
    /// <summary>Every start the log still holds, oldest first. Throws when the log can't be read.</summary>
    IReadOnlyList<BootRecord> Boots();
}

/// <summary>One look at how busy the PC is with nothing in front: programs running, memory in use, and the CPU.</summary>
/// <param name="Programs">Processes running.</param>
/// <param name="MemoryInUseGb">Memory in use, in GB, as Task Manager counts it.</param>
/// <param name="CpuPercent">How busy the CPU was since the last look, in percent of all of it.</param>
public sealed record BackgroundSample(int Programs, double MemoryInUseGb, double CpuPercent);

/// <summary>
/// Windows' performance readings for the background load: real adapters read the performance counters, fakes play a
/// script. Each read gives the CPU's use since the read before it.
/// </summary>
public interface IBackgroundLoad
{
    BackgroundSample Read();
}

/// <summary>A start of Windows as This PC keeps it, with the versions that start a comparison again.</summary>
/// <param name="Seconds">How long Windows took to start.</param>
/// <param name="OsBuild">The Windows build when the start was first read, or null when it couldn't be read.</param>
/// <param name="GpuDriver">The graphics driver version when the start was first read, or null.</param>
public sealed record BootReading(DateTimeOffset StartedAt, double Seconds, BootKind Kind, string? OsBuild, string? GpuDriver);

/// <summary>
/// The background load after one sign-in: the middle of 2 minutes of readings taken 5 minutes after it, with the
/// versions that start a comparison again.
/// </summary>
public sealed record SignInReading(
    DateTimeOffset SignedInAt,
    double Programs,
    double MemoryInUseGb,
    double IdleCpuPercent,
    string? OsBuild,
    string? GpuDriver);

/// <summary>Everything This PC has read, oldest first. Whole-PC: every account's Results shows the same readings.</summary>
public sealed record ThisPcBook(IReadOnlyList<BootReading> Boots, IReadOnlyList<SignInReading> SignIns)
{
    public static ThisPcBook Empty { get; } = new([], []);
}

/// <summary>Holds This PC's readings for the whole PC.</summary>
public interface IThisPcStore
{
    ThisPcBook Load();

    /// <summary>
    /// Reads, changes and saves the readings as one step, so a reading kept meanwhile by another account's Engine or
    /// the service isn't lost. Returns what was saved.
    /// </summary>
    ThisPcBook Update(Func<ThisPcBook, ThisPcBook> change);
}

/// <summary>
/// This PC's readings held in memory, forgotten when the Engine goes: the tests' store, and the Engine's when it is
/// given none.
/// </summary>
public sealed class InMemoryThisPcStore : IThisPcStore
{
    private readonly Lock _gate = new();
    private string? _json;

    // Round-trips through JSON so tests exercise the same serialization as the file store.
    public ThisPcBook Load()
    {
        lock (_gate)
            return _json is null ? ThisPcBook.Empty : ThisPcJson.Deserialize(_json);
    }

    public ThisPcBook Update(Func<ThisPcBook, ThisPcBook> change)
    {
        lock (_gate)
        {
            var book = change(_json is null ? ThisPcBook.Empty : ThisPcJson.Deserialize(_json));
            _json = ThisPcJson.Serialize(book);
            return book;
        }
    }
}

/// <summary>This PC's readings in one JSON file, replaced atomically on every save.</summary>
public sealed class JsonFileThisPcStore(string path) : IThisPcStore
{
    private readonly Lock _gate = new();

    public ThisPcBook Load()
    {
        lock (_gate)
            return Read();
    }

    public ThisPcBook Update(Func<ThisPcBook, ThisPcBook> change)
    {
        lock (_gate)
        {
            var book = change(Read());
            AtomicFile.Write(path, ThisPcJson.Serialize(book));
            return book;
        }
    }

    private ThisPcBook Read()
    {
        if (!File.Exists(path))
            return ThisPcBook.Empty;
        try
        {
            return ThisPcJson.Deserialize(File.ReadAllText(path));
        }
        catch (JsonException)
        {
            return ThisPcBook.Empty;
        }
    }
}

internal static class ThisPcJson
{
    private static readonly JsonSerializerOptions Options = new()
    {
        Converters = { new JsonStringEnumConverter() },
    };

    public static string Serialize(ThisPcBook book) => JsonSerializer.Serialize(book, Options);

    public static ThisPcBook Deserialize(string json) => JsonSerializer.Deserialize<ThisPcBook>(json, Options) ?? ThisPcBook.Empty;
}

/// <summary>The numbers This PC compares. Lower is better for every one of them.</summary>
public enum PcMeasure
{
    /// <summary>How long Windows took to start, in seconds.</summary>
    BootTime,

    /// <summary>Programs (processes) running after sign-in.</summary>
    Programs,

    /// <summary>Memory in use after sign-in, in GB.</summary>
    MemoryInUse,

    /// <summary>How busy the CPU was with nothing in front, in percent.</summary>
    IdleCpu,
}

/// <summary>One of This PC's numbers before and after, with its likely range and its own verdict.</summary>
public sealed record PcRange(PcMeasure Measure, MeasureRange Range);

/// <summary>
/// One of This PC's before-and-afters: the restarts (or sign-ins) from the previous change up to a group of changes
/// made between two of them, against those after them up to the next change. By the same rules as a game's.
/// </summary>
/// <param name="Reason">Why, in one line: "Boot time down".</param>
/// <param name="Changes">Every change made between the two readings, which one verdict covers.</param>
/// <param name="ChangedBy">When the first reading after the changes was taken: they were made before it.</param>
/// <param name="Before">Readings compared from before the changes.</param>
/// <param name="After">Readings compared from after them.</param>
public sealed record PcComparison(
    Verdict Verdict,
    string Reason,
    IReadOnlyList<ComparedChange> Changes,
    DateTimeOffset ChangedBy,
    int Before,
    int After)
{
    /// <summary>Each number's range, once both sides have the minimum readings; empty until then.</summary>
    public IReadOnlyList<PcRange> Ranges { get; init; } = [];

    /// <summary>
    /// The normal spread was measured on this PC, from an A/A split of the readings before the changes. Otherwise it
    /// is the usual spread for each number until there are enough readings before them.
    /// </summary>
    public bool SpreadMeasured { get; init; }

    /// <summary>
    /// About how many more readings after the changes would settle a "not enough" verdict, or null when it is settled
    /// or more readings after can't settle it.
    /// </summary>
    public int? More { get; init; }
}

/// <summary>Boot time or background load: what was read, and its before-and-afters.</summary>
/// <param name="Readings">The readings that count: real restarts, or sign-ins.</param>
/// <param name="Comparisons">Newest first: one per group of changes made between two readings.</param>
public sealed record PcPart(int Readings, IReadOnlyList<PcComparison> Comparisons)
{
    /// <summary>The Windows or graphics driver update that started the comparison again, or null when none has.</summary>
    public StartedAgain? StartedAgain { get; init; }

    /// <summary>When the newest reading was taken, or null with none yet.</summary>
    public DateTimeOffset? LastAt { get; init; }

    /// <summary>The newest reading's numbers, in the order of <see cref="PcMeasure"/>.</summary>
    public IReadOnlyList<PcValue> Last { get; init; } = [];

    /// <summary>The newest before-and-after since the last update, or null when there is none.</summary>
    [JsonIgnore]
    public PcComparison? Newest => Comparisons.FirstOrDefault(c => StartedAgain is null || c.ChangedBy > StartedAgain.At);
}

/// <summary>One number of a reading.</summary>
public sealed record PcValue(PcMeasure Measure, double Value);

/// <summary>
/// This PC's report: boot time from real restarts and background load after each sign-in, each compared before and
/// after the changes made between them.
/// </summary>
public sealed record ThisPcReport(PcPart BootTime, PcPart BackgroundLoad)
{
    /// <summary>Starts from Fast Startup left out of boot time, since Windows didn't start afresh.</summary>
    public int FastStartups { get; init; }

    /// <summary>Restarts that finished installing an update, left out of boot time since they take longer than usual.</summary>
    public int UpdateRestarts { get; init; }

    /// <summary>Why Windows' log of each start couldn't be read just now, or null when it could.</summary>
    public string? BootLogUnread { get; init; }
}
