using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Win32.SafeHandles;

namespace Elynt.App;

/// <summary>
/// Every mouse's reports, through Raw Input on the main window, for the mouse polling test. The window registers for
/// them only while the test listens (with RIDEV_INPUTSINK, so they keep coming if another window is in front) and stamps
/// each with the performance counter as it reads it. Reports that arrive faster than the window handles messages (1000 Hz
/// and up) are read together with GetRawInputBuffer and share one stamp, which the maths allows for. It only listens: the
/// mouse moves the pointer as before, and nothing is changed.
/// </summary>
internal sealed partial class RawInputMice(Window window) : IMouseInput
{
    private const int WmInput = 0x00FF;
    private const uint RidevInputSink = 0x00000100;
    private const uint RidevRemove = 0x00000001;
    private const uint RidHeader = 0x10000005;
    private const uint RidiDeviceName = 0x20000007;
    private const uint RimTypeMouse = 0;
    private const ushort GenericDesktop = 0x01;
    private const ushort Mouse = 0x02;

    public IMouseListening Listen()
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == 0 || HwndSource.FromHwnd(handle) is not { } source)
            throw new InvalidOperationException("the window isn't open yet.");
        return new Listening(source, handle);
    }

    private sealed unsafe class Listening : IMouseListening
    {
        private readonly HwndSource _source;
        private readonly List<MouseReport> _reports = [];
        private readonly byte[] _buffer = new byte[16 * 1024];
        private bool _stopped;

        public Listening(HwndSource source, nint handle)
        {
            _source = source;
            _source.AddHook(Hook);
            var device = new RawInputDevice { UsagePage = GenericDesktop, Usage = Mouse, Flags = RidevInputSink, Target = handle };
            if (!RegisterRawInputDevices(&device, 1, (uint)sizeof(RawInputDevice)))
            {
                var error = Marshal.GetLastPInvokeErrorMessage();
                _source.RemoveHook(Hook);
                throw new InvalidOperationException($"Windows wouldn't send the mouse's reports to the window ({error}).");
            }
        }

        public MouseRecording Stop()
        {
            Dispose();
            var names = _reports.Select(r => r.Device).Distinct().Where(d => d != 0).ToDictionary(d => d, NameOf);
            return new MouseRecording([.. _reports], names, Stopwatch.Frequency);
        }

        public void Dispose()
        {
            if (_stopped)
                return;
            _stopped = true;
            _source.RemoveHook(Hook);
            var device = new RawInputDevice { UsagePage = GenericDesktop, Usage = Mouse, Flags = RidevRemove, Target = 0 };
            RegisterRawInputDevices(&device, 1, (uint)sizeof(RawInputDevice));
        }

        /// <summary>
        /// A WM_INPUT: this report, then every other one already waiting, stamped together. Left unhandled, so Windows
        /// cleans up after it as it must.
        /// </summary>
        private nint Hook(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
        {
            if (message != WmInput || _stopped)
                return 0;
            var ticks = Stopwatch.GetTimestamp();
            RawInputHeader header;
            var size = (uint)sizeof(RawInputHeader);
            if (GetRawInputData(lParam, RidHeader, &header, ref size, (uint)sizeof(RawInputHeader)) != uint.MaxValue && header.Type == RimTypeMouse)
                _reports.Add(new MouseReport(header.Device, ticks));
            ReadWaiting(ticks);
            return 0;
        }

        /// <summary>Reads the reports waiting behind this one in a batch, each block aligned as Raw Input lays them out.</summary>
        private void ReadWaiting(long ticks)
        {
            fixed (byte* buffer = _buffer)
            {
                while (true)
                {
                    var size = (uint)_buffer.Length;
                    var count = GetRawInputBuffer(buffer, ref size, (uint)sizeof(RawInputHeader));
                    if (count == 0 || count == uint.MaxValue)
                        return;
                    var block = buffer;
                    for (var i = 0; i < count; i++)
                    {
                        var header = (RawInputHeader*)block;
                        if (header->Type == RimTypeMouse)
                            _reports.Add(new MouseReport(header->Device, ticks));
                        // NEXTRAWINPUTBLOCK: the next block starts at the next pointer-aligned address.
                        block += (header->Size + (uint)nint.Size - 1) & ~((uint)nint.Size - 1);
                    }
                }
            }
        }
    }

    /// <summary>The mouse as its maker names it ("Logitech G502 HERO Gaming Mouse"), else by its USB ids, else "A mouse".</summary>
    private static string NameOf(nint device)
    {
        var path = DevicePath(device);
        if (path is null)
            return "A mouse";
        using var file = CreateFileW(path, 0, FileShareReadWrite, 0, OpenExisting, 0, 0);
        if (!file.IsInvalid && HidString(file, product: true) is { } product)
        {
            var maker = HidString(file, product: false);
            return maker is null || product.Contains(maker, StringComparison.OrdinalIgnoreCase) ? product : $"{maker} {product}";
        }
        return UsbIds().Match(path) is { Success: true } ids ? $"Mouse (USB {ids.Groups[1].Value}:{ids.Groups[2].Value})" : "A mouse";
    }

    private static unsafe string? DevicePath(nint device)
    {
        var length = 0u;
        GetRawInputDeviceInfoW(device, RidiDeviceName, null, ref length);
        if (length == 0)
            return null;
        var name = stackalloc char[(int)length + 1];
        var read = GetRawInputDeviceInfoW(device, RidiDeviceName, name, ref length);
        return read is 0 or uint.MaxValue ? null : new string(name, 0, (int)read).TrimEnd('\0');
    }

    /// <summary>The HID device's product or maker string, as its maker wrote it into the device; null when it has none.</summary>
    private static unsafe string? HidString(SafeFileHandle file, bool product)
    {
        const int room = 127;
        var text = stackalloc char[room + 1];
        var read = product
            ? HidD_GetProductString(file, text, room * sizeof(char))
            : HidD_GetManufacturerString(file, text, room * sizeof(char));
        if (read == 0)
            return null;
        text[room] = '\0';
        var value = new string(text).Trim();
        return value.Length > 0 ? value : null;
    }

    [GeneratedRegex(@"VID_([0-9A-F]{4})&PID_([0-9A-F]{4})", RegexOptions.IgnoreCase)]
    private static partial Regex UsbIds();

    private const uint FileShareReadWrite = 0x00000003;
    private const uint OpenExisting = 3;

    [StructLayout(LayoutKind.Sequential)]
    private struct RawInputDevice
    {
        public ushort UsagePage;
        public ushort Usage;
        public uint Flags;
        public nint Target;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RawInputHeader
    {
        public uint Type;
        public uint Size;
        public nint Device;
        public nint WParam;
    }

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool RegisterRawInputDevices(RawInputDevice* devices, uint count, uint size);

    [LibraryImport("user32.dll")]
    private static unsafe partial uint GetRawInputData(nint rawInput, uint command, void* data, ref uint size, uint headerSize);

    [LibraryImport("user32.dll")]
    private static unsafe partial uint GetRawInputBuffer(void* data, ref uint size, uint headerSize);

    [LibraryImport("user32.dll")]
    private static unsafe partial uint GetRawInputDeviceInfoW(nint device, uint command, void* data, ref uint size);

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial SafeFileHandle CreateFileW(string path, uint access, uint share, nint security, uint disposition, uint flags, nint template);

    [LibraryImport("hid.dll")]
    private static unsafe partial int HidD_GetProductString(SafeFileHandle file, char* buffer, uint bytes);

    [LibraryImport("hid.dll")]
    private static unsafe partial int HidD_GetManufacturerString(SafeFileHandle file, char* buffer, uint bytes);
}
