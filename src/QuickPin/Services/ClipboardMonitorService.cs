using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using QuickPin.Helpers;
using QuickPin.Models;

namespace QuickPin.Services;

public sealed class ClipboardMonitorService : IDisposable
{
    private const int WM_CLIPBOARDUPDATE = 0x031D;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool AddClipboardFormatListener(IntPtr hwnd);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RemoveClipboardFormatListener(IntPtr hwnd);

    private readonly string _mediaDir;
    private HwndSource? _hwndSource;
    private IntPtr _hwnd;
    private bool _listening;
    private bool _enabled = true;
    private DateTime _ignoreUntilUtc = DateTime.MinValue;
    private string? _lastSelfHash;

    public bool IsEnabled
    {
        get => _enabled;
        set => _enabled = value;
    }

    public event Action<ClipItem>? ClipCaptured;

    public ClipboardMonitorService(string mediaDir)
    {
        _mediaDir = mediaDir;
        Directory.CreateDirectory(_mediaDir);
    }

    public void Attach(Window window)
    {
        var helper = new WindowInteropHelper(window);
        _hwnd = helper.Handle;
        if (_hwnd == IntPtr.Zero) return;

        _hwndSource = HwndSource.FromHwnd(_hwnd);
        _hwndSource?.AddHook(WndProc);
        _listening = AddClipboardFormatListener(_hwnd);
    }

    public bool CopyItemToClipboard(ClipItem item, string fullMediaPath)
    {
        try
        {
            _lastSelfHash = item.ContentHash;
            _ignoreUntilUtc = DateTime.UtcNow.AddMilliseconds(600);

            if (item.ClipType == ClipType.Image)
            {
                if (string.IsNullOrWhiteSpace(fullMediaPath) || !File.Exists(fullMediaPath))
                    return false;

                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.UriSource = new Uri(fullMediaPath, UriKind.Absolute);
                bmp.EndInit();
                bmp.Freeze();

                RetryClipboardAction(() => Clipboard.SetImage(bmp));
                return true;
            }
            else
            {
                RetryClipboardAction(() => Clipboard.SetText(item.Content));
                return true;
            }
        }
        catch
        {
            return false;
        }
    }

    public bool CopyPlainText(string text)
    {
        if (string.IsNullOrEmpty(text)) return false;
        try
        {
            _lastSelfHash = ComputeSha256(text);
            _ignoreUntilUtc = DateTime.UtcNow.AddMilliseconds(600);
            RetryClipboardAction(() => Clipboard.SetText(text));
            return true;
        }
        catch
        {
            return false;
        }
    }

    public ClipItem? CreateClipFromText(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;

        // Avoid huge megabyte clipboard pastes slowing down lightweight storage
        if (text.Length > 200_000)
            text = text[..200_000];

        var hash = ComputeSha256(text);
        var isLink = TagParser.IsUrl(text);
        return new ClipItem
        {
            ClipType = isLink ? ClipType.Link : ClipType.Text,
            Content = text,
            ContentHash = hash,
            CreatedAt = DateTime.Now,
            LastUsedAt = DateTime.Now
        };
    }

