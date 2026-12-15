using System.Diagnostics;
using System.Runtime.InteropServices;
using Elynt.Core.Checks;

namespace Elynt.Windows;

/// <summary>
/// Each running program's share of the processor since the read before, as Task Manager's CPU column counts it: the
/// processor time Windows' process list gives every process in one call (NtQuerySystemInformation, the list Task
/// Manager reads), over the time between reads and every logical processor. A process is known by its id and start
/// time, so an id Windows reuses starts afresh. The .exe is looked up only for a process that used some of the
/// processor. Only reads.
/// </summary>
public sealed unsafe partial class WindowsProgramCpu : IProgramCpu
{
    /// <summary>A read this long after the one before starts counting again rather than average over a gap.</summary>
    private static readonly TimeSpan Gap = TimeSpan.FromMinutes(1);

    private const int SystemProcessInformation = 5;
    private const int StatusInfoLengthMismatch = unchecked((int)0xC0000004);

    private readonly Lock _gate = new();
    private Dictionary<(int Id, long Started), long> _before = [];
    private readonly Dictionary<(int Id, long Started), string?> _exes = [];
    private long _readAt;

    public IReadOnlyList<ProgramCpu> Read()
    {
        lock (_gate)
        {
            var now = Stopwatch.GetTimestamp();
            var processes = Snapshot();
            var elapsed = Stopwatch.GetElapsedTime(_readAt, now);
            var before = _before;
            _before = processes.ToDictionary(p => (p.Id, p.Started), p => p.Time);
            var first = _readAt == 0 || elapsed > Gap || elapsed <= TimeSpan.Zero;
            _readAt = now;
            // The .exes of processes that have closed are forgotten.
            foreach (var gone in _exes.Keys.Where(key => !_before.ContainsKey(key)).ToList())
                _exes.Remove(gone);
            if (first)
                return [];

            var capacity = elapsed.Ticks * (double)Environment.ProcessorCount;
            var programs = new List<ProgramCpu>();
            foreach (var process in processes)
            {
                var used = process.Time - before.GetValueOrDefault((process.Id, process.Started), process.Time);
                if (used <= 0)
                    continue;
                var percent = Math.Round(Math.Clamp(100 * used / capacity, 0, 100), 2);
                programs.Add(new ProgramCpu(process.Id, process.ParentId, process.Name, ExeOf(process), percent));
            }
            return programs;
        }
    }

    /// <summary>A process's .exe, read once while it runs; null for one that won't say (protected, or Windows' own).</summary>
    private string? ExeOf(Running process)
    {
        if (!_exes.TryGetValue((process.Id, process.Started), out var exe))
            _exes[(process.Id, process.Started)] = exe = process.Id <= 4 ? null : WindowsProcesses.ImagePath(process.Id);
        return exe;
    }

    private readonly record struct Running(int Id, int ParentId, long Started, string Name, long Time);

    /// <summary>Every process with its processor time so far (user and kernel, in 100 ns ticks), from one call.</summary>
    private static List<Running> Snapshot()
    {
        var size = 512 * 1024;
        while (true)
        {
            var buffer = new byte[size];
            fixed (byte* data = buffer)
            {
                var status = NtQuerySystemInformation(SystemProcessInformation, data, size, out var needed);
                if (status == StatusInfoLengthMismatch)
                {
                    size = Math.Max(size * 2, needed + 64 * 1024);
                    continue;
                }
                if (status != 0)
                    throw new InvalidOperationException($"Windows didn't list the running programs (status 0x{status:X8}).");
                return Parse(data);
            }
        }
    }

    private static List<Running> Parse(byte* data)
    {
        var processes = new List<Running>();
        for (var entry = (ProcessInformation*)data; ; entry = (ProcessInformation*)((byte*)entry + entry->NextEntryOffset))
        {
            var id = (int)entry->UniqueProcessId;
            var name = entry->ImageName.Buffer == 0
                ? id == 0 ? "System Idle Process" : "System"
                : new string((char*)entry->ImageName.Buffer, 0, entry->ImageName.Length / 2);
            processes.Add(new Running(id, (int)entry->InheritedFromUniqueProcessId, entry->CreateTime, name,
                entry->UserTime + entry->KernelTime));
            if (entry->NextEntryOffset == 0)
                return processes;
        }
    }

    /// <summary>The start of SYSTEM_PROCESS_INFORMATION on 64-bit Windows; the threads that follow aren't read.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation
    {
        public uint NextEntryOffset;
        public uint NumberOfThreads;
        public long WorkingSetPrivateSize;
        public uint HardFaultCount;
        public uint NumberOfThreadsHighWatermark;
        public ulong CycleTime;
        public long CreateTime;
        public long UserTime;
        public long KernelTime;
        public UnicodeString ImageName;
        public int BasePriority;
        public nint UniqueProcessId;
        public nint InheritedFromUniqueProcessId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct UnicodeString
    {
        public ushort Length;
        public ushort MaximumLength;
        public nint Buffer;
    }

    [LibraryImport("ntdll.dll")]
    private static partial int NtQuerySystemInformation(int informationClass, byte* information, int length, out int returnLength);
}
