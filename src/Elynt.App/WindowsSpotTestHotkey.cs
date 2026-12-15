using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Elynt.App;

/// <summary>
/// The spot test's hotkey, Ctrl+Shift+F9, registered for the main window with Windows' RegisterHotKey while a test runs.
/// Windows tells the window of each press even while a game has the keyboard, and nothing reads any other key: no
/// keyboard hook. Holding the keys counts as one press (MOD_NOREPEAT). NVIDIA's overlay takes Alt+F9 and Alt+F10, and
/// AMD's Ctrl+Shift with letters, so this one is free on most gaming PCs; when it isn't, the panel says so. The sounds
/// are tones (Beep), which Windows plays on the default speakers whatever its sound scheme, one after another on a
/// thread of their own so the window never waits for them.
/// </summary>
internal sealed partial class WindowsSpotTestHotkey(Window window) : ISpotTestHotkey
{
    private const int WmHotkey = 0x0312;
    private const uint ModControl = 0x0002;
    private const uint ModShift = 0x0004;
    private const uint ModNoRepeat = 0x4000;
    private const uint VkF9 = 0x78;

    /// <summary>The window's own id for the hotkey, from the range RegisterHotKey leaves to programs.</summary>
    private const int Id = 0x5130;

    private HwndSource? _source;
    private Action? _pressed;
    private Task _sounds = Task.CompletedTask;

    public string Keys => "Ctrl+Shift+F9";

    public bool Listen(Action pressed)
    {
        StopListening();
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == 0 || HwndSource.FromHwnd(handle) is not { } source)
            return false;
        if (!RegisterHotKey(handle, Id, ModControl | ModShift | ModNoRepeat, VkF9))
            return false;
        _source = source;
        _pressed = pressed;
        source.AddHook(Hook);
        return true;
    }

    public void StopListening()
    {
        if (_source is not { } source)
            return;
        source.RemoveHook(Hook);
        UnregisterHotKey(source.Handle, Id);
        _source = null;
        _pressed = null;
    }

    public void Play(SpotSound sound)
    {
        (uint Hz, uint Ms)[] tones = sound switch
        {
            SpotSound.RunStarted => [(880, 120)],
            SpotSound.RunEnded => [(660, 120), (880, 120)],
            _ => [(330, 450)],
        };
        _sounds = _sounds.ContinueWith(_ =>
        {
            foreach (var (hz, ms) in tones)
                Beep(hz, ms);
        }, TaskScheduler.Default);
    }

    /// <summary>A WM_HOTKEY for this window's hotkey: one press.</summary>
    private nint Hook(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == WmHotkey && wParam == Id && _pressed is { } pressed)
        {
            handled = true;
            pressed();
        }
        return 0;
    }

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool RegisterHotKey(nint hWnd, int id, uint fsModifiers, uint vk);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool UnregisterHotKey(nint hWnd, int id);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool Beep(uint frequency, uint duration);
}
