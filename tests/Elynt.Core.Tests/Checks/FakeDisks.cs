using Elynt.Core.Checks;

namespace Elynt.Core.Tests.Checks;

/// <summary>The PC's fixed drives in memory.</summary>
public sealed class FakeDisks : IDisks
{
    private const long Gb = 1024L * 1024 * 1024;

    public List<Volume> All { get; } = [];

    public IReadOnlyList<Volume> Volumes() => All;

    /// <summary>Adds a drive of <paramref name="totalGb"/> with <paramref name="freePercent"/> of it free.</summary>
    public FakeDisks Drive(string root, DriveMedia media, double freePercent, bool windows = false, long totalGb = 1000)
    {
        All.Add(new Volume(root, (long)(totalGb * Gb * freePercent / 100), totalGb * Gb, media, windows));
        return this;
    }
}
