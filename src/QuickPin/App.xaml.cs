using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using QuickPin.Data;
using QuickPin.Services;
using QuickPin.ViewModels;
using QuickPin.Views;

namespace QuickPin;

public partial class App : Application
{
    private const string SingleInstanceMutexName = "QuickPin_Todo_SingleInstance_Mutex_v1";
    private Mutex? _singleInstanceMutex;

    private DatabaseService? _db;
    private ThemeService? _themeService;
    private UndoService? _undoService;
    private ClipboardMonitorService? _clipboardService;
    private MainViewModel? _viewModel;
    private MainWindow? _mainWindow;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _singleInstanceMutex = new Mutex(true, SingleInstanceMutexName, out var isFirstInstance);
        if (!isFirstInstance)
        {
            WindowNativeService.BroadcastWakeUp();
            Shutdown(0);
            return;
        }

        _db = new DatabaseService();
        _themeService = new ThemeService();
        _undoService = new UndoService(enableUiTimer: true);
        _clipboardService = new ClipboardMonitorService(_db.MediaDirectory);

        _viewModel = new MainViewModel(_db, _undoService, _themeService, _clipboardService, enableTimers: true);
        _themeService.ApplyTheme(_viewModel.ThemeMode);

        // Run daily snapshot backup off UI thread so startup stays <200ms
        var dbRef = _db;
        _ = Task.Run(() => dbRef.CreateDailyBackupIfNeeded());

        _mainWindow = new MainWindow(_viewModel, _clipboardService, _themeService);
        MainWindow = _mainWindow;

        var startMinimized = e.Args.Any(a => a.Equals("--minimized", StringComparison.OrdinalIgnoreCase));
        if (startMinimized)
        {
            // Ensure HWND exists for hotkey & clipboard listener while staying hidden in tray
            _mainWindow.ShowInTaskbar = false;
            _mainWindow.Show();
            _mainWindow.Hide();
        }
        else
        {
            _mainWindow.Show();
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try
        {
            _viewModel?.Dispose();
            _clipboardService?.Dispose();
            _undoService?.Dispose();
            _themeService?.Dispose();
            _db?.Dispose();
            _singleInstanceMutex?.ReleaseMutex();
            _singleInstanceMutex?.Dispose();
        }
        catch
        {
            // Safe shutdown
        }
        base.OnExit(e);
    }
}
