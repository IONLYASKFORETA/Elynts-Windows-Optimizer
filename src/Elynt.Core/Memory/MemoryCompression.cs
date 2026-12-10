using Elynt.Core.Journal;
using Elynt.Core.Tweaks;

namespace Elynt.Core.Memory;

/// <summary>
/// Windows' memory compression, as its memory manager agent (MMAgent) sets it for the whole PC. The real adapter wraps
/// the documented MMAgent cmdlets; the fake holds in-memory state. A change takes effect when Windows next starts.
/// </summary>
public interface IMemoryCompression
{
    /// <summary>Whether Windows is set to compress memory, or null when its memory manager doesn't answer here.</summary>
    bool? IsEnabled();

    void Enable();

    void Disable();
}

/// <summary>Stands in when no memory manager adapter is wired up: this PC can't tell.</summary>
public sealed class NoMemoryCompression : IMemoryCompression
{
    public bool? IsEnabled() => null;

    public void Enable() => throw new NotSupportedException("Windows' memory manager isn't available here.");

    public void Disable() => throw new NotSupportedException("Windows' memory manager isn't available here.");
}

/// <summary>Turns Windows' memory compression on or off for the whole PC. Undo puts back what it was.</summary>
public sealed record MemoryCompressionStep(bool Enabled) : TweakStep
{
    public override ChangeTarget Target => new MemoryCompressionTarget(Enabled);

    public override string DescribeChange() =>
        $"Turn memory compression {(Enabled ? "on" : "off")} ({(Enabled ? "Enable" : "Disable")}-MMAgent -MemoryCompression), " +
        "from the next restart";

    public override string? WhyNotHere(SystemAdapters system) =>
        system.MemoryCompression.IsEnabled() is null ? "Windows' memory manager doesn't say whether it compresses memory on this PC." : null;

    public override bool IsApplied(SystemAdapters system) => system.MemoryCompression.IsEnabled() == Enabled;

    public override StepRecord Capture(SystemAdapters system) =>
        new MemoryCompressionRecord(system.MemoryCompression.IsEnabled(), Enabled);

    public override void Apply(SystemAdapters system) => Set(system.MemoryCompression, Enabled);

    internal static void Set(IMemoryCompression memory, bool enabled)
    {
        if (enabled)
            memory.Enable();
        else
            memory.Disable();
    }
}

/// <param name="Before">Whether memory compression was on, or null when Windows didn't say.</param>
/// <param name="After">What the app set.</param>
public sealed record MemoryCompressionRecord(bool? Before, bool After) : StepRecord
{
    /// <summary>Memory compression is one setting for the whole PC.</summary>
    public override bool AffectsEveryAccount() => true;

    public override string? FindConflict(SystemAdapters system)
    {
        var now = system.MemoryCompression.IsEnabled();
        return now == After || now == Before
            ? null
            : $"Something else turned memory compression {(now == true ? "on" : "off")} since the app changed it.";
    }

    public override void Undo(SystemAdapters system)
    {
        if (Before is not { } before || system.MemoryCompression.IsEnabled() == before)
            return;
        MemoryCompressionStep.Set(system.MemoryCompression, before);
    }
}
