using Elynt.Core.Measuring;

namespace Elynt.Core.Tests.Measuring;

/// <summary>
/// Windows' log of each start (Diagnostics-Performance event 100), from a script: real restarts, starts from Fast
/// Startup and restarts that finished installing an update. It can also fail to be read, with a reason.
/// </summary>
public sealed class FakeBootEvents : IBootEvents
{
    private readonly List<BootRecord> _boots = [];
    private string? _fails;

    /// <summary>A real restart (or a start from a full shutdown) that began at <paramref name="at"/>.</summary>
    public FakeBootEvents Restart(DateTimeOffset at, double seconds) => Add(new BootRecord(at, TimeSpan.FromSeconds(seconds), BootKind.Restart));

    /// <summary>A start from Fast Startup, which wakes a saved Windows rather than starting it afresh.</summary>
    public FakeBootEvents FastStartup(DateTimeOffset at, double seconds) =>
        Add(new BootRecord(at, TimeSpan.FromSeconds(seconds), BootKind.FastStartup));

    /// <summary>A restart that finished installing an update, which takes longer than usual.</summary>
    public FakeBootEvents AfterUpdate(DateTimeOffset at, double seconds) =>
        Add(new BootRecord(at, TimeSpan.FromSeconds(seconds), BootKind.AfterUpdate));

    /// <summary>The log can't be read until <see cref="Heal"/>, for this reason.</summary>
    public void Fail(string reason) => _fails = reason;

    public void Heal() => _fails = null;

    /// <summary>The log has rolled over: its oldest boots are gone from it.</summary>
    public void Forget(int oldest) => _boots.RemoveRange(0, Math.Min(oldest, _boots.Count));

    public IReadOnlyList<BootRecord> Boots() => _fails is { } reason ? throw new InvalidOperationException(reason) : [.. _boots];

    private FakeBootEvents Add(BootRecord boot)
    {
        _boots.Add(boot);
        return this;
    }
}
