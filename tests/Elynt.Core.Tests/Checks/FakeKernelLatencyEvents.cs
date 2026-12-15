using Elynt.Core.Checks;

namespace Elynt.Core.Tests.Checks;

/// <summary>
/// Windows' kernel DPC, interrupt and hard page fault events, played from a script to the trace running now, as the
/// driver latency test's private trace session would read them. It can also fail to start, with a reason.
/// </summary>
public sealed class FakeKernelLatencyEvents : IKernelLatencyEvents
{
    private Action<KernelLatencyEvent>? _running;
    private string? _failNext;

    /// <summary>How many traces were started.</summary>
    public int Starts { get; private set; }

    /// <summary>A trace is running now.</summary>
    public bool Running => _running is not null;

    /// <summary>The next trace can't start, for this reason.</summary>
    public void FailNext(string reason) => _failNext = reason;

    public IKernelLatencyTrace Start(Action<KernelLatencyEvent> onEvent)
    {
        Starts++;
        if (_failNext is { } reason)
        {
            _failNext = null;
            throw new InvalidOperationException(reason);
        }
        _running = onEvent;
        return new Trace(this, onEvent);
    }

    /// <summary>The trace running now reads these events, in order; with none running they are lost.</summary>
    public void Play(params KernelLatencyEvent[] events)
    {
        foreach (var e in events)
            _running?.Invoke(e);
    }

    /// <summary>One deferred procedure call of a driver's, lasting <paramref name="microseconds"/>.</summary>
    public static KernelLatencyEvent Dpc(string driver, double microseconds, string? description = null) =>
        new(KernelEventKind.Dpc, new DriverModule(driver, description), microseconds);

    /// <summary>One interrupt routine of a driver's, lasting <paramref name="microseconds"/>.</summary>
    public static KernelLatencyEvent Isr(string driver, double microseconds, string? description = null) =>
        new(KernelEventKind.Interrupt, new DriverModule(driver, description), microseconds);

    /// <summary>One hard page fault: a program waited while Windows read its memory back from the disk.</summary>
    public static KernelLatencyEvent HardFault(double microseconds = 2_000) => new(KernelEventKind.HardFault, null, microseconds);

    private sealed class Trace(FakeKernelLatencyEvents events, Action<KernelLatencyEvent> onEvent) : IKernelLatencyTrace
    {
        public void Dispose()
        {
            if (events._running == onEvent)
                events._running = null;
        }
    }
}
