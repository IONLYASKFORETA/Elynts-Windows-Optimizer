using System.ComponentModel;
using System.Runtime.InteropServices;
using Elynt.Core.Measuring;

namespace Elynt.Windows;

/// <summary>
/// How busy the PC is with nothing in front, for This PC's background load: the programs running (the System object's
/// process count), memory in use (all of it less what is available, as Task Manager's "In use" counts it) and CPU use
/// (Processor Utility, as Task Manager computes it, since the read before). Not yet verified on a real PC.
/// </summary>
public sealed partial class WindowsBackgroundLoad : IBackgroundLoad, IDisposable
{
    private const double Gb = 1024.0 * 1024 * 1024;

    private readonly Lock _gate = new();
    private readonly PdhQuery _pdh = new();
    private readonly nint _processes;
    private readonly nint _utility;

    public WindowsBackgroundLoad()
    {
        _processes = _pdh.Add(@"\System\Processes");
        _utility = _pdh.Add(@"\Processor Information(_Total)\% Processor Utility");
        _pdh.Collect();
    }

    public BackgroundSample Read()
    {
        lock (_gate)
        {
            if (!_pdh.Collect())
                throw new InvalidOperationException("Windows' performance counters couldn't be read.");
            var processes = PdhQuery.Single(_processes) ?? throw new InvalidOperationException("Windows didn't say how many programs are running.");
            var cpu = PdhQuery.Single(_utility) ?? throw new InvalidOperationException("Windows didn't say how busy the CPU is.");
            var memory = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
            if (!GlobalMemoryStatusEx(ref memory))
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            return new BackgroundSample(
                (int)processes, Math.Round((memory.TotalPhys - memory.AvailPhys) / Gb, 2), Math.Round(Math.Clamp(cpu, 0, 100), 2));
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
