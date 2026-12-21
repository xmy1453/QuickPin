using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Win32;

namespace QuickPin.Services;

public static class WindowNativeService
{
    private const int GWL_STYLE = -16;
    private const int GWL_EXSTYLE = -20;
    private const int WS_SYSMENU = 0x00080000;
    private const int WS_THICKFRAME = 0x00040000;
    private const int WS_EX_TRANSPARENT = 0x00000020;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_LAYERED = 0x00080000;
    private const uint LWA_ALPHA = 0x00000002;
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_FRAMECHANGED = 0x0020;
    private const int SW_RESTORE = 9;

    // Windows 11 DWM Attributes
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWA_BORDER_COLOR = 34;

    private const int DWMWCP_DONOTROUND = 1;
    private const int DWMWCP_ROUND = 2;
    private const int DWMWA_COLOR_NONE = unchecked((int)0xFFFFFFFE);
    private const int WCA_ACCENT_POLICY = 19;
    private const int ACCENT_DISABLED = 0;
    private const int ACCENT_ENABLE_ACRYLICBLURBEHIND = 4;
    private const int ACCENT_FLAG_BORDER_ALL = 2;
    private const uint DWM_BB_ENABLE = 0x00000001;
    private const uint DWM_BB_BLURREGION = 0x00000002;

    private const string StartupRunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string StartupAppName = "QuickPinTodo";

