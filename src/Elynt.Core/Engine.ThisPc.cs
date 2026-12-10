using Elynt.Core.Journal;
using Elynt.Core.Measuring;
using Microsoft.Extensions.Logging;

namespace Elynt.Core;

/// <summary>
/// The service's side of This PC: reading the background load after each sign-in and keeping each start of Windows.
/// On the Engine command surface, so tests and the service reach them through the same seam, but off the pipe.
/// </summary>
public interface IThisPcRecording
{
    /// <summary>
    /// Reads the background load after a sign-in: waits until 5 minutes after <paramref name="signedInAt"/>, so startup
    /// programs have settled, then reads the programs running, memory in use and CPU every 5 seconds for 2 minutes and
    /// keeps the middle of each for This PC (a first read at 5 minutes only starts the CPU's count). Nothing is kept, and null is returned, when the service learned of the
    /// sign-in too late, a measured game is played meanwhile, or the readings fail.
    /// </summary>
    Task<SignInReading?> RecordBackgroundLoadAsync(DateTimeOffset signedInAt, CancellationToken cancellation = default);

    /// <summary>
    /// Keeps the starts in Windows' log not kept yet, with the Windows build and graphics driver now, so an update
    /// starts the comparison again. The service calls it soon after each start.
    /// </summary>
    void RecordBoots();
}

/// <summary>This PC, the first row on Results: boot time and background load, outside games.</summary>
public partial interface IEngine : IThisPcRecording
{
    /// <summary>
    /// This PC's report: boot time from real restarts (Fast Startup and restarts that finish an update left out) and the
    /// background load after each sign-in, each compared before and after the changes in this account's Undo history
    /// made between them, by the same rules as games. Reads any new starts from Windows' log first.
    /// </summary>
    ThisPcReport GetThisPcReport();
}

/// <summary>This PC's commands. Its readings are the whole PC's; the changes compared are this account's Undo history.</summary>
public sealed partial class Engine
{
    /// <summary>The background load is read this long after sign-in, once startup programs have settled.</summary>
    public static readonly TimeSpan BackgroundLoadAfter = TimeSpan.FromMinutes(5);

    /// <summary>The background load is read over this long.</summary>
    public static readonly TimeSpan BackgroundLoadFor = TimeSpan.FromMinutes(2);

    /// <summary>A reading of the background load is taken this often over those 2 minutes.</summary>
    public static readonly TimeSpan BackgroundLoadEvery = TimeSpan.FromSeconds(5);

    private readonly IThisPcStore _thisPc = thisPc ?? new InMemoryThisPcStore();

    public async Task<SignInReading?> RecordBackgroundLoadAsync(DateTimeOffset signedInAt, CancellationToken cancellation = default)
    {
        if (system.BackgroundLoad is not { } load)
            return null;
        var wait = signedInAt + BackgroundLoadAfter - _clock.GetUtcNow();
        if (wait < TimeSpan.Zero)
        {
            _log.LogInformation("Not reading the background load: the sign-in at {SignedIn} was more than 5 minutes ago", signedInAt);
            return null;
        }

        var gate = new Lock();
        var samples = new List<BackgroundSample>();
        // One more than the readings kept: the first only starts the CPU's count, which Windows measures between two reads.
        var count = (int)(BackgroundLoadFor / BackgroundLoadEvery) + 1;
        // True once every reading is in; false when the sign-in is left out.
        var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Tick()
        {
            lock (gate)
            {
                if (done.Task.IsCompleted)
                    return;
                if (_live.Playing() is { } game)
                {
                    _log.LogInformation("Not reading the background load: {Game} is being played", game.Name);
                    done.TrySetResult(false);
                    return;
                }
                try
                {
                    samples.Add(load.Read());
                }
                catch (Exception ex)
                {
                    _log.LogWarning(ex, "Couldn't read the background load");
                    done.TrySetResult(false);
                    return;
                }
                if (samples.Count == count)
                    done.TrySetResult(true);
            }
        }

        bool read;
        using (cancellation.Register(() => done.TrySetCanceled(cancellation)))
        await using (_clock.CreateTimer(_ => Tick(), null, wait, BackgroundLoadEvery))
            read = await done.Task;
        if (!read)
            return null;

        samples.RemoveAt(0);
        var reading = new SignInReading(
            signedInAt,
            BeforeAndAfter.Median([.. samples.Select(s => (double)s.Programs)]),
            BeforeAndAfter.Median([.. samples.Select(s => s.MemoryInUseGb)]),
            BeforeAndAfter.Median([.. samples.Select(s => s.CpuPercent)]),
            Versioned(() => system.System.OsBuild),
            Versioned(GpuDriver));
        _thisPc.Update(book => book.SignIns.Any(s => s.SignedInAt == signedInAt) ? book : book with { SignIns = [.. book.SignIns, reading] });
        _log.LogInformation("Kept the background load after the sign-in at {SignedIn}: {Programs} programs, {Memory} GB, {Cpu}% CPU",
            signedInAt, reading.Programs, reading.MemoryInUseGb, reading.IdleCpuPercent);
        // Windows has logged the start before this sign-in by now.
        ReadBootLog();
        return reading;
    }

