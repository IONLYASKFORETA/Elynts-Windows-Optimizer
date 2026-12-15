using Elynt.Core.Checks;

namespace Elynt.Core.Tests.Checks;

/// <summary>How busy each program keeps each graphics chip, as Windows' GPU Engine counters would give it.</summary>
public sealed class FakeGameGpuUse : IGameGpuUse
{
    /// <summary>The graphics chips Windows lists, each with how busy each program keeps it (none: not at all).</summary>
    public List<(string Chip, bool Integrated, Dictionary<int, double> ByProcess)> Chips { get; } = [];

    /// <summary>Adds a chip, idle until the test sets a program's use of it.</summary>
    public FakeGameGpuUse Chip(string name, bool integrated)
    {
        Chips.Add((name, integrated, []));
        return this;
    }

    /// <summary>From now on <paramref name="processId"/> keeps <paramref name="chip"/> this busy.</summary>
    public void Use(int processId, string chip, double percent) => Chips.Single(c => c.Chip == chip).ByProcess[processId] = percent;

    public IReadOnlyList<GpuChipUse> Read(int processId) =>
        [.. Chips.Select(chip => new GpuChipUse(chip.Chip, chip.Integrated, chip.ByProcess.GetValueOrDefault(processId)))];
}