    public ClipItem? CreateClipFromImageFile(string sourceImagePath)
    {
        try
        {
            if (!File.Exists(sourceImagePath)) return null;
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.UriSource = new Uri(sourceImagePath, UriKind.Absolute);
            bmp.EndInit();
            bmp.Freeze();
            return CreateClipFromBitmap(bmp);
        }
        catch
        {
            return null;
        }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_CLIPBOARDUPDATE && _enabled)
        {
            if (DateTime.UtcNow < _ignoreUntilUtc)
                return IntPtr.Zero;

            TryCaptureCurrentClipboard();
        }
        return IntPtr.Zero;
    }

    private const string FormatExcludeMonitor = "ExcludeClipboardContentFromMonitorProcessing";
    private const string FormatCanIncludeHistory = "CanIncludeInClipboardHistory";
    private const string FormatViewerIgnore = "Clipboard Viewer Ignore";

    public static bool ShouldExcludeFromMonitoring(IDataObject? dataObject)
    {
        if (dataObject is null)
            return false;

        try
        {
            if (dataObject.GetDataPresent(FormatExcludeMonitor, false) ||
                dataObject.GetDataPresent(FormatViewerIgnore, false))
            {
                return true;
            }

            if (dataObject.GetDataPresent(FormatCanIncludeHistory, false))
            {
                var raw = dataObject.GetData(FormatCanIncludeHistory, false);
                if (raw is int intVal && intVal == 0)
                    return true;
                if (raw is byte[] bytes && bytes.Length >= 4 && BitConverter.ToInt32(bytes, 0) == 0)
                    return true;
                if (raw is MemoryStream ms)
                {
                    var arr = ms.ToArray();
                    if (arr.Length >= 4 && BitConverter.ToInt32(arr, 0) == 0)
                        return true;
                }
            }
        }
        catch
        {
            // Ignore malformed custom clipboard format payloads
        }

        return false;
    }

    private void TryCaptureCurrentClipboard()
    {
        try
        {
            ClipItem? captured = null;

            RetryClipboardAction(() =>
            {
                if (ShouldExcludeFromMonitoring(Clipboard.GetDataObject()))
                    return;

                if (Clipboard.ContainsText())
                {
                    var text = Clipboard.GetText();
                    if (!string.IsNullOrWhiteSpace(text))
                    {
                        var hash = ComputeSha256(text);
                        if (DateTime.UtcNow < _ignoreUntilUtc && hash == _lastSelfHash)
                            return;

                        captured = CreateClipFromText(text);
                    }
                }
                else if (Clipboard.ContainsImage())
                {
                    var image = Clipboard.GetImage();
                    if (image is not null)
                    {
                        captured = CreateClipFromBitmap(image);
                    }
                }
            });

            if (captured is not null)
            {
                if (DateTime.UtcNow < _ignoreUntilUtc && captured.ContentHash == _lastSelfHash)
                    return;

                ClipCaptured?.Invoke(captured);
            }
        }
        catch
        {
            // Another process holds clipboard lock; silently skip this tick
        }
    }

    private ClipItem? CreateClipFromBitmap(BitmapSource bitmap)
    {
        using var ms = new MemoryStream();
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        encoder.Save(ms);
        var bytes = ms.ToArray();
        if (bytes.Length == 0 || bytes.Length > 20 * 1024 * 1024)
            return null;

        var hash = ComputeSha256(bytes);
        var fileName = $"clip_{hash[..16]}.png";
        var fullPath = Path.Combine(_mediaDir, fileName);

        if (!File.Exists(fullPath))
        {
            File.WriteAllBytes(fullPath, bytes);
        }

        return new ClipItem
        {
            ClipType = ClipType.Image,
            Content = $"图片 {bitmap.PixelWidth}×{bitmap.PixelHeight}",
            ContentHash = hash,
            ImagePath = fileName,
            ImageWidth = bitmap.PixelWidth,
            ImageHeight = bitmap.PixelHeight,
            CreatedAt = DateTime.Now,
            LastUsedAt = DateTime.Now
        };
    }

    private static void RetryClipboardAction(Action action)
    {
        for (var i = 0; i < 4; i++)
        {
            try
            {
                action();
                return;
            }
            catch (COMException) when (i < 3)
            {
                Thread.Sleep(25);
            }
        }
    }

    public static string ComputeSha256(string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        return ComputeSha256(bytes);
    }

    public static string ComputeSha256(byte[] data)
    {
        var hash = SHA256.HashData(data);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public void Dispose()
    {
        if (_listening && _hwnd != IntPtr.Zero)
        {
            RemoveClipboardFormatListener(_hwnd);
            _listening = false;
        }
        _hwndSource?.RemoveHook(WndProc);
        _hwndSource = null;
    }
}