    public void RecordBoots() => ReadBootLog();

    public ThisPcReport GetThisPcReport()
    {
        var unread = ReadBootLog();
        var book = _thisPc.Load();
        var entries = journal.EntriesFor(user);
        var names = entries.ToDictionary(e => e.Id);
        string Name(SessionChange change) =>
            names.TryGetValue(change.Id, out var entry) ? History.NameOf(entry)
            : catalogue.TryGet(change.TweakId, out var tweak) ? tweak.Name
            : change.TweakId;
        SessionTags Tags(DateTimeOffset at, string? osBuild, string? gpuDriver) =>
            new(ChangesOnAt(entries, at), null, null, osBuild, gpuDriver, null);

        var boots = book.Boots.Where(b => b.Kind == BootKind.Restart)
            .Select(b => new PcPoint(b.StartedAt, Tags(b.StartedAt, b.OsBuild, b.GpuDriver), [b.Seconds]));
        var signIns = book.SignIns
            .Select(s => new PcPoint(s.SignedInAt, Tags(s.SignedInAt, s.OsBuild, s.GpuDriver), [s.Programs, s.MemoryInUseGb, s.IdleCpuPercent]));
        return new ThisPcReport(
            PcBeforeAndAfter.Of(boots, PcBeforeAndAfter.Boots, Name, _resampleSeed),
            PcBeforeAndAfter.Of(signIns, PcBeforeAndAfter.SignIns, Name, _resampleSeed))
        {
            FastStartups = book.Boots.Count(b => b.Kind == BootKind.FastStartup),
            UpdateRestarts = book.Boots.Count(b => b.Kind == BootKind.AfterUpdate),
            BootLogUnread = unread,
        };
    }

    /// <summary>
    /// The changes in this account's Undo history that were in place at a moment: made before it, and not undone,
    /// replaced or put back by then. A per-game profile's temporary changes stand for the profile, not for This PC.
    /// </summary>
    private static List<SessionChange> ChangesOnAt(IEnumerable<JournalEntry> entries, DateTimeOffset at) =>
    [
        .. entries
            .Where(e => !e.Temporary && e.Status != EntryStatus.RolledBack && e.AppliedAt < at && (e.ClosedAt is null || e.ClosedAt > at))
            .Select(e => new SessionChange(e.Id, e.TweakId)),
    ];

    /// <summary>
    /// Keeps the starts in Windows' log that This PC hasn't kept yet, each with the Windows build and graphics driver
    /// now, which an update changes. Returns why the log couldn't be read, or null when it could (or there is none).
    /// </summary>
    private string? ReadBootLog()
    {
        if (system.BootEvents is not { } log)
            return null;
        IReadOnlyList<BootRecord> boots;
        try
        {
            boots = log.Boots();
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Couldn't read Windows' log of each start");
            return ex.Message;
        }
        var (osBuild, gpuDriver) = (Versioned(() => system.System.OsBuild), Versioned(GpuDriver));
        _thisPc.Update(book =>
        {
            var newest = book.Boots.Count == 0 ? DateTimeOffset.MinValue : book.Boots.Max(b => b.StartedAt);
            var added = boots.Where(b => b.StartedAt > newest)
                .Select(b => new BootReading(b.StartedAt, Math.Round(b.Duration.TotalSeconds, 1), b.Kind, osBuild, gpuDriver))
                .ToList();
            return added.Count == 0 ? book : book with { Boots = [.. book.Boots, .. added] };
        });
        return null;
    }

    /// <summary>A version that tags a reading, or null when it can't be read.</summary>
    private string? Versioned(Func<string?> read)
    {
        try
        {
            return read() is { Length: > 0 } value ? value : null;
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Couldn't read a version for This PC's readings");
            return null;
        }
    }
}