    public static readonly uint WakeUpMessage = RegisterWindowMessage("QuickPin_SingleInstance_WakeUp_v1");

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint crKey, byte bAlpha, uint dwFlags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmEnableBlurBehindWindow(IntPtr hwnd, ref DWM_BLURBEHIND pBlurBehind);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateRectRgn(int x1, int y1, int x2, int y2);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr hObject);

    [StructLayout(LayoutKind.Sequential)]
    private struct DWM_BLURBEHIND
    {
        public uint dwFlags;
        [MarshalAs(UnmanagedType.Bool)]
        public bool fEnable;
        public IntPtr hRgnBlur;
        [MarshalAs(UnmanagedType.Bool)]
        public bool fTransitionOnMaximized;
    }

    [DllImport("user32.dll")]
    private static extern int SetWindowCompositionAttribute(IntPtr hwnd, ref WINDOWCOMPOSITIONATTRIBDATA data);

    [StructLayout(LayoutKind.Sequential)]
    private struct ACCENT_POLICY
    {
        public int AccentState;
        public int AccentFlags;
        public uint GradientColor; // ABGR
        public int AnimationId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WINDOWCOMPOSITIONATTRIBDATA
    {
        public int Attribute;
        public IntPtr Data;
        public int SizeOfData;
    }

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint RegisterWindowMessage(string lpString);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [StructLayout(LayoutKind.Sequential)]
    public struct POINT
    {
        public int X;
        public int Y;
    }

    private const int WM_SYSCOMMAND = 0x0112;
    private const int SC_SIZE_BOTTOMRIGHT = 0xF008;

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    public static void BeginResizeBottomRight(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;
        SendMessage(hwnd, WM_SYSCOMMAND, new IntPtr(SC_SIZE_BOTTOMRIGHT), IntPtr.Zero);
    }

    public static void EnableWin11LiquidGlass(Window window, bool isDark, bool rounded = true)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;

        try
        {
            // Strip WS_SYSMENU so Windows 11 NEVER paints ghost native — □ × buttons over our custom toolbar,
            // while keeping WS_THICKFRAME for native 144Hz GPU WindowChrome resizing.
            var style = GetWindowLong(hwnd, GWL_STYLE);
            style = (style & ~WS_SYSMENU) | WS_THICKFRAME;
            SetWindowLong(hwnd, GWL_STYLE, style);
            SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_FRAMECHANGED);

            var dark = isDark ? 1 : 0;
            DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));

            var corner = rounded ? DWMWCP_ROUND : DWMWCP_DONOTROUND;
            DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref corner, sizeof(int));

            // Suppress Win11 default DWM border so our rounder Liquid Glass R-corners render cleanly
            var noBorder = DWMWA_COLOR_NONE;
            DwmSetWindowAttribute(hwnd, DWMWA_BORDER_COLOR, ref noBorder, sizeof(int));

            // Real Win11 Gaussian Blur Acrylic via SetWindowCompositionAttribute (paired with GlassFrameThickness="0"):
            // Keeps 144Hz GPU WindowChrome resizing + real Gaussian frosted blur + dynamic 35%–100% opacity.
            ApplyAcrylicBlurTint(window, isDark, opacity: 0.96);
        }
        catch
        {
            // Older Windows 10 builds safely fall back to solid WPF glass gradients
        }
    }

    public static void ApplyGlassMode(Window window, bool isDark, bool blurEnabled, double value)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;

        try
        {
            var clamped = Math.Clamp(value, 0.35, 1.0);
            if (blurEnabled)
            {
                // Turn off plain BlurBehind so Acrylic owns composition cleanly
                var bbOff = new DWM_BLURBEHIND { dwFlags = DWM_BB_ENABLE, fEnable = false, hRgnBlur = IntPtr.Zero };
                DwmEnableBlurBehindWindow(hwnd, ref bbOff);

                // Map blur strength 0.35..1.0 -> Acrylic frost tint alpha (light frost -> rich frosted glass)
                var tintAlpha = (uint)Math.Clamp((int)Math.Round((clamped - 0.35) / 0.65 * 145 + 6), 6, 160);
                var bgr = isDark ? 0x00201A17u : 0x00FAF5F3u;
                SetAccentPolicy(hwnd, ACCENT_ENABLE_ACRYLICBLURBEHIND, ACCENT_FLAG_BORDER_ALL, (tintAlpha << 24) | bgr);
            }
            else
            {
                // Disable Acrylic completely and enable true GPU per-pixel alpha transparency
                SetAccentPolicy(hwnd, ACCENT_DISABLED, 0, 0);
                var rgn = CreateRectRgn(0, 0, -1, -1);
                try
                {
                    var bbOn = new DWM_BLURBEHIND
                    {
                        dwFlags = DWM_BB_ENABLE | DWM_BB_BLURREGION,
                        fEnable = true,
                        hRgnBlur = rgn
                    };
                    DwmEnableBlurBehindWindow(hwnd, ref bbOn);
                }
                finally
                {
                    if (rgn != IntPtr.Zero)
                        DeleteObject(rgn);
                }
            }
        }
        catch { }
    }

    public static void ApplyAcrylicBlurTint(Window window, bool isDark, double opacity)
        => ApplyGlassMode(window, isDark, blurEnabled: true, value: opacity);

    private static void SetAccentPolicy(IntPtr hwnd, int state, int flags, uint gradientColor)
    {
        var accent = new ACCENT_POLICY
        {
            AccentState = state,
            AccentFlags = flags,
            GradientColor = gradientColor
        };

        var size = Marshal.SizeOf(accent);
        var ptr = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(accent, ptr, false);
            var data = new WINDOWCOMPOSITIONATTRIBDATA
            {
                Attribute = WCA_ACCENT_POLICY,
                Data = ptr,
                SizeOfData = size
            };
            SetWindowCompositionAttribute(hwnd, ref data);
        }
        finally
        {
            Marshal.FreeHGlobal(ptr);
        }
    }

    public static void SetDwmThemeAndCorners(Window window, bool isDark, bool rounded)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;

        try
        {
            var dark = isDark ? 1 : 0;
            DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));

            var corner = rounded ? DWMWCP_ROUND : DWMWCP_DONOTROUND;
            DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref corner, sizeof(int));
        }
        catch { }
    }

    public static void ApplyOpacityAndClickThrough(Window window, double opacity, bool clickThrough)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;

        // NOTE: WPF strips WS_EX_LAYERED on AllowsTransparency=False HwndTargets.
        // True 35%–100% GPU opacity is applied via RootCard.Opacity over DwmEnableBlurBehindWindow(-1).
        var style = GetWindowLong(hwnd, GWL_EXSTYLE);
        if (clickThrough)
            style |= WS_EX_TRANSPARENT;
        else
            style &= ~WS_EX_TRANSPARENT;

        SetWindowLong(hwnd, GWL_EXSTYLE, style);
    }

    public static void SetClickThrough(Window window, bool enable)
    {
        ApplyOpacityAndClickThrough(window, 1.0, enable);
    }

    public static void HideFromAltTab(Window window, bool hide)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;

        var style = GetWindowLong(hwnd, GWL_EXSTYLE);
        if (hide)
            style |= WS_EX_TOOLWINDOW;
        else
            style &= ~WS_EX_TOOLWINDOW;

        SetWindowLong(hwnd, GWL_EXSTYLE, style);
    }

    public static void ForceBringToFront(Window window)
    {
        if (!window.IsVisible)
            window.Show();

        if (window.WindowState == WindowState.Minimized)
            window.WindowState = WindowState.Normal;

        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd != IntPtr.Zero)
        {
            ShowWindow(hwnd, SW_RESTORE);
            SetForegroundWindow(hwnd);
        }

        window.Activate();
        window.Focus();
    }

    public static void BroadcastWakeUp()
    {
        PostMessage(new IntPtr(0xFFFF), WakeUpMessage, IntPtr.Zero, IntPtr.Zero);
    }

    public static POINT GetCursorScreenPosition()
    {
        GetCursorPos(out var pt);
        return pt;
    }

    public static bool IsLaunchAtStartupEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(StartupRunKey, false);
            return key?.GetValue(StartupAppName) is string val && !string.IsNullOrWhiteSpace(val);
        }
        catch
        {
            return false;
        }
    }

    public static void SetLaunchAtStartup(bool enable)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(StartupRunKey, true);
            if (key is null) return;

            if (enable)
            {
                var exePath = Process.GetCurrentProcess().MainModule?.FileName;
                if (!string.IsNullOrWhiteSpace(exePath))
                {
                    key.SetValue(StartupAppName, $"\"{exePath}\" --minimized");
                }
            }
            else
            {
                key.DeleteValue(StartupAppName, false);
            }
        }
        catch
        {
            // Registry write denied — non-fatal
        }
    }
}
