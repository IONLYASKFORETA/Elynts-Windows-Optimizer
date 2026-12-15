using System.Globalization;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;

namespace Elynt.Core.Checks;

/// <summary>
/// Windows' kernel events that show a driver holding up the processor: each deferred procedure call (DPC) and interrupt
/// routine (ISR) a driver runs, with how long it ran, and each hard page fault. Read from a private trace session of
/// the app's own, never the shared NT Kernel Logger, so other tools that trace keep theirs. Operating-system telemetry:
/// nothing is installed, and nothing reads or touches a game.
/// </summary>
public interface IKernelLatencyEvents
{
    /// <summary>
    /// Starts a trace. Each event goes to <paramref name="onEvent"/> on the trace's own thread, a buffer at a time, until
    /// the trace is disposed. Any exception means the trace couldn't start, and its message says why in plain words.
    /// </summary>
    IKernelLatencyTrace Start(Action<KernelLatencyEvent> onEvent);
}

/// <summary>A kernel trace under way. Disposing it stops it, once its last events have been passed on.</summary>
public interface IKernelLatencyTrace : IDisposable;

/// <summary>What a kernel event timed.</summary>
public enum KernelEventKind
{
    /// <summary>A driver's deferred procedure call: work an interrupt left for later, run before any program.</summary>
    Dpc,

    /// <summary>A driver's interrupt routine: its device's own call on the processor.</summary>
    Interrupt,

    /// <summary>A program waited while Windows read its memory back from the disk.</summary>
    HardFault,
}

/// <summary>A driver, as the loaded drivers name it.</summary>
/// <param name="File">Its file: "nvlddmkm.sys".</param>
/// <param name="Description">What its file says it is: "NVIDIA Windows Kernel Mode Driver". Null when it says nothing.</param>
public sealed record DriverModule(string File, string? Description);

/// <summary>One kernel event.</summary>
/// <param name="Driver">The driver whose routine ran; null for a hard fault.</param>
/// <param name="Microseconds">How long the routine ran, or the fault's read took.</param>
public readonly record struct KernelLatencyEvent(KernelEventKind Kind, DriverModule? Driver, double Microseconds);

/// <summary>How long the worst driver held up the processor.</summary>
public enum DriverLatencyGrade
{
    /// <summary>The trace saw no driver at work.</summary>
    CantTell,

    /// <summary>No routine ran past 0.5 ms.</summary>
    Fine,

    /// <summary>Some ran past 0.5 ms, none past 1 ms.</summary>
    Some,

    /// <summary>Some ran past 1 ms: long enough for audio to crackle and frames to stutter.</summary>
    High,
}

/// <summary>One driver's DPCs and interrupt routines over the test's minute.</summary>
/// <param name="Driver">Its file: "nvlddmkm.sys".</param>
/// <param name="Description">What its file says it is, or null.</param>
/// <param name="LongestDpcMs">Its longest DPC, or 0 when it ran none.</param>
/// <param name="LongestIsrMs">Its longest interrupt routine, or 0 when it ran none.</param>
/// <param name="Dpcs">How many DPCs it ran.</param>
/// <param name="Interrupts">How many interrupt routines it ran.</param>
/// <param name="OverHalfMs">How many of either ran longer than 0.5 ms.</param>
/// <param name="OverOneMs">How many of either ran longer than 1 ms.</param>
public sealed record DriverLatency(
    string Driver, string? Description, double LongestDpcMs, double LongestIsrMs, int Dpcs, int Interrupts, int OverHalfMs, int OverOneMs)
{
    /// <summary>The longest it held up the processor at once.</summary>
    [JsonIgnore]
    public double LongestMs => Math.Max(LongestDpcMs, LongestIsrMs);

    /// <summary>The driver as the words name it: "NVIDIA Windows Kernel Mode Driver (nvlddmkm.sys)".</summary>
    [JsonIgnore]
    public string Named => Description is { Length: > 0 } description ? $"{description} ({Driver})" : Driver;
}

/// <summary>
/// The driver latency test's last run: a minute of each driver's DPC and interrupt times, the worst first, and the
/// hard page faults.
/// </summary>
/// <param name="RanAt">When the test started.</param>
/// <param name="Grade">How long the worst driver held up the processor.</param>
/// <param name="Verdict">What it found, in plain words. When the test didn't finish, why, and that nothing was changed.</param>
public sealed record DriverLatencyResult(DateTimeOffset RanAt, DriverLatencyGrade Grade, string Verdict)
{
    /// <summary>
    /// The trace ran its whole minute, so the result is kept. False when it couldn't start, a game was measured or one
    /// started part-way: <see cref="Verdict"/> says why, and the last result stays.
    /// </summary>
    public bool Finished { get; init; } = true;

