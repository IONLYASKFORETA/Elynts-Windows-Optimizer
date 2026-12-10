using System.ComponentModel;
using System.Runtime.InteropServices;
using Elynt.Core.Checks;

namespace Elynt.Windows;

/// <summary>
/// The PC's memory as Windows' counters give it: the memory load from GlobalMemoryStatusEx, and from the Memory
/// performance counters the commit charge, the commit limit and page reads (reads from the disk to resolve hard page
/// faults), a counter far cheaper than a kernel trace of each hard fault. Only reads.
/// </summary>
public sealed partial class WindowsMemoryUse : IMemoryUse, IDisposable
{
    private readonly Lock _gate = new();
    private readonly PdhQuery _pdh = new();
    private readonly nint _committed;
    private readonly nint _limit;
    private readonly nint _pageReads;

    public WindowsMemoryUse()
    {
        _committed = _pdh.Add(@"\Memory\Committed Bytes");
        _limit = _pdh.Add(@"\Memory\Commit Limit");
        _pageReads = _pdh.Add(@"\Memory\Page Reads/sec");
        // Page reads is a rate: the first collection only starts it.
        _pdh.Collect();
    }

    public MemoryReading Read()
    {
        var status = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        if (!GlobalMemoryStatusEx(ref status))
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        lock (_gate)
        {
            var collected = _pdh.Collect();
            // Without the counters, the page file's figures from the same call stand in for the commit charge and limit.
            var limit = collected ? PdhQuery.Single(_limit) : null;
            var committed = collected ? PdhQuery.Single(_committed) : null;
            return new MemoryReading(
                (int)status.MemoryLoad,
                (long)(committed ?? status.TotalPageFile - status.AvailPageFile),
                (long)(limit ?? status.TotalPageFile),
                collected ? PdhQuery.Single(_pageReads) : null);
        }
    }

    public void Dispose()
    {
        lock (_gate)
            _pdh.Dispose();
    }

    /// <summary>MEMORYSTATUSEX: physical memory, the page file and virtual memory, in bytes.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhys;
        public ulong AvailPhys;
        public ulong TotalPageFile;
        public ulong AvailPageFile;
        public ulong TotalVirtual;
        public ulong AvailVirtual;
        public ulong AvailExtendedVirtual;
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GlobalMemoryStatusEx(ref MemoryStatus buffer);
}
