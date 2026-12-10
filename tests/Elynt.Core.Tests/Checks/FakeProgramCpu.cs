using Elynt.Core.Checks;

namespace Elynt.Core.Tests.Checks;

/// <summary>Each running program's share of the processor, as the test sets it while a game runs.</summary>
public sealed class FakeProgramCpu : IProgramCpu
{
    /// <summary>What every read gives from now on.</summary>
    public List<ProgramCpu> Programs { get; } = [];

    public IReadOnlyList<ProgramCpu> Read() => [.. Programs];
}
