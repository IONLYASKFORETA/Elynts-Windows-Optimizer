using Elynt.Core.Memory;

namespace Elynt.Core.Tests;

/// <summary>In-memory memory compression, on as Windows ships it. Null stands for a PC whose memory manager doesn't answer.</summary>
public sealed class FakeMemoryCompression : IMemoryCompression
{
    public bool? Enabled { get; set; } = true;

    public bool? IsEnabled() => Enabled;

    public void Enable() => Set(true);

    public void Disable() => Set(false);

    private void Set(bool enabled)
    {
        if (Enabled is null)
            throw new InvalidOperationException("Windows' memory manager doesn't answer on this PC.");
        Enabled = enabled;
    }
}
