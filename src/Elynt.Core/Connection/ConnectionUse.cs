using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json.Serialization;
using Elynt.Core.Games;
using Microsoft.Extensions.Logging;

namespace Elynt.Core.Connection;

/// <summary>
/// What one program other than the game sent and received over the internet during a play session. It was named while
/// it ran, so a program that closed mid-match is still named.
/// </summary>
/// <param name="Name">"Microsoft OneDrive", "Steam", "Windows Update".</param>
/// <param name="ExePath">
/// Its .exe, or null when Windows gave none (its own System process, or a program it wouldn't name).
/// </param>
/// <param name="SentBytes">What it uploaded.</param>
/// <param name="ReceivedBytes">What it downloaded.</param>
public sealed record ProgramTransfer(string Name, string? ExePath, long SentBytes, long ReceivedBytes)
{
    /// <summary>The Windows service it is named for, a Service Host's (e.g. "DoSvc"); null for any other program.</summary>
    public string? Service { get; init; }

    /// <summary>
    /// What it moved, each way it moved at least <see cref="ConnectionUse.NamedFrom"/>, the bigger first: "Microsoft
    /// OneDrive uploaded 1.2 GB", "Steam downloaded 3.4 GB and uploaded 20 MB".
    /// </summary>
    [JsonIgnore]
    public string Moved
    {
        get
        {
            var ways = new[] { (Bytes: SentBytes, Word: "uploaded"), (Bytes: ReceivedBytes, Word: "downloaded") }
                .Where(way => way.Bytes >= ConnectionUse.NamedFrom)
                .OrderByDescending(way => way.Bytes)
                .Select(way => $"{way.Word} {ConnectionUse.Size(way.Bytes)}");
            return $"{Name} {string.Join(" and ", ways)}";
        }
    }
}

/// <summary>A program moving a lot over the connection right now, as the live readout shows it.</summary>
/// <param name="SentBytesPerSecond">Its upload speed over the last few seconds.</param>
/// <param name="ReceivedBytesPerSecond">Its download speed over the last few seconds.</param>
public sealed record ProgramRate(string Name, double SentBytesPerSecond, double ReceivedBytesPerSecond);

/// <summary>
/// Counts what every program but the game sends and receives over the internet while the game runs, from the same
/// kernel network events as the connection check, for the live readout's big transfers and the session's totals. Only
/// sums are kept, never packets: a fast download is tens of thousands of packets a second. Each program is named on
/// the check's next second after its first packet, while it still runs, so one that closes mid-match keeps its name.
/// Traffic on the home network (a NAS, another PC) and loopback are left out: they never cross the line to the
/// internet the game plays over.
/// </summary>
public sealed class ConnectionUse
{
    /// <summary>
    /// A program that moved at least this much one way is kept with the session and named in its report: 10 MB, over
    /// the few megabytes of web pages, chat and telemetry a match sees.
    /// </summary>
    public const long NamedFrom = 10 * MB;

    /// <summary>
    /// A program moving at least this fast, one way, over the last few seconds shows in the live readout: 1 Mbit/s, well
    /// over the well under 1 Mbit/s a game itself or a voice chat uses, so what shows is a transfer.
    /// </summary>
    public const double LiveFrom = 1_000_000 / 8.0;

    /// <summary>The live readout shows at most this many programs, the busiest first.</summary>
    public const int LiveTop = 3;

    /// <summary>The session keeps at most this many programs, the busiest first.</summary>
    public const int Kept = 5;

    /// <summary>The live speeds are over this many seconds, so a burst of buffered events doesn't read as a spike.</summary>
    private const int RateSeconds = 5;

    private const long MB = 1L << 20;
    private const long GB = 1L << 30;

    /// <summary>The services that name a Service Host "Windows Update".</summary>
    public static readonly IReadOnlySet<string> WindowsUpdateServices =
        new HashSet<string>(["wuauserv", "DoSvc", "UsoSvc", "WaaSMedicSvc"], StringComparer.OrdinalIgnoreCase);

    /// <summary>The name of a program Windows didn't name.</summary>
    public const string Unnamed = "An unnamed program";

    private readonly int _game;
    private readonly INetworkEvents _events;
    private readonly ILogger _log;
    private readonly ConcurrentDictionary<int, Counter> _processes = new();
    private readonly Lock _naming = new();

    /// <summary>Each program's sums at each of the last few seconds, oldest first, for its speed now.</summary>
    private readonly Queue<Dictionary<Program, (long Sent, long Received)>> _seconds = new([[]]);

    private bool _namingFailed;

    /// <param name="gameProcessId">The game's own process, whose traffic is the connection check's and isn't counted.</param>
    /// <param name="events">Names each process while it runs.</param>
    internal ConnectionUse(int gameProcessId, INetworkEvents events, ILogger log)
    {
        _game = gameProcessId;
        _events = events;
        _log = log;
    }

    /// <summary>One packet, on the capture's thread: only added to its process's sums.</summary>
    internal void Add(NetworkPacket packet)
    {
        if (packet.ProcessId == _game || !PingSeries.IsInternet(PingSeries.Plain(packet.Remote)))
            return;
        var counter = _processes.GetOrAdd(packet.ProcessId, static _ => new Counter());
        if (packet.Direction == PacketDirection.Sent)
            Interlocked.Add(ref counter.Sent, packet.Bytes);
        else
            Interlocked.Add(ref counter.Received, packet.Bytes);
    }