    /// <summary>The drivers that held up the processor longest, the worst first: at most <see cref="DriverLatencyTest.Listed"/>.</summary>
    public IReadOnlyList<DriverLatency> Drivers { get; init; } = [];

    /// <summary>How many times a program waited while Windows read its memory back from the disk.</summary>
    public int HardFaults { get; init; }

    /// <summary>What to do about the worst driver, once it went past 1 ms; null otherwise.</summary>
    public string? Advice { get; init; }
}

/// <summary>
/// The driver latency test: a minute of Windows' kernel DPC, interrupt and hard page fault events in a private trace
/// session, summed per driver as they come, then the worst driver named. It never runs while a game is measured, and
/// stops when one starts, as tracing every DPC costs a little processor time a play session would count.
/// </summary>
internal sealed class DriverLatencyTest(IKernelLatencyEvents kernel, Measuring.LiveFeed live, TimeProvider clock, ILogger log)
{
    /// <summary>How long the trace runs.</summary>
    public const int Seconds = 60;

    /// <summary>A routine longer than this is counted: half a millisecond, where audio with a small buffer starts to crackle (inference).</summary>
    public const double HalfMs = 0.5;

    /// <summary>A routine longer than this is long enough to make audio crackle and frames stutter (inference).</summary>
    public const double OneMs = 1;

    /// <summary>How many drivers the result lists, the worst first.</summary>
    public const int Listed = 5;

    /// <summary>What the test says each second while it runs.</summary>
    private const string Step = "Timing each driver. Use the PC as usual, but don't start a game";

    public async Task<DriverLatencyResult> RunAsync(IProgress<TestProgress>? progress, CancellationToken cancellation)
    {
        var ranAt = clock.GetUtcNow();
        if (live.Playing() is { } game)
            return NotFinished(ranAt,
                $"{game.Name} is being measured now, and tracing every driver would cost it a little processor time. Run the " +
                "test once the game has closed. Nothing was traced or changed.");

        var tally = new Tally();
        IKernelLatencyTrace trace;
        try
        {
            trace = kernel.Start(tally.Add);
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "The driver latency test's kernel trace couldn't start");
            return NotFinished(ranAt, $"The test couldn't start Windows' kernel trace: {ex.Message} Nothing was changed.");
        }
        Measuring.MeasuredGame? started;
        using (trace)
            started = await TimeAsync(progress, cancellation);
        if (started is not null)
            return NotFinished(ranAt,
                $"{started.Name} started, so the test stopped part-way rather than slow the game. Run it again once the game " +
                "has closed. Nothing was changed.");

