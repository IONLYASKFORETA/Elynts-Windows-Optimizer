using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Elynt.Core.Profiles;

namespace Elynt.Windows;

/// <summary>
/// The processor's CPU sets from GetSystemCpuSetInformation (each one's id, efficiency class and logical processor),
/// with the size of the L3 cache each shares from GetLogicalProcessorInformationEx. A dual-CCD X3D's V-Cache CCD has the
/// bigger L3; an Intel hybrid's P-cores have the higher efficiency class.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsCpuSets : ICpuSets
{
    private const int CpuSetInformation = 0;
    private const int RelationCache = 2;

    public IReadOnlyList<CpuSet> Read()
    {
        var caches = LastLevelCaches();
        Native.GetSystemCpuSetInformation(IntPtr.Zero, 0, out var length, IntPtr.Zero, 0);
        if (length == 0)
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Windows didn't describe the processor's cores.");
        var buffer = Marshal.AllocHGlobal((int)length);
        try
        {
            if (!Native.GetSystemCpuSetInformation(buffer, length, out length, IntPtr.Zero, 0))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Windows didn't describe the processor's cores.");
            var sets = new List<CpuSet>();
            var at = 0;
            while (at < length)
            {
                // SYSTEM_CPU_SET_INFORMATION: Size, Type, then Id, Group, LogicalProcessorIndex, CoreIndex,
                // LastLevelCacheIndex, NumaNodeIndex, EfficiencyClass.
                var size = Marshal.ReadInt32(buffer, at);
                if (size <= 0)
                    break;
                if (Marshal.ReadInt32(buffer, at + 4) == CpuSetInformation)
                {
                    var id = Marshal.ReadInt32(buffer, at + 8);
                    var group = (ushort)Marshal.ReadInt16(buffer, at + 12);
                    var processor = Marshal.ReadByte(buffer, at + 14);
                    var efficiency = Marshal.ReadByte(buffer, at + 18);
                    var l3 = caches.Where(c => c.Group == group && (c.Mask & (1UL << processor)) != 0).Select(c => c.Bytes).DefaultIfEmpty(0).Max();
                    sets.Add(new CpuSet(id, efficiency, l3));
                }
                at += size;
            }
            return sets;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    /// <summary>Each L3 cache: the processor group and the logical processors that share it, and its size.</summary>
    private static List<(ushort Group, ulong Mask, long Bytes)> LastLevelCaches()
    {
        uint length = 0;
        Native.GetLogicalProcessorInformationEx(RelationCache, IntPtr.Zero, ref length);
        var caches = new List<(ushort, ulong, long)>();
        if (length == 0)
            return caches;
        var buffer = Marshal.AllocHGlobal((int)length);
        try
        {
            if (!Native.GetLogicalProcessorInformationEx(RelationCache, buffer, ref length))
                return caches;
            var at = 0;
            while (at < length)
            {
                // SYSTEM_LOGICAL_PROCESSOR_INFORMATION_EX: Relationship, Size, then CACHE_RELATIONSHIP: Level,
                // Associativity, LineSize, CacheSize, Type, Reserved[18], GroupCount, GroupMasks (GROUP_AFFINITY each).
                var size = Marshal.ReadInt32(buffer, at + 4);
                if (size <= 0)
                    break;
                var cache = at + 8;
                if (Marshal.ReadByte(buffer, cache) == 3)
                {
                    var bytes = (uint)Marshal.ReadInt32(buffer, cache + 4);
                    // Windows before 11 leaves GroupCount at 0 and gives one mask.
                    var groups = Math.Max((ushort)Marshal.ReadInt16(buffer, cache + 30), (ushort)1);
                    for (var i = 0; i < groups; i++)
                    {
                        var affinity = cache + 32 + i * 16;
                        caches.Add(((ushort)Marshal.ReadInt16(buffer, affinity + 8), (ulong)Marshal.ReadInt64(buffer, affinity), bytes));
                    }
                }
                at += size;
            }
            return caches;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static class Native
    {
        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool GetSystemCpuSetInformation(IntPtr information, uint bufferLength, out uint returnedLength, IntPtr process, uint flags);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool GetLogicalProcessorInformationEx(int relationship, IntPtr buffer, ref uint returnedLength);
    }
}
