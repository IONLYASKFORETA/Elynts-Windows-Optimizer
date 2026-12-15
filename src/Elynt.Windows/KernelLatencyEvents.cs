using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Elynt.Core.Checks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Elynt.Windows;

/// <summary>
/// Each driver's deferred procedure calls (DPCs) and interrupt routines, and every hard page fault, from Windows' kernel
/// events in the app's own trace session ("ElyntLatency"), for the driver latency test. The same events LatencyMon and
/// xperf read, from a private session, so neither tool's session is taken. A DPC or interrupt event carries when its
/// routine started and the routine's address; the loaded drivers' addresses name the driver. Nothing is installed.
/// </summary>
public sealed partial class KernelLatencyEvents(ILogger? logger = null) : IKernelLatencyEvents
{
    /// <summary>The trace session's name, the app's own.</summary>
    public const string SessionName = "ElyntLatency";

    // The kernel's classic event classes: PerfInfo (DPCs and interrupts) and PageFault.
    private static readonly Guid PerfInfo = new("ce1dbfb4-137e-4da6-87b0-3f59aa102cbc");
    private static readonly Guid PageFault = new("3d6fa8d3-fe05-11d0-9dda-00c04fd7ba7c");

    // PerfInfo's event types: an MSI interrupt, a threaded DPC, an interrupt, a DPC and a timer's DPC.
    private const byte MsiInterrupt = 50;
    private const byte ThreadedDpc = 66;
    private const byte Interrupt = 67;
    private const byte Dpc = 68;
    private const byte TimerDpc = 69;

    // PageFault's event type for a hard fault.
    private const byte HardFault = 32;

    private readonly ILogger _log = logger ?? NullLogger.Instance;

    public IKernelLatencyTrace Start(Action<KernelLatencyEvent> onEvent)
    {
        var drivers = LoadedDrivers.Read();
        var ticksPerMicrosecond = Stopwatch.Frequency / 1_000_000.0;
        var session = new KernelTraceSession(
            SessionName,
            KernelTraceSession.DpcFlag | KernelTraceSession.InterruptFlag | KernelTraceSession.HardFaultFlag,
            record => Read(record, drivers, ticksPerMicrosecond, onEvent),
            _log,
            rawTimestamps: true);
        _log.LogInformation("Started the driver latency trace over {Drivers} loaded drivers", drivers.Count);
        return new Trace(session);
    }

    /// <summary>
    /// One event. Each starts with when its routine (or the fault's read) began, in the session's clock as the event's
    /// own time is; a DPC or interrupt follows it with the routine's address.
    /// </summary>
    private static unsafe void Read(EventRecord record, LoadedDrivers drivers, double ticksPerMicrosecond, Action<KernelLatencyEvent> onEvent)
    {
        KernelEventKind? kind = record.ProviderId == PerfInfo
            ? record.Opcode switch
            {
                ThreadedDpc or Dpc or TimerDpc => KernelEventKind.Dpc,
                Interrupt or MsiInterrupt => KernelEventKind.Interrupt,
                _ => null,
            }
            : record.ProviderId == PageFault && record.Opcode == HardFault ? KernelEventKind.HardFault
            : null;
        if (kind is not { } k || record.UserDataLength < 8)
            return;

        var data = new ReadOnlySpan<byte>(record.UserData, record.UserDataLength);
        var started = BinaryPrimitives.ReadInt64LittleEndian(data);
        var microseconds = (record.TimeStamp - started) / ticksPerMicrosecond;
        // A start time from another clock would make nonsense of it; such an event is skipped.
        if (microseconds is < 0 or > 10_000_000)
            return;
        if (k == KernelEventKind.HardFault)
        {
            onEvent(new(k, null, microseconds));
            return;
        }
        if (record.UserDataLength < 16)
            return;
        onEvent(new(k, drivers.Find(BinaryPrimitives.ReadUInt64LittleEndian(data[8..])), microseconds));
    }

    private sealed class Trace(KernelTraceSession session) : IKernelLatencyTrace
    {
        public void Dispose() => session.Dispose();
    }

