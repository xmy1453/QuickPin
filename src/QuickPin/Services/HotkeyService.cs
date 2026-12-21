using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace QuickPin.Services;

public sealed class HotkeyService : IDisposable
{
    private const int WM_HOTKEY = 0x0312;
    private const int HOTKEY_ID_TOGGLE = 9001;
    private const int HOTKEY_ID_UNLOCK = 9002;

    private const uint MOD_ALT = 0x0001;
    private const uint MOD_CONTROL = 0x0002;
    private const uint MOD_SHIFT = 0x0004;
    private const uint MOD_NOREPEAT = 0x4000;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    private HwndSource? _hwndSource;
    private IntPtr _hwnd;
    private bool _toggleRegistered;
    private bool _unlockRegistered;

    public string CurrentToggleHotkey { get; private set; } = "Alt+Space";
    public bool IsToggleHotkeyRegistered => _toggleRegistered;

    public event Action? ToggleWindowRequested;
    public event Action? ToggleClickThroughRequested;

    public void Attach(Window window, string toggleHotkey)
    {
        var helper = new WindowInteropHelper(window);
        _hwnd = helper.Handle;
        if (_hwnd == IntPtr.Zero) return;

        _hwndSource = HwndSource.FromHwnd(_hwnd);
        _hwndSource?.AddHook(WndProc);

        RegisterToggleHotkey(toggleHotkey);
        // Ctrl + Shift + L to lock/unlock click-through mode
        _unlockRegistered = RegisterHotKey(_hwnd, HOTKEY_ID_UNLOCK, MOD_CONTROL | MOD_SHIFT | MOD_NOREPEAT, 0x4C);
    }

    public bool RegisterToggleHotkey(string hotkeyName)
    {
        if (_hwnd == IntPtr.Zero) return false;

        if (_toggleRegistered)
        {
            UnregisterHotKey(_hwnd, HOTKEY_ID_TOGGLE);
            _toggleRegistered = false;
        }

        var (mods, vk) = ParsePreset(hotkeyName);
        _toggleRegistered = RegisterHotKey(_hwnd, HOTKEY_ID_TOGGLE, mods | MOD_NOREPEAT, vk);
        CurrentToggleHotkey = hotkeyName;
        return _toggleRegistered;
    }

    public static string[] AvailablePresets { get; } =
    [
        "Alt+Space",
        "Alt+Q",
        "Ctrl+Shift+Space",
        "Ctrl+Alt+T"
    ];

    private static (uint Modifiers, uint VirtualKey) ParsePreset(string preset) => preset switch
    {
        "Alt+Q" => (MOD_ALT, 0x51),                     // Q
        "Ctrl+Shift+Space" => (MOD_CONTROL | MOD_SHIFT, 0x20), // Space
        "Ctrl+Alt+T" => (MOD_CONTROL | MOD_ALT, 0x54),  // T
        _ => (MOD_ALT, 0x20)                            // Alt+Space
    };

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_HOTKEY)
        {
            var id = wParam.ToInt32();
            if (id == HOTKEY_ID_TOGGLE)
            {
                ToggleWindowRequested?.Invoke();
                handled = true;
            }
            else if (id == HOTKEY_ID_UNLOCK)
            {
                ToggleClickThroughRequested?.Invoke();
                handled = true;
            }
        }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        if (_hwnd != IntPtr.Zero)
        {
            if (_toggleRegistered) UnregisterHotKey(_hwnd, HOTKEY_ID_TOGGLE);
            if (_unlockRegistered) UnregisterHotKey(_hwnd, HOTKEY_ID_UNLOCK);
            _toggleRegistered = false;
            _unlockRegistered = false;
        }
        _hwndSource?.RemoveHook(WndProc);
        _hwndSource = null;
    }
}
