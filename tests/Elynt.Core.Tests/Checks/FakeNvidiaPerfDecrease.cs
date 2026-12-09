using Elynt.Core.Checks;

namespace Elynt.Core.Tests.Checks;

/// <summary>NVAPI's reasons for slowing each NVIDIA card, as the test sets them.</summary>
public sealed class FakeNvidiaPerfDecrease : INvidiaPerfDecrease
{
    public const uint ThermalProtection = 0x1;
    public const uint PowerControl = 0x2;
    public const uint AcToBattery = 0x4;
    public const uint InsufficientPower = 0x10;

    /// <summary>Each card's flags, in NVAPI's order.</summary>
    public List<uint> Flags { get; } = [];

    public IReadOnlyList<uint> Reasons() => [.. Flags];
}