    /// <summary>
    /// Where each loaded driver starts in memory, read as a trace starts, so a routine's address names its driver: the one
    /// that starts nearest below it. Each driver's description is read from its file the first time one of its routines
    /// is seen, on the trace's one thread.
    /// </summary>
    private sealed class LoadedDrivers(ulong[] bases, string[] files, string[] paths)
    {
        private readonly DriverModule?[] _modules = new DriverModule?[bases.Length];

        public int Count => bases.Length;

        public static LoadedDrivers Read()
        {
            var size = 0u;
            if (!EnumDeviceDrivers(null, 0, ref size) || size == 0)
                throw new InvalidOperationException($"Windows wouldn't list its loaded drivers: {Marshal.GetPInvokeErrorMessage(Marshal.GetLastPInvokeError())}");
            // Room for a few more, in case drivers load between the two calls.
            var addresses = new nint[size / (uint)nint.Size + 16];
            if (!EnumDeviceDrivers(addresses, (uint)(addresses.Length * nint.Size), ref size))
                throw new InvalidOperationException($"Windows wouldn't list its loaded drivers: {Marshal.GetPInvokeErrorMessage(Marshal.GetLastPInvokeError())}");
            var listed = addresses.Take((int)Math.Min(size / (uint)nint.Size, (uint)addresses.Length)).Where(a => a != 0).ToList();
            if (listed.Count == 0)
                throw new InvalidOperationException("Windows hid where its drivers are loaded, so the test couldn't tell which driver is which.");

            var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            var drivers = listed
                .Select(address => (Base: (ulong)address, File: Name(address), Path: FilePath(address, windows)))
                .OrderBy(driver => driver.Base)
                .ToList();
            return new([.. drivers.Select(d => d.Base)], [.. drivers.Select(d => d.File)], [.. drivers.Select(d => d.Path)]);
        }

        /// <summary>The driver an address is in: the one starting nearest below it. Null below every driver.</summary>
        public DriverModule? Find(ulong address)
        {
            var at = Array.BinarySearch(bases, address);
            if (at < 0)
                at = ~at - 1;
            if (at < 0)
                return null;
            return _modules[at] ??= new DriverModule(files[at], Description(paths[at]));
        }

        private static unsafe string Name(nint address)
        {
            const int room = 260;
            var name = stackalloc char[room];
            var length = GetDeviceDriverBaseNameW(address, name, room);
            return length == 0 ? $"0x{address:x}" : new string(name, 0, (int)length);
        }

        private static unsafe string FilePath(nint address, string windows)
        {
            const int room = 1024;
            var path = stackalloc char[room];
            var length = GetDeviceDriverFileNameW(address, path, room);
            return length == 0 ? "" : WindowsKernelDrivers.Resolve(new string(path, 0, (int)length), "", windows);
        }

        /// <summary>What the driver's file says it is, e.g. "NVIDIA Windows Kernel Mode Driver"; null when it can't be read.</summary>
        private static string? Description(string path)
        {
            try
            {
                return path.Length > 0 && File.Exists(path) && FileVersionInfo.GetVersionInfo(path).FileDescription is { Length: > 0 } description
                    ? description.Trim()
                    : null;
            }
            catch (Exception)
            {
                return null;
            }
        }
    }

    [LibraryImport("kernel32.dll", EntryPoint = "K32EnumDeviceDrivers", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool EnumDeviceDrivers([Out] nint[]? imageBases, uint bytes, ref uint needed);

    [LibraryImport("kernel32.dll", EntryPoint = "K32GetDeviceDriverBaseNameW", SetLastError = true)]
    private static unsafe partial uint GetDeviceDriverBaseNameW(nint imageBase, char* name, uint size);

    [LibraryImport("kernel32.dll", EntryPoint = "K32GetDeviceDriverFileNameW", SetLastError = true)]
    private static unsafe partial uint GetDeviceDriverFileNameW(nint imageBase, char* path, uint size);
}
