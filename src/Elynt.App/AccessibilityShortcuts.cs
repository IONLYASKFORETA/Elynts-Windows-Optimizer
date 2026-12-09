using System.Runtime.InteropServices;
using Microsoft.Win32;
using Serilog;

namespace Elynt.App;

/// <summary>
/// The service writes the Sticky Keys and Filter Keys flags to the registry, but Windows only reads them at sign-in.
/// This tells the signed-in session to use the shortcut setting now in the registry, so pressing Shift five times or
/// holding the right Shift stops (or starts again) asking straight away. It changes nothing the service didn't already
/// change: only the shortcut bit is copied, and the registry isn't written.
/// </summary>
internal static partial class AccessibilityShortcuts
{
    private const uint SpiGetFilterKeys = 0x0032;
    private const uint SpiSetFilterKeys = 0x0033;
    private const uint SpiGetStickyKeys = 0x003A;
    private const uint SpiSetStickyKeys = 0x003B;
    private const uint SpifSendChange = 0x0002;
    // SKF_HOTKEYACTIVE and FKF_HOTKEYACTIVE: the keyboard shortcut that turns the feature on.
    private const uint HotkeyActive = 0x4;

    public static void ReloadFromRegistry()
    {
        var sticky = new StickyKeys { Size = (uint)Marshal.SizeOf<StickyKeys>() };
        if (SystemParametersInfo(SpiGetStickyKeys, sticky.Size, ref sticky, 0))
        {
            sticky.Flags = WithShortcut(sticky.Flags, @"Control Panel\Accessibility\StickyKeys");
            if (!SystemParametersInfo(SpiSetStickyKeys, sticky.Size, ref sticky, SpifSendChange))
                Warn("Sticky Keys");
        }
        else
        {
            Warn("Sticky Keys");
        }

        var filter = new FilterKeys { Size = (uint)Marshal.SizeOf<FilterKeys>() };
        if (SystemParametersInfo(SpiGetFilterKeys, filter.Size, ref filter, 0))
        {
            filter.Flags = WithShortcut(filter.Flags, @"Control Panel\Accessibility\Keyboard Response");
            if (!SystemParametersInfo(SpiSetFilterKeys, filter.Size, ref filter, SpifSendChange))
                Warn("Filter Keys");
        }
        else
        {
            Warn("Filter Keys");
        }
    }

    /// <summary>The session's flags with the shortcut bit as the registry has it. No readable value leaves them as they are.</summary>
    private static uint WithShortcut(uint flags, string keyPath)
    {
        using var key = Registry.CurrentUser.OpenSubKey(keyPath);
        if (!uint.TryParse(key?.GetValue("Flags")?.ToString(), out var saved))
            return flags;
        return (saved & HotkeyActive) != 0 ? flags | HotkeyActive : flags & ~HotkeyActive;
    }

    private static void Warn(string feature) =>
        Log.Warning("Couldn't reload the {Feature} shortcut (error {Error}); it applies at next sign-in", feature, Marshal.GetLastPInvokeError());

    [StructLayout(LayoutKind.Sequential)]
    private struct StickyKeys
    {
        public uint Size;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FilterKeys
    {
        public uint Size;
        public uint Flags;
        public uint WaitMs;
        public uint DelayMs;
        public uint RepeatMs;
        public uint BounceMs;
    }

    [LibraryImport("user32.dll", EntryPoint = "SystemParametersInfoW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SystemParametersInfo(uint action, uint param, ref StickyKeys value, uint flags);

    [LibraryImport("user32.dll", EntryPoint = "SystemParametersInfoW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SystemParametersInfo(uint action, uint param, ref FilterKeys value, uint flags);
}