        var result = tally.Result(ranAt);
        log.LogInformation("Driver latency test: {Grade}, worst {Driver} at {Ms} ms, {HardFaults} hard faults",
            result.Grade, result.Drivers.FirstOrDefault()?.Driver, result.Drivers.FirstOrDefault()?.LongestMs, result.HardFaults);
        return result;
    }

    /// <summary>A test that didn't run its minute: nothing is kept, and the verdict says why.</summary>
    public static DriverLatencyResult NotFinished(DateTimeOffset ranAt, string why) =>
        new(ranAt, DriverLatencyGrade.CantTell, why) { Finished = false };

    /// <summary>
    /// Lets the trace run its minute on the PC's clock, reporting each second. Returns the game that started part-way, if
    /// one did, which ends the minute early.
    /// </summary>
    private async Task<Measuring.MeasuredGame?> TimeAsync(IProgress<TestProgress>? progress, CancellationToken cancellation)
    {
        var gate = new Lock();
        var done = new TaskCompletionSource<Measuring.MeasuredGame?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var tick = 0;

        void Tick()
        {
            lock (gate)
            {
                if (done.Task.IsCompleted)
                    return;
                if (live.Playing() is { } game)
                {
                    done.TrySetResult(game);
                    return;
                }
                if (tick == Seconds)
                {
                    done.TrySetResult(null);
                    return;
                }
                progress?.Report(new(TestIds.DriverLatency, Step, Seconds - tick, (double)tick / Seconds));
                tick++;
            }
        }

        using var stop = cancellation.Register(() => done.TrySetCanceled(cancellation));
        Tick();
        await using (clock.CreateTimer(_ => Tick(), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1)))
            return await done.Task;
    }

    /// <summary>Each driver's routines so far, summed on the trace's thread as they come.</summary>
    private sealed class Tally
    {
        private readonly Lock _gate = new();
        private readonly Dictionary<string, Driver> _drivers = new(StringComparer.OrdinalIgnoreCase);
        private int _hardFaults;

        public void Add(KernelLatencyEvent e)
        {
            lock (_gate)
            {
                if (e.Kind == KernelEventKind.HardFault)
                {
                    _hardFaults++;
                    return;
                }
                if (e.Driver is not { } module)
                    return;
                if (!_drivers.TryGetValue(module.File, out var driver))
                    _drivers[module.File] = driver = new Driver(module);
                driver.Add(e.Kind, e.Microseconds / 1000);
            }
        }

        public DriverLatencyResult Result(DateTimeOffset ranAt)
        {
            lock (_gate)
            {
                var drivers = _drivers.Values.Select(d => d.View())
                    .OrderByDescending(d => d.LongestMs).ThenByDescending(d => d.OverOneMs).ThenByDescending(d => d.OverHalfMs)
                    .Take(Listed)
                    .ToList();
                var grade = drivers.Count == 0 ? DriverLatencyGrade.CantTell
                    : drivers[0].LongestMs > OneMs ? DriverLatencyGrade.High
                    : drivers[0].LongestMs > HalfMs ? DriverLatencyGrade.Some
                    : DriverLatencyGrade.Fine;
                return new(ranAt, grade, Verdict(grade, drivers.FirstOrDefault()))
                {
                    Drivers = drivers,
                    HardFaults = _hardFaults,
                    Advice = grade == DriverLatencyGrade.High ? UpdateAdvice : null,
                };
            }
        }
    }

    private sealed class Driver(DriverModule module)
    {
        private double _longestDpc;
        private double _longestIsr;
        private int _dpcs;
        private int _interrupts;
        private int _overHalf;
        private int _overOne;

        public void Add(KernelEventKind kind, double ms)
        {
            if (kind == KernelEventKind.Dpc)
            {
                _dpcs++;
                _longestDpc = Math.Max(_longestDpc, ms);
            }
            else
            {
                _interrupts++;
                _longestIsr = Math.Max(_longestIsr, ms);
            }
            if (ms > HalfMs)
                _overHalf++;
            if (ms > OneMs)
                _overOne++;
        }

        public DriverLatency View() =>
            new(module.File, module.Description, _longestDpc, _longestIsr, _dpcs, _interrupts, _overHalf, _overOne);
    }

    private static string Verdict(DriverLatencyGrade grade, DriverLatency? worst) => (grade, worst) switch
    {
        (DriverLatencyGrade.Fine, { } fine) =>
            $"No driver held up the processor for long: the longest was {Ms(fine.LongestMs)} ms, by {fine.Named}. Drivers are " +
            "unlikely to make sound crackle or games stutter on this PC.",
        (DriverLatencyGrade.Some, { } some) =>
            $"{some.Named} held up the processor for up to {Ms(some.LongestMs)} ms, and went over half a millisecond " +
            $"{Times(some.OverHalfMs)} in the minute. That is usually harmless, though sound set to a very small buffer can crackle.",
        (DriverLatencyGrade.High, { } high) =>
            $"{high.Named} held up the processor for up to {Ms(high.LongestMs)} ms, and went over 1 ms {Times(high.OverOneMs)} in " +
            "the minute. That is long enough to make sound crackle and games stutter.",
        _ => "The trace saw no driver at work, so the test can't tell. Run it again.",
    };

    /// <summary>What to do about a driver past 1 ms. A driver's own fix is the maker's: the app never changes drivers here.</summary>
    private const string UpdateAdvice =
        "Update that driver from the maker of its device, or from the PC's maker for a laptop. To be sure it is the cause, " +
        "switch the device off in Device Manager (or unplug it) and run the test again.";

    private static string Times(int count) => count == 1 ? "once" : $"{count} times";

    private static string Ms(double ms) => ms.ToString("0.00", CultureInfo.InvariantCulture);
}
