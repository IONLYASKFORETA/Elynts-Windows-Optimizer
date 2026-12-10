using System.ComponentModel;
using System.Runtime.InteropServices;
using Elynt.Core.Checks;

namespace Elynt.Windows;

/// <summary>
/// The monitors on the signed-in user's desktop, read the way Windows' own display settings read them: the active
/// display paths for which monitor is plugged into which graphics chip and the rate it runs at now, then every mode
/// Windows offers that monitor. Graphics chips come from DirectX's adapter list (DXCore), which says outright whether a
/// chip is built into the processor. Reads only, and only in the window: the service in session 0 sees no desktop.
/// </summary>
public sealed unsafe partial class WindowsDisplays : IDisplays
{
    private const uint OnlyActivePaths = 0x2;
    private const int InsufficientBuffer = 122;
    private const uint NoModeIndex = 0xffffffff;
    private const uint SourceModeInfo = 1;
    private const int GetSourceName = 1;
    private const int GetTargetName = 2;
    private const int InterlacedUpperFieldFirst = 2;
    private const int InterlacedLowerFieldFirst = 3;
    private const uint DisplayFlagInterlaced = 0x2;

    public DisplaySetup Read()
    {
        var chips = ReadChips();
        var displays = new List<DisplayReading>();
        var paths = ActivePaths(out var modes);
        foreach (var path in paths)
        {
            var source = SourceName(path.Source);
            var target = TargetName(path.Target);
            if (path.Source.ModeIndex == NoModeIndex || path.Source.ModeIndex >= modes.Length)
                continue;
            ref readonly var sourceMode = ref modes[path.Source.ModeIndex];
            if (sourceMode.InfoType != SourceModeInfo)
                continue;

            var refresh = path.Target.RefreshDenominator == 0
                ? 0
                : (double)path.Target.RefreshNumerator / path.Target.RefreshDenominator;
            var interlaced = path.Target.ScanLineOrdering is InterlacedUpperFieldFirst or InterlacedLowerFieldFirst;
            var current = new DisplayMode((int)sourceMode.Width, (int)sourceMode.Height, Math.Round(refresh, 2), interlaced);
            var @internal = IsInternal(target.OutputTechnology);
            var name = target.FriendlyName is { Length: > 0 } friendly ? friendly : @internal ? "Built-in screen" : source;

            displays.Add(new DisplayReading(
                target.DevicePath is { Length: > 0 } devicePath ? devicePath : source,
                name,
                // Windows' main display is the one whose top-left corner is the desktop's origin.
                Main: sourceMode.PositionX == 0 && sourceMode.PositionY == 0,
                @internal,
                current,
                ModesOf(source),
                chips.GetValueOrDefault(path.Target.Adapter.Key)));
        }

        return new DisplaySetup(displays, chips.Values.ToList());
    }

    /// <summary>Laptop panels: the embedded output kinds, plus the flag Windows sets on any internal connection.</summary>
    private static bool IsInternal(uint technology) =>
        technology is 6 /* LVDS */ or 11 /* DisplayPort embedded */ or 13 /* UDI embedded */ || (technology & 0x80000000) != 0;

    private static PathInfo[] ActivePaths(out ModeInfo[] modes)
    {
        while (true)
        {
            var status = GetDisplayConfigBufferSizes(OnlyActivePaths, out var pathCount, out var modeCount);
            if (status != 0)
                throw new Win32Exception(status, "Windows wouldn't list the monitors.");
            if (pathCount == 0)
            {
                modes = [];
                return [];
            }
            var paths = new PathInfo[pathCount];
            modes = new ModeInfo[modeCount];
            fixed (PathInfo* pathArray = paths)
            fixed (ModeInfo* modeArray = modes)
                status = QueryDisplayConfig(OnlyActivePaths, ref pathCount, pathArray, ref modeCount, modeArray, null);
            // A monitor plugged in between the two calls needs bigger arrays: ask again.
            if (status == InsufficientBuffer)
                continue;
            if (status != 0)
                throw new Win32Exception(status, "Windows wouldn't list the monitors.");
            modes = modes[..(int)modeCount];
            return paths[..(int)pathCount];
        }
    }

    private static string SourceName(PathSourceInfo source)
    {
        var request = new SourceDeviceName
        {
            Header = new DeviceInfoHeader { Type = GetSourceName, Size = (uint)sizeof(SourceDeviceName), Adapter = source.Adapter, Id = source.Id },
        };
        var status = DisplayConfigGetDeviceInfo(&request.Header);
        if (status != 0)
            throw new Win32Exception(status, "Windows wouldn't name a monitor's desktop.");
        return Text(request.GdiDeviceName, 32);
    }

