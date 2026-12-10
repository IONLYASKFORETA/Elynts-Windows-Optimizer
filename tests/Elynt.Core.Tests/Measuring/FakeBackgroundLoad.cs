using Elynt.Core.Measuring;

namespace Elynt.Core.Tests.Measuring;

/// <summary>
/// Windows' performance readings from a script: each read gives the next scripted sample, then the steady one. It
/// notes when each read was taken, and can fail with a reason.
/// </summary>
public sealed class FakeBackgroundLoad(TimeProvider clock) : IBackgroundLoad
{
    private readonly Queue<BackgroundSample> _next = new();
    private BackgroundSample _steady = new(150, 6.0, 2.0);
    private string? _fails;

    /// <summary>When each read was taken, by the clock.</summary>
    public List<DateTimeOffset> ReadAt { get; } = [];

    /// <summary>What every read gives once the scripted samples have been read.</summary>
    public FakeBackgroundLoad Steady(int programs, double memoryInUseGb, double cpuPercent)
    {
        _steady = new(programs, memoryInUseGb, cpuPercent);
        return this;
    }

    /// <summary>The next reads give these, in turn.</summary>
    public FakeBackgroundLoad Then(params BackgroundSample[] samples)
    {
        foreach (var sample in samples)
            _next.Enqueue(sample);
        return this;
    }

    /// <summary>Reads fail for this reason until <see cref="Heal"/>.</summary>
    public void Fail(string reason) => _fails = reason;

    public void Heal() => _fails = null;

    public BackgroundSample Read()
    {
        ReadAt.Add(clock.GetUtcNow());
        if (_fails is { } reason)
            throw new InvalidOperationException(reason);
        return _next.TryDequeue(out var sample) ? sample : _steady;
    }
}
