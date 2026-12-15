using Elynt.Core.Checks;

namespace Elynt.Core.Tests.Checks;

/// <summary>
/// A GPU vendor's driver whose cards' speed the test sets as a game goes on, as IGCL on Intel or ADLX on AMD would
/// report it.
/// </summary>
public sealed class FakeGpuSpeed : IGpuSpeed
{
    /// <summary>What every read gives from now on.</summary>
    public List<GpuSpeedReading> Cards { get; } = [];

    public IReadOnlyList<GpuSpeedReading> Read() => [.. Cards];
}