    private static (string FriendlyName, string DevicePath, uint OutputTechnology) TargetName(PathTargetInfo target)
    {
        var request = new TargetDeviceName
        {
            Header = new DeviceInfoHeader { Type = GetTargetName, Size = (uint)sizeof(TargetDeviceName), Adapter = target.Adapter, Id = target.Id },
        };
        // A monitor Windows can't name still has a rate worth checking: carry on with no name.
        if (DisplayConfigGetDeviceInfo(&request.Header) != 0)
            return ("", "", target.OutputTechnology);
        return (Text(request.FriendlyName, 64), Text(request.DevicePath, 128), request.OutputTechnology);
    }

    /// <summary>A fixed-length name Windows filled in, up to its first null.</summary>
    private static string Text(char* buffer, int length)
    {
        var text = new ReadOnlySpan<char>(buffer, length);
        var end = text.IndexOf('\0');
        return new string(end < 0 ? text : text[..end]);
    }

    /// <summary>Every mode Windows offers the monitor on this desktop, once each whatever the colour depth.</summary>
    private static List<DisplayMode> ModesOf(string source)
    {
        var modes = new HashSet<DisplayMode>();
        var mode = new DevMode { Size = (ushort)sizeof(DevMode) };
        for (var index = 0; EnumDisplaySettingsEx(source, index, &mode, 0) != 0; index++)
        {
            // 0 and 1 mean "the hardware's default rate", which isn't a rate.
            if (mode.DisplayFrequency <= 1)
                continue;
            modes.Add(new DisplayMode(
                (int)mode.PelsWidth, (int)mode.PelsHeight, mode.DisplayFrequency, (mode.DisplayFlags & DisplayFlagInterlaced) != 0));
        }
        return modes.ToList();
    }

    /// <summary>
    /// Every working graphics chip by its adapter id. Software renderers are left out. Older Windows without DXCore
    /// gets no chips, so the cable check has nothing to judge rather than guessing.
    /// </summary>
    internal static Dictionary<long, GraphicsChip> ReadChips()
    {
        var chips = new Dictionary<long, GraphicsChip>();
        void* factory = null, list = null;
        try
        {
            var factoryId = new Guid("78ee5945-c36e-4b13-a669-005dd11c0f06");
            if (DXCoreCreateAdapterFactory(&factoryId, &factory) < 0)
                return chips;
            var graphics = new Guid("8c47866b-7583-450d-f0f0-6bada895af4b");
            var listId = new Guid("526c7776-40e9-459b-b711-f32ad76dfc28");
            // IDXCoreAdapterFactory::CreateAdapterList(attribute count, attributes, riid, list).
            if (((delegate* unmanaged<void*, uint, Guid*, Guid*, void**, int>)VTable(factory)[3])(factory, 1, &graphics, &listId, &list) < 0)
                return chips;

            // IDXCoreAdapterList::GetAdapterCount().
            var count = ((delegate* unmanaged<void*, uint>)VTable(list)[4])(list);
            var adapterId = new Guid("f0db4c7f-fe5a-42a2-bd62-f2a6cf6fc83e");
            for (uint index = 0; index < count; index++)
            {
                void* adapter = null;
                // IDXCoreAdapterList::GetAdapter(index, riid, adapter).
                if (((delegate* unmanaged<void*, uint, Guid*, void**, int>)VTable(list)[3])(list, index, &adapterId, &adapter) < 0)
                    continue;
                try
                {
                    if (Flag(adapter, 11 /* IsHardware */) != true)
                        continue;
                    AdapterLuid luid;
                    if (Property(adapter, 0 /* InstanceLuid */, &luid, (nuint)sizeof(AdapterLuid)) < 0)
                        continue;
                    var name = Description(adapter);
                    chips[luid.Key] = new GraphicsChip(name, Flag(adapter, 12 /* IsIntegrated */) == true);
                }
                finally
                {
                    Release(adapter);
                }
            }
            return chips;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return chips;
        }
        finally
        {
            Release(list);
            Release(factory);
        }
    }

    private static bool? Flag(void* adapter, uint property)
    {
        byte value;
        return Property(adapter, property, &value, 1) < 0 ? null : value != 0;
    }

