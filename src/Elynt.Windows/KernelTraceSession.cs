using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;

namespace Elynt.Windows;

/// <summary>
/// A private real-time trace session of Windows' kernel events, under the app's own session name: a system logger
/// session (Windows 8 and later), never the shared "NT Kernel Logger" that other tools use. The kernel flags it is
/// started with choose the events (network packets, DPCs and interrupts...). Each event goes to a callback on the
/// session's own thread, a buffer at a time; the callback sums what it needs and keeps no raw events. Starting it
/// needs administrator rights, which the service has. A leftover session of the same name, from a crash, is stopped
/// first. 64-bit only, as the app is.
/// </summary>
internal sealed unsafe partial class KernelTraceSession : IDisposable
{
    /// <summary>EVENT_TRACE_FLAG_NETWORK_TCPIP: one event per TCP or UDP packet.</summary>
    public const uint NetworkFlag = 0x00010000;

    /// <summary>EVENT_TRACE_FLAG_DPC: one event per deferred procedure call, with when it started and its routine.</summary>
    public const uint DpcFlag = 0x00000020;

    /// <summary>EVENT_TRACE_FLAG_INTERRUPT: one event per interrupt routine, with when it started and its routine.</summary>
    public const uint InterruptFlag = 0x00000040;

    /// <summary>EVENT_TRACE_FLAG_MEMORY_HARD_FAULTS: one event per hard page fault, with when its read started.</summary>
    public const uint HardFaultFlag = 0x00002000;

    private const uint RealTimeMode = 0x00000100;
    private const uint SystemLoggerMode = 0x02000000;
    private const uint TracedGuid = 0x00020000;
    private const uint QueryPerformanceCounterClock = 1;
    private const uint StopControl = 1;
    private const uint ProcessRealTime = 0x00000100;
    private const uint ProcessRawTimestamp = 0x00001000;
    private const uint ProcessEventRecord = 0x10000000;
    private const uint AlreadyExists = 183;
    private const ulong InvalidHandle = ulong.MaxValue;

    /// <summary>The size of EVENT_TRACE_PROPERTIES, then room for the session's name.</summary>
    private const int PropertiesSize = 120;
    private const int NameRoom = 1024 * sizeof(char);

    private readonly string _name;
    private readonly Action<EventRecord> _event;
    private readonly ILogger _log;
    private readonly ulong _session;
    private readonly ulong _trace;
    private GCHandle _self;
    private readonly Thread _reader;
    private int _stopped;

    /// <summary>Starts the session and reads its events on a thread of its own. Throws, saying why, when it can't.</summary>
    /// <param name="name">The session's name, the app's own (e.g. "ElyntNetwork").</param>
    /// <param name="flags">The kernel events to turn on (EVENT_TRACE_FLAG_*).</param>
    /// <param name="onEvent">Gets each event on the session's thread; it must not throw or keep the record.</param>
    /// <param name="rawTimestamps">
    /// Leave each event's time in the session's own clock (the performance counter's ticks) rather than turn it into a
    /// FILETIME, so it can be set against the start times DPC, interrupt and hard fault events carry in that clock.
    /// </param>
    public KernelTraceSession(string name, uint flags, Action<EventRecord> onEvent, ILogger log, bool rawTimestamps = false)
    {
        if (!Environment.Is64BitProcess)
            throw new PlatformNotSupportedException("Kernel events are read only by the 64-bit service.");
        _name = name;
        _event = onEvent;
        _log = log;

        // A session left running by a crash keeps the name.
        Stop(name, out _);
        var properties = NewProperties();
        try
        {
            properties->Wnode.Guid = Guid.NewGuid();
            properties->LogFileMode = RealTimeMode | SystemLoggerMode;
            properties->EnableFlags = flags;
            properties->BufferSize = 64;
            properties->MinimumBuffers = 16;
            properties->MaximumBuffers = 64;
            // Real-time readers get each buffer within a second, full or not.
            properties->FlushTimer = 1;
            ulong session;
            var started = StartTraceW(&session, name, properties);
            if (started == AlreadyExists)
            {
                Stop(name, out _);
                started = StartTraceW(&session, name, properties);
            }
            if (started != 0)
                throw new InvalidOperationException($"Windows wouldn't start the kernel trace session {name}: {new Win32Exception((int)started).Message}");
            _session = session;
        }
        finally
        {
            NativeMemory.Free(properties);
        }

        _self = GCHandle.Alloc(this);
        try
        {
            fixed (char* loggerName = name)
            {
                var logfile = new EventTraceLogfile
                {
                    LoggerName = loggerName,
                    ProcessTraceMode = ProcessRealTime | ProcessEventRecord | (rawTimestamps ? ProcessRawTimestamp : 0),
                    EventRecordCallback = &OnEvent,
                    Context = GCHandle.ToIntPtr(_self),
                };
                _trace = OpenTraceW(&logfile);
            }
            if (_trace == InvalidHandle)
                throw new InvalidOperationException($"Windows wouldn't open the kernel trace session {name}: {new Win32Exception(Marshal.GetLastPInvokeError()).Message}");
        }
        catch
        {
            Stop(name, out _);
            _self.Free();
            throw;
        }

        _reader = new Thread(Read) { IsBackground = true, Name = name };
        _reader.Start();
    }