    /// <summary>
    /// Each second: names the programs first seen since the last, and gives those moving at least
    /// <see cref="LiveFrom"/> one way over the last few seconds, the busiest first.
    /// </summary>
    internal IReadOnlyList<ProgramRate> Tick()
    {
        lock (_naming)
        {
            var now = Sums();
            _seconds.Enqueue(now);
            if (_seconds.Count > RateSeconds + 1)
                _seconds.Dequeue();
            var then = _seconds.Peek();
            var seconds = _seconds.Count - 1;
            return [.. now
                .Select(program =>
                {
                    var before = then.GetValueOrDefault(program.Key);
                    return new ProgramRate(program.Key.Name,
                        (program.Value.Sent - before.Sent) / (double)seconds, (program.Value.Received - before.Received) / (double)seconds);
                })
                .Where(rate => Math.Max(rate.SentBytesPerSecond, rate.ReceivedBytesPerSecond) >= LiveFrom)
                .OrderByDescending(rate => rate.SentBytesPerSecond + rate.ReceivedBytesPerSecond)
                .ThenBy(rate => rate.Name, StringComparer.Ordinal)
                .Take(LiveTop)];
        }
    }

    /// <summary>
    /// What each program moved while the game ran, once the capture has stopped: those that moved at least
    /// <see cref="NamedFrom"/> one way, the busiest first.
    /// </summary>
    internal IReadOnlyList<ProgramTransfer> Totals()
    {
        lock (_naming)
        {
            return [.. Sums()
                .Where(program => Math.Max(program.Value.Sent, program.Value.Received) >= NamedFrom)
                .OrderByDescending(program => program.Value.Sent + program.Value.Received)
                .ThenBy(program => program.Key.Name, StringComparer.Ordinal)
                .Take(Kept)
                .Select(program => new ProgramTransfer(program.Key.Name, program.Key.ExePath, program.Value.Sent, program.Value.Received)
                {
                    Service = program.Key.Service,
                })];
        }
    }

    /// <summary>Each program's sums so far, naming any process seen for the first time. Under the naming lock.</summary>
    private Dictionary<Program, (long Sent, long Received)> Sums()
    {
        var sums = new Dictionary<Program, (long Sent, long Received)>();
        foreach (var (processId, counter) in _processes)
        {
            var program = counter.Program ??= Name(processId);
            var sum = sums.GetValueOrDefault(program);
            sums[program] = (sum.Sent + Interlocked.Read(ref counter.Sent), sum.Received + Interlocked.Read(ref counter.Received));
        }
        return sums;
    }

    /// <summary>
    /// A process's program, as people know it: a Service Host by the service it runs (its Windows Update services all
    /// as "Windows Update"), any other program by its .exe's description, else its file name.
    /// </summary>
    private Program Name(int processId)
    {
        NetworkProgram? program;
        try
        {
            program = _events.ProgramOf(processId);
        }
        catch (Exception ex)
        {
            if (!_namingFailed)
                _log.LogWarning(ex, "Couldn't name the program running as process {ProcessId}", processId);
            _namingFailed = true;
            program = null;
        }
        if (program is null)
            return new Program(Unnamed, null, null);
        if (program.Services.FirstOrDefault(s => WindowsUpdateServices.Contains(s.Name)) is { } update)
            return new Program("Windows Update", program.ExePath, update.Name);
        if (program.Services.FirstOrDefault() is { } service)
            return new Program(service.DisplayName, program.ExePath, service.Name);
        if (!string.IsNullOrWhiteSpace(program.Description))
            return new Program(program.Description.Trim(), program.ExePath, null);
        return new Program(program.ExePath is { } exe ? Path.GetFileNameWithoutExtension(WinPath.FileName(exe)) : Unnamed, program.ExePath, null);
    }

    /// <summary>A size as Windows shows it: "1.2 GB", "300 MB", "640 KB".</summary>
    public static string Size(long bytes) => bytes switch
    {
        >= GB => $"{(bytes / (double)GB).ToString("0.#", CultureInfo.InvariantCulture)} GB",
        >= MB => $"{(bytes / (double)MB).ToString("0", CultureInfo.InvariantCulture)} MB",
        _ => $"{(bytes / 1024.0).ToString("0", CultureInfo.InvariantCulture)} KB",
    };

    /// <summary>A speed as Windows shows it: "4.2 MB/s", "640 KB/s".</summary>
    public static string Rate(double bytesPerSecond) => bytesPerSecond >= MB
        ? $"{(bytesPerSecond / MB).ToString("0.#", CultureInfo.InvariantCulture)} MB/s"
        : $"{(bytesPerSecond / 1024).ToString("0", CultureInfo.InvariantCulture)} KB/s";

    /// <summary>One process's sums, added to on the capture's thread.</summary>
    private sealed class Counter
    {
        public long Sent;
        public long Received;

        /// <summary>Its program, once named. Under the naming lock.</summary>
        public Program? Program;
    }

    /// <summary>A program as the sums group it: two processes of one program (or a program that restarted) count once.</summary>
    private sealed record Program(string Name, string? ExePath, string? Service)
    {
        public bool Equals(Program? other) =>
            other is not null && Name == other.Name && string.Equals(ExePath, other.ExePath, StringComparison.OrdinalIgnoreCase);

        public override int GetHashCode() => HashCode.Combine(Name, ExePath?.ToUpperInvariant());
    }
}