    private static string Description(void* adapter)
    {
        nuint size;
        // IDXCoreAdapter::GetPropertySize(property, size).
        if (((delegate* unmanaged<void*, uint, nuint*, int>)VTable(adapter)[7])(adapter, 2, &size) < 0 || size == 0)
            return "Graphics chip";
        var buffer = new byte[(int)size];
        fixed (byte* data = buffer)
        {
            if (Property(adapter, 2 /* DriverDescription */, data, size) < 0)
                return "Graphics chip";
        }
        return System.Text.Encoding.UTF8.GetString(buffer).TrimEnd('\0');
    }

    /// <summary>IDXCoreAdapter::GetProperty(property, size, data).</summary>
    private static int Property(void* adapter, uint property, void* data, nuint size) =>
        ((delegate* unmanaged<void*, uint, nuint, void*, int>)VTable(adapter)[6])(adapter, property, size, data);

    private static void** VTable(void* self) => *(void***)self;

    /// <summary>IUnknown::Release().</summary>
    private static void Release(void* self)
    {
        if (self != null)
            ((delegate* unmanaged<void*, uint>)VTable(self)[2])(self);
    }

    // The display config structures, laid out as wingdi.h declares them. A LUID is two 32-bit halves.
    [StructLayout(LayoutKind.Sequential)]
    private struct AdapterLuid
    {
        public uint Low;
        public int High;

        public readonly long Key => ((long)High << 32) | Low;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PathSourceInfo
    {
        public AdapterLuid Adapter;
        public uint Id;
        public uint ModeIndex;
        public uint Status;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PathTargetInfo
    {
        public AdapterLuid Adapter;
        public uint Id;
        public uint ModeIndex;
        public uint OutputTechnology;
        public uint Rotation;
        public uint Scaling;
        public uint RefreshNumerator;
        public uint RefreshDenominator;
        public int ScanLineOrdering;
        public int TargetAvailable;
        public uint Status;
    }

    // DISPLAYCONFIG_PATH_INFO: 72 bytes.
    [StructLayout(LayoutKind.Sequential)]
    private struct PathInfo
    {
        public PathSourceInfo Source;
        public PathTargetInfo Target;
        public uint Flags;
    }

    // DISPLAYCONFIG_MODE_INFO: 64 bytes, a union after the header. Only the source mode's fields are read.
    [StructLayout(LayoutKind.Explicit, Size = 64)]
    private struct ModeInfo
    {
        [FieldOffset(0)] public uint InfoType;
        [FieldOffset(16)] public uint Width;
        [FieldOffset(20)] public uint Height;
        [FieldOffset(28)] public int PositionX;
        [FieldOffset(32)] public int PositionY;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DeviceInfoHeader
    {
        public int Type;
        public uint Size;
        public AdapterLuid Adapter;
        public uint Id;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SourceDeviceName
    {
        public DeviceInfoHeader Header;
        public fixed char GdiDeviceName[32];
    }

    // DISPLAYCONFIG_TARGET_DEVICE_NAME: 420 bytes.
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct TargetDeviceName
    {
        public DeviceInfoHeader Header;
        public uint Flags;
        public uint OutputTechnology;
        public ushort EdidManufacturer;
        public ushort EdidProduct;
        public uint ConnectorInstance;
        public fixed char FriendlyName[64];
        public fixed char DevicePath[128];
    }

    // DEVMODEW: 220 bytes. Only the display fields are read.
    [StructLayout(LayoutKind.Explicit, Size = 220)]
    private struct DevMode
    {
        [FieldOffset(68)] public ushort Size;
        [FieldOffset(172)] public uint PelsWidth;
        [FieldOffset(176)] public uint PelsHeight;
        [FieldOffset(180)] public uint DisplayFlags;
        [FieldOffset(184)] public uint DisplayFrequency;
    }

    [LibraryImport("user32.dll")]
    private static partial int GetDisplayConfigBufferSizes(uint flags, out uint pathCount, out uint modeCount);

    [LibraryImport("user32.dll")]
    private static partial int QueryDisplayConfig(
        uint flags, ref uint pathCount, PathInfo* paths, ref uint modeCount, ModeInfo* modes, void* topology);

    [LibraryImport("user32.dll")]
    private static partial int DisplayConfigGetDeviceInfo(DeviceInfoHeader* request);

    [LibraryImport("user32.dll", EntryPoint = "EnumDisplaySettingsExW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int EnumDisplaySettingsEx(string deviceName, int modeIndex, DevMode* mode, uint flags);

    [LibraryImport("dxcore.dll")]
    private static partial int DXCoreCreateAdapterFactory(Guid* interfaceId, void** factory);
}
