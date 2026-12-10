using Elynt.Core.Checks;

namespace Elynt.Core.Tests.Checks;

/// <summary>The PC's memory as Windows' counters give it, as the test sets it while a game runs.</summary>
public sealed class FakeMemoryUse : IMemoryUse
{
    /// <summary>What every read gives from now on; null fails the read, as when Windows' counters can't be read.</summary>
    public MemoryReading? Now { get; set; }

    public MemoryReading Read() => Now ?? throw new InvalidOperationException("Windows' memory counters couldn't be read.");
}
