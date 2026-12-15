using Elynt.Core.Checks;

namespace Elynt.Windows;

/// <summary>
/// NVAPI's reasons the driver slowed each NVIDIA card (<c>NvAPI_GPU_GetPerfDecreaseInfo</c>), for the checks that run
/// during a game: thermal protection, a switch to battery and a missing power connector, which NVML doesn't report.
/// Read through the same nvapi64.dll the driver settings load, by the ids in NVIDIA's public <c>nvapi_interface.h</c>.
/// Its functions are looked up apart from the driver settings' own, so a read during a game never races a setting
/// being changed. Not yet verified on real NVIDIA hardware.
/// </summary>
public sealed unsafe partial class NvapiDrs : INvidiaPerfDecrease
{
    private const uint EnumPhysicalGpus = 0xE5AC921F;
    private const uint GetPerfDecreaseInfo = 0x7F7F4600;

    /// <summary>NVAPI_MAX_PHYSICAL_GPUS.</summary>
    private const int MaxPhysicalGpus = 64;

    private readonly Lock _perfGate = new();
    private nint _enumGpus;
    private nint _perfDecrease;

    public IReadOnlyList<uint> Reasons()
    {
        if (UnavailableReason is not null || _queryInterface == 0)
            return [];
        lock (_perfGate)
        {
            if (_enumGpus == 0 || _perfDecrease == 0)
            {
                var query = (delegate* unmanaged[Cdecl]<uint, nint>)_queryInterface;
                _enumGpus = query(EnumPhysicalGpus);
                _perfDecrease = query(GetPerfDecreaseInfo);
                if (_enumGpus == 0 || _perfDecrease == 0)
                    return [];
            }

            var handles = stackalloc nint[MaxPhysicalGpus];
            uint count;
            if (((delegate* unmanaged[Cdecl]<nint*, uint*, int>)_enumGpus)(handles, &count) != Ok)
                return [];
            var reasons = new List<uint>((int)count);
            for (var i = 0; i < Math.Min(count, MaxPhysicalGpus); i++)
            {
                uint flags;
                reasons.Add(((delegate* unmanaged[Cdecl]<nint, uint*, int>)_perfDecrease)(handles[i], &flags) == Ok ? flags : 0);
            }
            return reasons;
        }
    }
}
