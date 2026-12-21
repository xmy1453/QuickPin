using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using QuickPin.Models;
using WinForms = System.Windows.Forms;

namespace QuickPin.Services;

public sealed class TrayService : IDisposable
{
    private readonly WinForms.NotifyIcon _notifyIcon;
    private readonly Icon _trayIcon;
    private readonly WinForms.ToolStripMenuItem _pinItem;
    private readonly WinForms.ToolStripMenuItem _lockItem;
    private readonly WinForms.ToolStripMenuItem _clipItem;
    private readonly WinForms.ToolStripMenuItem _themeSystemItem;
    private readonly WinForms.ToolStripMenuItem _themeLightItem;
    private readonly WinForms.ToolStripMenuItem _themeDarkItem;

    public event Action? ToggleShowRequested;
    public event Action? TogglePinRequested;
    public event Action? ToggleClickThroughRequested;
    public event Action? ToggleClipListenRequested;
    public event Action<ThemeMode>? ThemeModeRequested;
    public event Action? ExitRequested;

    public TrayService()
    {
        _trayIcon = CreateAppIcon();

        var menu = new WinForms.ContextMenuStrip();

        var showItem = new WinForms.ToolStripMenuItem("显示 / 隐藏窗口");
        showItem.Click += (_, _) => ToggleShowRequested?.Invoke();
        menu.Items.Add(showItem);

        menu.Items.Add(new WinForms.ToolStripSeparator());

        _pinItem = new WinForms.ToolStripMenuItem("窗口置顶固定") { CheckOnClick = false };
        _pinItem.Click += (_, _) => TogglePinRequested?.Invoke();
        menu.Items.Add(_pinItem);

        _lockItem = new WinForms.ToolStripMenuItem("锁定防误触 / 鼠标穿透 (Ctrl+Shift+L)") { CheckOnClick = false };
        _lockItem.Click += (_, _) => ToggleClickThroughRequested?.Invoke();
        menu.Items.Add(_lockItem);

        _clipItem = new WinForms.ToolStripMenuItem("自动储存剪贴板") { CheckOnClick = false };
        _clipItem.Click += (_, _) => ToggleClipListenRequested?.Invoke();
        menu.Items.Add(_clipItem);

        var themeMenu = new WinForms.ToolStripMenuItem("外观主题");
        _themeSystemItem = new WinForms.ToolStripMenuItem("跟随系统");
        _themeLightItem = new WinForms.ToolStripMenuItem("浅色模式");
        _themeDarkItem = new WinForms.ToolStripMenuItem("深色模式");
        _themeSystemItem.Click += (_, _) => ThemeModeRequested?.Invoke(ThemeMode.System);
        _themeLightItem.Click += (_, _) => ThemeModeRequested?.Invoke(ThemeMode.Light);
        _themeDarkItem.Click += (_, _) => ThemeModeRequested?.Invoke(ThemeMode.Dark);
        themeMenu.DropDownItems.AddRange([_themeSystemItem, _themeLightItem, _themeDarkItem]);
        menu.Items.Add(themeMenu);

        menu.Items.Add(new WinForms.ToolStripSeparator());

        var exitItem = new WinForms.ToolStripMenuItem("退出 QuickPin");
        exitItem.Click += (_, _) => ExitRequested?.Invoke();
        menu.Items.Add(exitItem);

        _notifyIcon = new WinForms.NotifyIcon
        {
            Icon = _trayIcon,
            Text = "QuickPin 轻贴待办",
            Visible = true,
            ContextMenuStrip = menu
        };

        _notifyIcon.MouseClick += (_, e) =>
        {
            if (e.Button == WinForms.MouseButtons.Left)
            {
                ToggleShowRequested?.Invoke();
            }
        };
    }

    public void UpdateState(bool isPinned, bool isClickThrough, bool isClipListening, ThemeMode themeMode)
    {
        _pinItem.Checked = isPinned;
        _lockItem.Checked = isClickThrough;
        _clipItem.Checked = isClipListening;
        _themeSystemItem.Checked = themeMode == ThemeMode.System;
        _themeLightItem.Checked = themeMode == ThemeMode.Light;
        _themeDarkItem.Checked = themeMode == ThemeMode.Dark;
    }

    public void ShowBalloon(string title, string message)
    {
        _notifyIcon.ShowBalloonTip(2000, title, message, WinForms.ToolTipIcon.None);
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    private static Icon CreateAppIcon()
    {
        using var bmp = new Bitmap(32, 32);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Color.Transparent);

        // Apple-style rounded squircle gradient in System Blue
        using var path = RoundedRect(new RectangleF(2, 2, 28, 28), 8);
        using var brush = new LinearGradientBrush(
            new PointF(2, 2),
            new PointF(30, 30),
            Color.FromArgb(255, 10, 132, 255),
            Color.FromArgb(255, 0, 102, 214));
        g.FillPath(brush, path);

        // Crisp white checkmark
        using var pen = new Pen(Color.White, 3.0f)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
            LineJoin = LineJoin.Round
        };
        g.DrawLines(pen, [new PointF(9.5f, 16.5f), new PointF(14.2f, 21.2f), new PointF(23.0f, 11.5f)]);

        var hIcon = bmp.GetHicon();
        try
        {
            return (Icon)Icon.FromHandle(hIcon).Clone();
        }
        finally
        {
            DestroyIcon(hIcon);
        }
    }

    private static GraphicsPath RoundedRect(RectangleF bounds, float radius)
    {
        var d = radius * 2;
        var path = new GraphicsPath();
        path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
        path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
        path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
        path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    public void Dispose()
    {
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _trayIcon.Dispose();
    }
}