    /// <summary>Stops the session and waits for its last events. Logs how many events Windows lost, if any.</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _stopped, 1) == 1)
            return;
        if (Stop(_name, out var lost) && lost > 0)
            _log.LogWarning("The kernel trace session {Session} lost {Lost} events: the PC was too busy for its buffers", _name, lost);
        CloseTrace(_trace);
        if (!_reader.Join(TimeSpan.FromSeconds(5)))
            _log.LogWarning("The kernel trace session {Session} didn't finish reading in time", _name);
        else
            _self.Free();
    }

    private void Read()
    {
        var trace = _trace;
        var result = ProcessTrace(&trace, 1, null, null);
        if (result != 0 && Volatile.Read(ref _stopped) == 0)
            _log.LogWarning("Reading the kernel trace session {Session} stopped: {Error}", _name, new Win32Exception((int)result).Message);
    }

    [UnmanagedCallersOnly]
    private static void OnEvent(EventRecord* record)
    {
        try
        {
            if (GCHandle.FromIntPtr(record->UserContext).Target is KernelTraceSession session)
                session._event(*record);
        }
        catch
        {
            // Nothing may cross back into Windows' trace reader; a bad event is skipped.
        }
    }

    /// <summary>Stops the named session, if running. Returns whether it was, and how many events it lost.</summary>
    private static bool Stop(string name, out uint lost)
    {
        var properties = NewProperties();
        try
        {
            var stopped = ControlTraceW(0, name, properties, StopControl) == 0;
            lost = stopped ? properties->EventsLost : 0;
            return stopped;
        }
        finally
        {
            NativeMemory.Free(properties);
        }
    }

    private static EventTraceProperties* NewProperties()
    {
        var size = PropertiesSize + NameRoom;
        var properties = (EventTraceProperties*)NativeMemory.AllocZeroed((nuint)size);
        properties->Wnode.BufferSize = (uint)size;
        properties->Wnode.Flags = TracedGuid;
        properties->Wnode.ClientContext = QueryPerformanceCounterClock;
        properties->LoggerNameOffset = PropertiesSize;
        return properties;
    }

    [StructLayout(LayoutKind.Explicit, Size = 48)]
    private struct WnodeHeader
    {
        [FieldOffset(0)] public uint BufferSize;
        [FieldOffset(24)] public Guid Guid;
        [FieldOffset(40)] public uint ClientContext;
        [FieldOffset(44)] public uint Flags;
    }

    /// <summary>EVENT_TRACE_PROPERTIES, 64-bit.</summary>
    [StructLayout(LayoutKind.Explicit, Size = PropertiesSize)]
    private struct EventTraceProperties
    {
        [FieldOffset(0)] public WnodeHeader Wnode;
        [FieldOffset(48)] public uint BufferSize;
        [FieldOffset(52)] public uint MinimumBuffers;
        [FieldOffset(56)] public uint MaximumBuffers;
        [FieldOffset(64)] public uint LogFileMode;
        [FieldOffset(68)] public uint FlushTimer;
        [FieldOffset(72)] public uint EnableFlags;
        [FieldOffset(88)] public uint EventsLost;
        [FieldOffset(116)] public uint LoggerNameOffset;
    }

    /// <summary>EVENT_TRACE_LOGFILEW, 64-bit: only the members a real-time reader sets.</summary>
    [StructLayout(LayoutKind.Explicit, Size = 448)]
    private struct EventTraceLogfile
    {
        [FieldOffset(8)] public char* LoggerName;
        [FieldOffset(28)] public uint ProcessTraceMode;
        [FieldOffset(424)] public delegate* unmanaged<EventRecord*, void> EventRecordCallback;
        [FieldOffset(440)] public nint Context;
    }

    [LibraryImport("advapi32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint StartTraceW(ulong* session, string name, EventTraceProperties* properties);

    [LibraryImport("advapi32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint ControlTraceW(ulong session, string name, EventTraceProperties* properties, uint control);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    private static partial ulong OpenTraceW(EventTraceLogfile* logfile);

    [LibraryImport("advapi32.dll")]
    private static partial uint ProcessTrace(ulong* handles, uint count, long* start, long* end);

    [LibraryImport("advapi32.dll")]
    private static partial uint CloseTrace(ulong trace);
}

/// <summary>EVENT_RECORD, 64-bit: one event as Windows' trace reader hands it over. Valid only during the callback.</summary>
[StructLayout(LayoutKind.Explicit, Size = 112)]
internal unsafe struct EventRecord
{
    /// <summary>
    /// When the event happened, as a FILETIME (the reader converts the session's clock), or in the performance counter's
    /// ticks for a session read with raw timestamps.
    /// </summary>
    [FieldOffset(16)] public long TimeStamp;

    /// <summary>For the kernel's classic events, the event class (e.g. TcpIp or UdpIp).</summary>
    [FieldOffset(24)] public Guid ProviderId;

    /// <summary>For the kernel's classic events, the event type (e.g. send or receive).</summary>
    [FieldOffset(45)] public byte Opcode;

    [FieldOffset(86)] public ushort UserDataLength;

    [FieldOffset(96)] public byte* UserData;

    [FieldOffset(104)] public nint UserContext;
}
