using Elynt.Core.Tweaks;

namespace Elynt.Core.Profiles;

/// <summary>Which cores a per-game profile keeps its game on while it runs.</summary>
public enum CoreChoice
{
    /// <summary>Every core, as Windows chooses: the usual case.</summary>
    AllCores,

    /// <summary>
    /// The CCD with 3D V-Cache, on a Ryzen 9 X3D with two CCDs. Only for games AMD's own steering (its chipset driver,
    /// Game Bar and the Balanced plan) misses.
    /// </summary>
    VCache,

    /// <summary>The P-cores of an Intel processor with P-cores and E-cores. Possible placebo: Windows already favours them for the game in front.</summary>
    PCores,
}

/// <summary>One logical processor as Windows' CPU sets describe it.</summary>
/// <param name="Id">The CPU set's id, which SetProcessDefaultCpuSets takes.</param>
/// <param name="EfficiencyClass">Higher is faster: Intel's P-cores are above its E-cores; equal on a processor without both.</param>
/// <param name="LastLevelCacheBytes">The size of the L3 cache this processor shares: larger on the V-Cache CCD.</param>
public sealed record CpuSet(int Id, int EfficiencyClass, long LastLevelCacheBytes);

/// <summary>The processor's CPU sets (GetSystemCpuSetInformation, with each one's L3 size from GetLogicalProcessorInformationEx).</summary>
public interface ICpuSets
{
    IReadOnlyList<CpuSet> Read();
}

/// <summary>Which cores each <see cref="CoreChoice"/> means on this processor.</summary>
public static class GameCores
{
    /// <summary>The core choice this processor offers besides every core; <see cref="CoreChoice.AllCores"/> when none.</summary>
    public static CoreChoice Offered(HardwareTraits hardware, IReadOnlyList<CpuSet> sets) =>
        hardware.HasFlag(HardwareTraits.DualCcdX3dCpu) && SetsFor(CoreChoice.VCache, sets) is not null ? CoreChoice.VCache
        : hardware.HasFlag(HardwareTraits.IntelCpu) && SetsFor(CoreChoice.PCores, sets) is not null ? CoreChoice.PCores
        : CoreChoice.AllCores;

    /// <summary>
    /// The CPU sets of the chosen cores, or null when the processor doesn't split that way (one L3 size, or one kind of
    /// core), so there is nothing to pick.
    /// </summary>
    public static IReadOnlyList<int>? SetsFor(CoreChoice choice, IReadOnlyList<CpuSet> sets) => choice switch
    {
        CoreChoice.VCache => Biggest(sets, s => s.LastLevelCacheBytes),
        CoreChoice.PCores => Biggest(sets, s => s.EfficiencyClass),
        _ => null,
    };

    private static IReadOnlyList<int>? Biggest(IReadOnlyList<CpuSet> sets, Func<CpuSet, long> measure)
    {
        if (sets.Select(measure).Distinct().Count() < 2)
            return null;
        var biggest = sets.Max(measure);
        return [.. sets.Where(s => measure(s) == biggest).Select(s => s.Id)];
    }
}
