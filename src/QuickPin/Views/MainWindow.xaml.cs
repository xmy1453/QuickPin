using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using QuickPin.Models;
using QuickPin.Services;
using QuickPin.ViewModels;
using WinForms = System.Windows.Forms;

namespace QuickPin.Views;

public partial class MainWindow : Window
{
    private const double MinExpandedWidth = 276;
    private const double MinExpandedHeight = 260;
    private const double CollapsedOuterHeight = 46;
    private const double EdgeDockThreshold = 14;
    private const double EdgePeekStrip = 8;

    private readonly MainViewModel _vm;
    private readonly ClipboardMonitorService _clipboardService;
    private readonly ThemeService _themeService;
    private readonly HotkeyService _hotkeyService = new();
    private readonly TrayService _trayService = new();
    private readonly DispatcherTimer _edgeDockTimer;
    private readonly DispatcherTimer _dragAutoScrollTimer;

    private HwndSource? _hwndSource;
    private bool _isExplicitExit;
    private bool _isEdgeHidden;
    private bool _isMaximizedWindow;
    private Rect _preMaximizeBounds;
    private DockEdge _dockedEdge = DockEdge.None;
    private double _dockRestoreLeft;
    private double _dockRestoreTop;

    // Phone-App-Style Live Floating Drag & FLIP Push-Aside State
    private Point _dragStartPoint;
    private Point _dragGrabOffset;
    private Point _lastDragPointerPos;
    private TodoItem? _dragCandidate;
    private Border? _dragSourceCard;
    private TodoItem? _draggingTodo;
    private Border? _floatingGhost;
    private ScaleTransform? _floatingGhostScale;
    private double _floatingCardHeight;
    private bool _isLiveDragging;
    private bool _orderChangedDuringDrag;
    private CategoryItem? _hoveredDropCategory;

    // Tag Brush (Format Painter) Sweep State
    private bool _isBrushSweeping;
    private readonly HashSet<long> _brushPaintedTodoIds = new();
    private int _brushPaintedCount;

    public MainWindow(MainViewModel viewModel, ClipboardMonitorService clipboardService, ThemeService themeService)
    {
        InitializeComponent();
        _vm = viewModel;
        _clipboardService = clipboardService;
        _themeService = themeService;
        DataContext = _vm;

        RestoreSavedGeometry();

        _vm.AlwaysOnTopChanged += isPinned => Topmost = isPinned;
        _vm.ClickThroughChanged += ApplyClickThroughVisualAndNative;
        _vm.CollapsedChanged += ApplyCollapsedState;
        _vm.EdgeDockChanged += OnEdgeDockSettingChanged;
        _vm.GlobalHotkeyChanged += hk =>
        {
            var ok = _hotkeyService.RegisterToggleHotkey(hk);
            _vm.HotkeyConflictWarning = !ok;
        };
        _vm.PreviewImageRequested += OpenImagePreview;
        _vm.EditTodoRequested += StartEditingTodoItem;
        _vm.SettingsOpenChanged += ApplySubtleSettingsBackdropBlur;
        _vm.StateChangedForTray += SyncTrayMenu;
        _themeService.EffectiveThemeChanged += isDark =>
        {
            WindowNativeService.SetDwmThemeAndCorners(this, isDark, !_isMaximizedWindow);
            ApplyGlassEffect();
        };

        SettingsPopup.CustomPopupPlacementCallback = SettingsPopup_CustomPlacement;

        _vm.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(MainViewModel.IsAddCategoryOpen) && _vm.IsAddCategoryOpen)
            {
                Dispatcher.BeginInvoke(DispatcherPriority.Input, () => NewCategoryBox.Focus());
            }
            else if (args.PropertyName == nameof(MainViewModel.IsAddTagOpen) && _vm.IsAddTagOpen)
            {
                Dispatcher.BeginInvoke(DispatcherPriority.Input, () => NewTagBox.Focus());
            }
            else if (args.PropertyName is nameof(MainViewModel.WindowOpacity)
                     or nameof(MainViewModel.IsBlurEnabled)
                     or nameof(MainViewModel.BlurStrength))
            {
                ApplyGlassEffect();
            }
        };

        _hotkeyService.ToggleWindowRequested += ToggleShowHideFromHotkey;
        _hotkeyService.ToggleClickThroughRequested += () => _vm.IsClickThroughLocked = !_vm.IsClickThroughLocked;

        _trayService.ToggleShowRequested += ToggleShowHideFromTray;
        _trayService.TogglePinRequested += () => _vm.IsAlwaysOnTop = !_vm.IsAlwaysOnTop;
        _trayService.ToggleClickThroughRequested += () => _vm.IsClickThroughLocked = !_vm.IsClickThroughLocked;
        _trayService.ToggleClipListenRequested += () => _vm.ClipboardListenEnabled = !_vm.ClipboardListenEnabled;
        _trayService.ThemeModeRequested += mode => _vm.ThemeMode = mode;
        _trayService.ExitRequested += ExitApplication;

        _edgeDockTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(140) };
        _edgeDockTimer.Tick += EdgeDockTimer_Tick;

        _dragAutoScrollTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        _dragAutoScrollTimer.Tick += DragAutoScrollTimer_Tick;

        SourceInitialized += MainWindow_SourceInitialized;
        LocationChanged += (_, _) =>
        {
            SyncSettingsPopupPosition();
            PersistGeometryIfNormal();
        };
        SizeChanged += (_, _) =>
        {
            SyncSettingsPopupPosition();
            PersistGeometryIfNormal();
        };
        Deactivated += (_, _) => _vm.FlushSettings();
        Closing += MainWindow_Closing;
    }

    private void MainWindow_SourceInitialized(object? sender, EventArgs e)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        _hwndSource = HwndSource.FromHwnd(hwnd);
        if (_hwndSource is not null)
        {
            _hwndSource.AddHook(WndProc);
            // Allow Win11 GPU Acrylic backdrop to shine cleanly through transparent window background
            _hwndSource.CompositionTarget.BackgroundColor = Colors.Transparent;
        }

        WindowNativeService.EnableWin11LiquidGlass(this, _themeService.IsCurrentlyDark, rounded: true);
        ApplyGlassEffect();
        WindowNativeService.ApplyOpacityAndClickThrough(this, _vm.WindowOpacity, _vm.IsClickThroughLocked);

        _clipboardService.Attach(this);
        _hotkeyService.Attach(this, _vm.GlobalHotkey);
        _vm.HotkeyConflictWarning = !_hotkeyService.IsToggleHotkeyRegistered;

        Topmost = _vm.IsAlwaysOnTop;
        ApplyCollapsedState(_vm.IsCollapsed);

        SyncTrayMenu();
        if (_vm.EdgeDockEnabled)
            _edgeDockTimer.Start();
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WindowNativeService.WakeUpMessage)
        {
            ShowAndFocus();
            handled = true;
        }
        else if (msg == 0x0084 && _vm.IsClickThroughLocked) // WM_NCHITTEST -> HTTRANSPARENT
        {
            handled = true;
            return new IntPtr(-1);
        }
        return IntPtr.Zero;
    }

    private void ApplyGlassEffect()
    {
        if (_vm.IsBlurEnabled)
        {
            var blur = Math.Clamp(_vm.BlurStrength, 0.35, 1.0);
            // Smoothly blend frosted card layer with native Win11 Acrylic blur intensity
            RootCard.Opacity = 0.58 + ((blur - 0.35) / 0.65) * 0.40;
            WindowNativeService.ApplyGlassMode(this, _themeService.IsCurrentlyDark, blurEnabled: true, value: blur);
        }
        else
        {
            var opacity = Math.Clamp(_vm.WindowOpacity, 0.35, 1.0);
            RootCard.Opacity = opacity;
            WindowNativeService.ApplyGlassMode(this, _themeService.IsCurrentlyDark, blurEnabled: false, value: opacity);
        }
    }

    private CustomPopupPlacement[] SettingsPopup_CustomPlacement(Size popupSize, Size targetSize, Point offset)
    {
        // Anchor cleanly to the bottom-left of the Settings icon (consistent regardless of window resize or UI zoom)
        // +10 compensates for the 10px outer drop-shadow margin on the popup card.
        var x = targetSize.Width - popupSize.Width + 12;
        var yBelow = targetSize.Height + 2;
        var yAbove = -popupSize.Height + 8;

        return
        [
            new CustomPopupPlacement(new Point(x, yBelow), PopupPrimaryAxis.Horizontal),
            new CustomPopupPlacement(new Point(x, yAbove), PopupPrimaryAxis.Horizontal)
        ];
    }

    private void ApplySubtleSettingsBackdropBlur(bool isOpen)
    {
        if (isOpen && !_vm.IsCollapsed)
        {
            var blur = new BlurEffect { Radius = 3.5, RenderingBias = RenderingBias.Performance };
            TopTabsArea.Effect = blur;
            MainContentArea.Effect = blur;
            FooterArea.Effect = blur;
        }
        else
        {
            TopTabsArea.Effect = null;
            MainContentArea.Effect = null;
            FooterArea.Effect = null;
        }
    }

    private void SyncSettingsPopupPosition()
    {
        if (!SettingsPopup.IsOpen) return;
        var current = SettingsPopup.HorizontalOffset;
        SettingsPopup.HorizontalOffset = current + 0.01;
        SettingsPopup.HorizontalOffset = current;
    }

    private void Window_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!_vm.IsSettingsOpen || e.OriginalSource is not DependencyObject dep)
            return;

        // Walk up ContentElements (e.g. Run inside TextBlock) to find the real Visual host
        var current = dep;
        Visual? nearestVisual = null;
        while (current is not null)
        {
            if (current is Visual v)
            {
                nearestVisual = v;
                break;
            }
            current = LogicalTreeHelper.GetParent(current);
        }

        // CRITICAL: Popup clicks tunnel through the logical parent Window first.
        // Ignore any click belonging to SettingsPopup (or its nested ComboBox dropdown), which has a different PresentationSource!
        if (nearestVisual is null || PresentationSource.FromVisual(nearestVisual) != PresentationSource.FromVisual(this))
            return;

        // Also ignore clicks on the Settings toggle button itself or dragging the HeaderBar
        if (!IsDescendantOf(nearestVisual, SettingsToggleButton) && !IsDescendantOf(nearestVisual, HeaderBar))
        {
            _vm.IsSettingsOpen = false;
        }
    }

    private static bool IsDescendantOf(DependencyObject? child, DependencyObject target)
    {
        var cur = child;
        while (cur is not null)
        {
            if (ReferenceEquals(cur, target)) return true;
            cur = VisualTreeHelper.GetParent(cur);
        }
        return false;
    }

    #region Window Geometry, Collapse, Click-Through & Edge Dock

    private void RestoreSavedGeometry()
    {
        var s = _vm.Settings;
        Width = Math.Max(MinExpandedWidth, s.WindowWidth);
        Height = s.IsCollapsed ? CollapsedOuterHeight : Math.Max(MinExpandedHeight, s.WindowHeight);

        var workArea = SystemParameters.WorkArea;
        if (!double.IsNaN(s.WindowLeft) && !double.IsNaN(s.WindowTop) &&
            IsReasonablyVisible(s.WindowLeft, s.WindowTop, Width, Height))
        {
            Left = s.WindowLeft;
            Top = s.WindowTop;
        }
        else
        {
            Left = workArea.Right - Width - 24;
            Top = workArea.Top + 48;
        }
    }

    private static bool IsReasonablyVisible(double left, double top, double width, double height)
    {
        var vl = SystemParameters.VirtualScreenLeft;
        var vt = SystemParameters.VirtualScreenTop;
        var vr = vl + SystemParameters.VirtualScreenWidth;
        var vb = vt + SystemParameters.VirtualScreenHeight;
        return left + width > vl + 40 && left < vr - 40 && top + height > vt + 30 && top < vb - 30;
    }

    private void PersistGeometryIfNormal()
    {
        if (!IsLoaded || _isEdgeHidden || _isMaximizedWindow) return;
        _vm.UpdateWindowBounds(Left, Top, Width, Height);
    }

    private void ApplyCollapsedState(bool collapsed)
    {
        if (collapsed)
        {
            if (Height >= MinExpandedHeight)
                _vm.Settings.ExpandedHeight = Height;

            MinHeight = CollapsedOuterHeight;
            MaxHeight = CollapsedOuterHeight;
            Height = CollapsedOuterHeight;
        }
        else
        {
            MaxHeight = double.PositiveInfinity;
            MinHeight = MinExpandedHeight;
            Height = Math.Max(MinExpandedHeight, _vm.Settings.ExpandedHeight);
        }
        SyncSettingsPopupPosition();
        PersistGeometryIfNormal();
    }

    private void ApplyClickThroughVisualAndNative(bool locked)
    {
        WindowNativeService.ApplyOpacityAndClickThrough(this, _vm.WindowOpacity, locked);

        if (locked)
        {
            RootCard.BorderBrush = (Brush)FindResource("AccentBrush");
            RootCard.BorderThickness = new Thickness(1.5);
            if (!_vm.IsAlwaysOnTop)
                _vm.IsAlwaysOnTop = true;
            _trayService.ShowBalloon("已锁定防误触", "鼠标点击将穿透窗口，按 Ctrl+Shift+L 或托盘菜单随时解锁。");
        }
        else
        {
            RootCard.SetResourceReference(Border.BorderBrushProperty, "GlassRimBrush");
            RootCard.BorderThickness = new Thickness(1);
            _vm.ShowFlash("已解除鼠标穿透锁定");
        }
    }

    private void OnEdgeDockSettingChanged(bool enabled)
    {
        if (enabled)
        {
            _edgeDockTimer.Start();
            CheckAndSnapToNearestEdge();
        }
        else
        {
            _edgeDockTimer.Stop();
            RevealFromEdgeDock();
            _dockedEdge = DockEdge.None;
        }
    }

    private Rect GetCurrentMonitorWorkAreaDip()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        var screen = hwnd != IntPtr.Zero
            ? WinForms.Screen.FromHandle(hwnd)
            : WinForms.Screen.PrimaryScreen;

        if (screen is null)
            return SystemParameters.WorkArea;

        var wa = screen.WorkingArea;
        var source = PresentationSource.FromVisual(this);
        if (source?.CompositionTarget is not null)
        {
            var m = source.CompositionTarget.TransformFromDevice;
            var tl = m.Transform(new Point(wa.Left, wa.Top));
            var br = m.Transform(new Point(wa.Right, wa.Bottom));
            return new Rect(tl, br);
        }
        return new Rect(wa.Left, wa.Top, wa.Width, wa.Height);
    }

    private Point GetCursorPositionDip()
    {
        var pt = WindowNativeService.GetCursorScreenPosition();
        var source = PresentationSource.FromVisual(this);
        if (source?.CompositionTarget is not null)
        {
            return source.CompositionTarget.TransformFromDevice.Transform(new Point(pt.X, pt.Y));
        }
        return new Point(pt.X, pt.Y);
    }

    private void CheckAndSnapToNearestEdge()
    {
        if (!_vm.EdgeDockEnabled || _isEdgeHidden) return;

        var wa = GetCurrentMonitorWorkAreaDip();

        if (Math.Abs(Left - wa.Left) <= EdgeDockThreshold)
        {
            Left = wa.Left;
            _dockedEdge = DockEdge.Left;
        }
        else if (Math.Abs(wa.Right - (Left + Width)) <= EdgeDockThreshold)
        {
            Left = wa.Right - Width;
            _dockedEdge = DockEdge.Right;
        }
        else if (Math.Abs(Top - wa.Top) <= EdgeDockThreshold)
        {
            Top = wa.Top;
            _dockedEdge = DockEdge.Top;
        }
        else
        {
            _dockedEdge = DockEdge.None;
        }
    }

    private void EdgeDockTimer_Tick(object? sender, EventArgs e)
    {
        if (!_vm.EdgeDockEnabled || !IsVisible || _dockedEdge == DockEdge.None || _vm.IsSettingsOpen || _isLiveDragging)
            return;

        if (Keyboard.FocusedElement is TextBox)
            return;

        var cursor = GetCursorPositionDip();
        var bounds = new Rect(Left, Top, Width, Height);
        var expandedHoverZone = Rect.Inflate(bounds, 10, 10);

        if (!_isEdgeHidden && !expandedHoverZone.Contains(cursor) && !IsActive)
        {
            HideIntoEdgeDock();
        }
        else if (_isEdgeHidden && expandedHoverZone.Contains(cursor))
        {
            RevealFromEdgeDock();
        }
    }

    private void HideIntoEdgeDock()
    {
        if (_isEdgeHidden || _dockedEdge == DockEdge.None) return;

        var wa = GetCurrentMonitorWorkAreaDip();
        _dockRestoreLeft = Left;
        _dockRestoreTop = Top;
        _isEdgeHidden = true;

        switch (_dockedEdge)
        {
            case DockEdge.Left:
                Left = wa.Left - Width + EdgePeekStrip;
                break;
            case DockEdge.Right:
                Left = wa.Right - EdgePeekStrip;
                break;
            case DockEdge.Top:
                Top = wa.Top - Height + EdgePeekStrip;
                break;
        }
    }

    private void RevealFromEdgeDock()
    {
        if (!_isEdgeHidden) return;
        _isEdgeHidden = false;
        Left = _dockRestoreLeft;
        Top = _dockRestoreTop;
    }

    #endregion

    #region Header Drag, Resize Thumbs, Zoom & Hotkeys

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (IsInsideInteractiveControl(e.OriginalSource as DependencyObject))
            return;

        if (e.ClickCount == 2)
        {
            _vm.IsCollapsed = !_vm.IsCollapsed;
            e.Handled = true;
            return;
        }

        if (e.LeftButton == MouseButtonState.Pressed)
        {
            RevealFromEdgeDock();
            DragMove();
            CheckAndSnapToNearestEdge();
            PersistGeometryIfNormal();
        }
    }

    private void Header_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        if ((Keyboard.Modifiers & ModifierKeys.Alt) == ModifierKeys.Alt)
        {
            _vm.GlassSliderValue += e.Delta > 0 ? 0.05 : -0.05;
            e.Handled = true;
        }
    }

    private void Window_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if ((Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
        {
            _vm.ZoomFactor += e.Delta > 0 ? 0.05 : -0.05;
            e.Handled = true;
            return;
        }

        // Allow smooth mouse-wheel scrolling even while sweeping the Tag Brush across long lists
        if ((_isBrushSweeping || _vm.IsTagBrushActive) && _vm.ActiveTab == AppTab.Todos)
        {
            var nextOffset = Math.Clamp(
                TodoScrollViewer.VerticalOffset - (e.Delta * 0.48),
                0,
                TodoScrollViewer.ScrollableHeight);
            TodoScrollViewer.ScrollToVerticalOffset(nextOffset);
            if (_isBrushSweeping)
            {
                SweepPaintAtPointer(e.GetPosition(OuterShell));
            }
            e.Handled = true;
        }
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_isLiveDragging && e.Key == Key.Escape)
        {
            EndPhoneStyleDrag(cancelled: true);
            e.Handled = true;
            return;
        }

        var ctrl = (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control;

        if (e.Key == Key.F11)
        {
            ToggleMaximizeWindow();
            e.Handled = true;
            return;
        }

        if (ctrl && e.Key == Key.F)
        {
            if (_vm.IsCollapsed) _vm.IsCollapsed = false;
            SearchBox.Focus();
            SearchBox.SelectAll();
            e.Handled = true;
            return;
        }

        if (ctrl && e.Key == Key.N)
        {
            if (_vm.IsCollapsed) _vm.IsCollapsed = false;
            _vm.ActiveTab = AppTab.Todos;
            NewTodoInput.Focus();
            e.Handled = true;
            return;
        }

        if (ctrl && e.Key == Key.Z && Keyboard.FocusedElement is not TextBox)
        {
            if (_vm.TryUndoLastAction())
            {
                e.Handled = true;
                return;
            }
        }

        if (e.Key == Key.Delete && Keyboard.FocusedElement is not TextBox && _vm.HasSelectedTodos)
        {
            _vm.DeleteSelectedTodos();
            e.Handled = true;
            return;
        }

        if (ctrl && (e.Key == Key.OemPlus || e.Key == Key.Add)) { _vm.ZoomFactor += 0.05; e.Handled = true; return; }
        if (ctrl && (e.Key == Key.OemMinus || e.Key == Key.Subtract)) { _vm.ZoomFactor -= 0.05; e.Handled = true; return; }
        if (ctrl && (e.Key == Key.D0 || e.Key == Key.NumPad0)) { _vm.ZoomFactor = 1.0; e.Handled = true; return; }
        if (ctrl && e.Key == Key.D1) { _vm.ActiveTab = AppTab.Todos; e.Handled = true; return; }
        if (ctrl && e.Key == Key.D2) { _vm.ActiveTab = AppTab.Clipboard; e.Handled = true; return; }
        if (ctrl && e.Key == Key.D3) { _vm.ActiveTab = AppTab.Archive; e.Handled = true; return; }

        if (e.Key == Key.Escape)
        {
            if (_vm.IsTagBrushActive)
            {
                _vm.IsTagBrushActive = false;
                e.Handled = true;
            }
            else if (_vm.IsClipSelectMode)
            {
                _vm.IsClipSelectMode = false;
                e.Handled = true;
            }
            else if (_vm.HasSelectedTodos)
            {
                _vm.ClearTodoSelection();
                e.Handled = true;
            }
            else if (_vm.IsSettingsOpen || _vm.IsAddCategoryOpen || _vm.IsAddTagOpen || _vm.IsTodoPickerOpen)
            {
                _vm.CloseAllPopovers();
                e.Handled = true;
            }
            else if (_vm.HasSearchQuery)
            {
                _vm.SearchQuery = string.Empty;
                e.Handled = true;
            }
            else if (Keyboard.FocusedElement is not TextBox)
            {
                Hide();
                e.Handled = true;
            }
        }
    }

    #endregion

    #region Todo Input, Popover Inputs & Inline Edit

    private void NewTodoInput_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            if ((Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift)
            {
                var tb = (TextBox)sender;
                var idx = tb.CaretIndex;
                tb.Text = tb.Text.Insert(idx, Environment.NewLine);
                tb.CaretIndex = idx + Environment.NewLine.Length;
                e.Handled = true;
            }
            else
            {
                _vm.AddTodoFromInput();
                e.Handled = true;
            }
        }
    }

    private void NewTodoInput_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            OpenBatchImportDialog();
            e.Handled = true;
        }
    }

    private void OpenBatchImportButton_Click(object sender, RoutedEventArgs e)
    {
        OpenBatchImportDialog();
    }

    private void OpenBatchImportDialog()
    {
        var win = new BatchImportWindow(_vm.Categories, _vm.SelectedCategoryId, _vm.NewTodoText)
        {
            Owner = this
        };
        if (win.ShowDialog() == true && win.RecognizedItems.Count > 0)
        {
            _vm.AddBatchTodos(win.RecognizedItems, win.SelectedCategoryId);
            _vm.NewTodoText = string.Empty;
        }
    }

    private void NewCategoryBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            _vm.CreateCategoryCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            _vm.CloseAllPopovers();
            e.Handled = true;
        }
    }

    private void NewTagBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            _vm.CreateCustomTagCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            _vm.CloseAllPopovers();
            e.Handled = true;
        }
    }

    private void PickerQuickTagBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            _vm.PickerAddAndApplyTagCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            _vm.CloseAllPopovers();
            e.Handled = true;
        }
    }

    private void StartEditingTodoItem(TodoItem todo)
    {
        if (todo.IsArchived || todo.IsDone) return;
        todo.IsEditing = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            var idx = _vm.VisibleActiveTodos.IndexOf(todo);
            if (idx < 0) return;
            if (ActiveTodosList.ItemContainerGenerator.ContainerFromIndex(idx) is DependencyObject container)
            {
                var tb = FindVisualChild<TextBox>(container);
                if (tb is not null)
                {
                    tb.Text = todo.IsFolded
                        ? (todo.HasCustomShortTitle ? todo.ShortTitle : todo.DisplayShortTitle)
                        : todo.Content;
                    tb.ToolTip = todo.IsFolded
                        ? "修改折叠时的简短标题（清空回车可恢复自动生成）"
                        : "修改完整待办内容（回车保存，Esc 取消）";
                    tb.Focus();
                    tb.SelectAll();
                }
            }
        });
    }

    private void TodoCard_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2 &&
            !IsInsideInteractiveControl(e.OriginalSource as DependencyObject) &&
            sender is FrameworkElement { DataContext: TodoItem todo })
        {
            _dragCandidate = null;
            todo.IsEditing = true;
            Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
            {
                if (sender is DependencyObject dep)
                {
                    var tb = FindVisualChild<TextBox>(dep);
                    if (tb is not null)
                    {
                        // Folded cards edit their custom short title; expanded cards edit full content
                        tb.Text = todo.IsFolded
                            ? (todo.HasCustomShortTitle ? todo.ShortTitle : todo.DisplayShortTitle)
                            : todo.Content;
                        tb.ToolTip = todo.IsFolded
                            ? "修改折叠时的简短标题（清空回车可恢复自动生成）"
                            : "修改完整待办内容（回车保存，Esc 取消）";
                        tb.Focus();
                        tb.SelectAll();
                    }
                }
            });
            e.Handled = true;
        }
    }

    private void InlineTodoEdit_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not TextBox tb || tb.DataContext is not TodoItem todo)
            return;

        if (e.Key == Key.Enter)
        {
            if (todo.IsFolded)
                _vm.SaveTodoShortTitle(todo, tb.Text);
            else
                _vm.SaveTodoEdit(todo, tb.Text);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            todo.IsEditing = false;
            e.Handled = true;
        }
    }

    private void InlineTodoEdit_LostFocus(object sender, RoutedEventArgs e)
    {
        if (sender is TextBox tb && tb.DataContext is TodoItem todo && todo.IsEditing)
        {
            if (todo.IsFolded)
                _vm.SaveTodoShortTitle(todo, tb.Text);
            else
                _vm.SaveTodoEdit(todo, tb.Text);
        }
    }

    #endregion

    #region Phone-App-Style Live Floating Drag & FLIP Push-Aside Physics

    private void TodoCard_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (IsInsideInteractiveControl(e.OriginalSource as DependencyObject))
        {
            _dragCandidate = null;
            _dragSourceCard = null;
            return;
        }

        if (sender is Border card && card.DataContext is TodoItem todo && !todo.IsEditing)
        {
            var mods = Keyboard.Modifiers;
            // Shift+LeftClick selects contiguous range; Ctrl+LeftClick toggles single selection
            if ((mods & ModifierKeys.Shift) == ModifierKeys.Shift)
            {
                _dragCandidate = null;
                _dragSourceCard = null;
                _vm.SelectTodoWithShift(todo, keepExisting: (mods & ModifierKeys.Control) == ModifierKeys.Control);
                e.Handled = true;
                return;
            }

            if ((mods & ModifierKeys.Control) == ModifierKeys.Control)
            {
                _dragCandidate = null;
                _dragSourceCard = null;
                _vm.SelectTodoWithCtrl(todo);
                e.Handled = true;
                return;
            }

            // Tag Brush Mode: clicking or sweeping across cards paints checked Tag(s) immediately
            if (_vm.IsTagBrushActive)
            {
                _isBrushSweeping = true;
                _brushPaintedTodoIds.Clear();
                _brushPaintedCount = 0;
                PaintTodoWithBrush(todo);
                CaptureMouse();
                e.Handled = true;
                return;
            }

            if (e.ClickCount >= 2)
            {
                _dragCandidate = null;
                _dragSourceCard = null;
                return;
            }

            _dragStartPoint = e.GetPosition(OuterShell);
            _dragGrabOffset = e.GetPosition(card);
            _dragCandidate = todo;
            _dragSourceCard = card;
        }
    }

    private void SweepPaintAtPointer(Point ptInOverlay)
    {
        try
        {
            var ptInList = OuterShell.TranslatePoint(ptInOverlay, ActiveTodosList);
            var hit = ActiveTodosList.InputHitTest(ptInList) as DependencyObject;
            var current = hit;
            while (current is not null)
            {
                if (current is FrameworkElement { DataContext: TodoItem sweptTodo })
                {
                    PaintTodoWithBrush(sweptTodo);
                    break;
                }
                current = VisualTreeHelper.GetParent(current);
            }
        }
        catch { }
    }

    private void PaintTodoWithBrush(TodoItem todo)
    {
        if (!_brushPaintedTodoIds.Add(todo.Id))
            return;

        var changed = _vm.IsTagBrushEraseMode
            ? _vm.RemoveBrushFromTodo(todo)
            : _vm.ApplyBrushToTodo(todo);

        if (changed > 0)
        {
            _brushPaintedCount++;
        }
    }

    private void FinishBrushSweep()
    {
        if (!_isBrushSweeping) return;
        _isBrushSweeping = false;
        if (IsMouseCaptured)
            ReleaseMouseCapture();

        if (_brushPaintedCount > 0)
        {
            var msg = _vm.IsTagBrushEraseMode
                ? $"刷子已从 {_brushPaintedCount} 条待办去除 Tag"
                : $"刷子已为 {_brushPaintedCount} 条待办标上 Tag";
            _vm.ShowFlash(msg);
        }
        _brushPaintedTodoIds.Clear();
        _brushPaintedCount = 0;
    }

    private void ExpandedTagChip_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: TagBadge badge } fe)
            return;

        var current = VisualTreeHelper.GetParent(fe);
        while (current is not null)
        {
            if (current is FrameworkElement { DataContext: TodoItem todo })
            {
                _vm.RemoveTagFromTodo(todo, badge.Name);
                e.Handled = true;
                return;
            }
            current = VisualTreeHelper.GetParent(current);
        }
    }

    private void Window_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            if (_isBrushSweeping)
                FinishBrushSweep();
            if (_isLiveDragging)
                EndPhoneStyleDrag(cancelled: false);
            _dragCandidate = null;
            _dragSourceCard = null;
            return;
        }

        var ptInOverlay = e.GetPosition(OuterShell);

        if (_isBrushSweeping)
        {
            SweepPaintAtPointer(ptInOverlay);
            return;
        }

        if (!_isLiveDragging)
        {
            if (_dragCandidate is null || _dragSourceCard is null)
                return;

            if (Math.Abs(ptInOverlay.X - _dragStartPoint.X) > 5 ||
                Math.Abs(ptInOverlay.Y - _dragStartPoint.Y) > 5)
            {
                StartPhoneStyleDrag(_dragCandidate, _dragSourceCard, ptInOverlay);
            }
            return;
        }

        _lastDragPointerPos = ptInOverlay;
        UpdateFloatingGhostPosition(ptInOverlay);
        UpdateCategoryDropHover(ptInOverlay);

        if (_hoveredDropCategory is null)
        {
            EvaluateLiveFlipDisplacement(ptInOverlay);
        }
    }

    private void Window_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        _dragCandidate = null;
        _dragSourceCard = null;
        if (_isBrushSweeping)
        {
            FinishBrushSweep();
            e.Handled = true;
            return;
        }
        if (_isLiveDragging)
        {
            EndPhoneStyleDrag(cancelled: false);
            e.Handled = true;
        }
    }

    private void Window_LostMouseCapture(object sender, MouseEventArgs e)
    {
        if (_isBrushSweeping)
            FinishBrushSweep();
        if (_isLiveDragging)
        {
            EndPhoneStyleDrag(cancelled: false);
        }
    }

    private void StartPhoneStyleDrag(TodoItem todo, Border sourceCard, Point ptInOverlay)
    {
        _draggingTodo = todo;
        _isLiveDragging = true;
        _orderChangedDuringDrag = false;
        _hoveredDropCategory = null;
        _lastDragPointerPos = ptInOverlay;

        // Capture a crisp, DPI-aware bitmap snapshot BEFORE dimming the underlying slot
        var zoom = _vm.ZoomFactor;
        var cardW = Math.Max(40, sourceCard.ActualWidth);
        var cardH = Math.Max(28, sourceCard.ActualHeight);
        _floatingCardHeight = cardH * zoom;

        var dpi = VisualTreeHelper.GetDpi(sourceCard);
        var pxW = Math.Max(1, (int)Math.Ceiling(cardW * dpi.DpiScaleX));
        var pxH = Math.Max(1, (int)Math.Ceiling(cardH * dpi.DpiScaleY));
        var rtb = new RenderTargetBitmap(pxW, pxH, dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);

        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            var vb = new VisualBrush(sourceCard) { Stretch = Stretch.None };
            dc.DrawRectangle(vb, null, new Rect(0, 0, cardW, cardH));
        }
        rtb.Render(dv);
        rtb.Freeze();

        _floatingGhostScale = new ScaleTransform(1.0, 1.0);
        _floatingGhost = new Border
        {
            Width = cardW * zoom,
            Height = cardH * zoom,
            CornerRadius = sourceCard.CornerRadius,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = _floatingGhostScale,
            Opacity = 0.96,
            Child = new Image
            {
                Source = rtb,
                Stretch = Stretch.Fill,
                SnapsToDevicePixels = true
            },
            Effect = new DropShadowEffect
            {
                Color = Colors.Black,
                BlurRadius = 22,
                ShadowDepth = 8,
                Opacity = 0.30
            }
        };

        // Adjust grab offset for current UI zoom scale
        _dragGrabOffset = new Point(_dragGrabOffset.X * zoom, _dragGrabOffset.Y * zoom);

        DragOverlayCanvas.Children.Clear();
        DragOverlayCanvas.Children.Add(_floatingGhost);
        UpdateFloatingGhostPosition(ptInOverlay);

        // Smooth iOS "pop lift" spring-like scale up
        AnimateGhostScale(1.035);

        _vm.BeginLiveDrag();
        todo.IsDragging = true;

        CaptureMouse();
        _dragAutoScrollTimer.Start();
    }

    private void UpdateFloatingGhostPosition(Point ptInOverlay)
    {
        if (_floatingGhost is null) return;
        Canvas.SetLeft(_floatingGhost, ptInOverlay.X - _dragGrabOffset.X);
        Canvas.SetTop(_floatingGhost, ptInOverlay.Y - _dragGrabOffset.Y);
    }

    private void AnimateGhostScale(double targetScale)
    {
        if (_floatingGhostScale is null) return;
        var anim = new DoubleAnimation(targetScale, TimeSpan.FromMilliseconds(140))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        _floatingGhostScale.BeginAnimation(ScaleTransform.ScaleXProperty, anim);
        _floatingGhostScale.BeginAnimation(ScaleTransform.ScaleYProperty, anim);
    }

    private void UpdateCategoryDropHover(Point ptInOverlay)
    {
        CategoryItem? found = null;
        var count = CategoryItemsControl.Items.Count;

        for (var i = 0; i < count; i++)
        {
            if (CategoryItemsControl.ItemContainerGenerator.ContainerFromIndex(i) is not FrameworkElement container)
                continue;
            if (CategoryItemsControl.Items[i] is not CategoryItem cat)
                continue;

            try
            {
                var topLeft = container.TranslatePoint(new Point(0, 0), OuterShell);
                var rect = new Rect(topLeft, new Size(container.ActualWidth * _vm.ZoomFactor, container.ActualHeight * _vm.ZoomFactor));
                rect.Inflate(3, 3);
                if (rect.Contains(ptInOverlay))
                {
                    found = cat;
                    break;
                }
            }
            catch { }
        }

        if (!ReferenceEquals(found, _hoveredDropCategory))
        {
            if (_hoveredDropCategory is not null)
                _hoveredDropCategory.IsDropHovered = false;

            _hoveredDropCategory = found;

            if (_hoveredDropCategory is not null)
            {
                _hoveredDropCategory.IsDropHovered = true;
                AnimateGhostScale(0.86); // Shrink slightly like dropping into an iOS folder
            }
            else
            {
                AnimateGhostScale(1.035);
            }
        }
    }

    private void EvaluateLiveFlipDisplacement(Point ptInOverlay)
    {
        if (_draggingTodo is null || _vm.VisibleActiveTodos.Count < 2)
            return;

        var currentIndex = _vm.VisibleActiveTodos.IndexOf(_draggingTodo);
        if (currentIndex < 0) return;

        // Ghost vertical center mapped into ActiveTodosList coordinate space
        var ghostCenterInOverlay = new Point(
            ptInOverlay.X,
            ptInOverlay.Y - _dragGrabOffset.Y + _floatingCardHeight / 2.0);
        Point ghostCenterInList;
        try
        {
            ghostCenterInList = OuterShell.TranslatePoint(ghostCenterInOverlay, ActiveTodosList);
        }
        catch
        {
            return;
        }

        var targetIndex = currentIndex;
        var itemCount = _vm.VisibleActiveTodos.Count;

        for (var i = 0; i < itemCount; i++)
        {
            if (i == currentIndex) continue;
            if (ActiveTodosList.ItemContainerGenerator.ContainerFromIndex(i) is not FrameworkElement cp)
                continue;

            var layoutTop = GetContainerLayoutTop(cp);
            var h = cp.ActualHeight;
            if (h <= 0) continue;

            if (i > currentIndex && ghostCenterInList.Y > layoutTop + h * 0.42)
            {
                targetIndex = i;
            }
            else if (i < currentIndex && ghostCenterInList.Y < layoutTop + h * 0.58)
            {
                targetIndex = i;
                break;
            }
        }

        if (targetIndex == currentIndex)
            return;

        // 1. FIRST: Snapshot visual Y (including any in-flight TranslateTransform) for smooth chained animations
        var beforeVisualTops = new Dictionary<TodoItem, double>(itemCount);
        for (var i = 0; i < itemCount; i++)
        {
            var item = _vm.VisibleActiveTodos[i];
            if (ActiveTodosList.ItemContainerGenerator.ContainerFromIndex(i) is FrameworkElement cp)
            {
                var currentOffset = (cp.RenderTransform as TranslateTransform)?.Y ?? 0;
                beforeVisualTops[item] = GetContainerLayoutTop(cp) + currentOffset;
            }
        }

        // 2. MOVE item in-place so existing containers stay alive
        if (!_vm.LiveMoveActiveTodo(currentIndex, targetIndex))
            return;

        _orderChangedDuringDrag = true;

        // 3. LAST: Force WPF layout calculation at new slots
        ActiveTodosList.UpdateLayout();

        // 4. INVERT & PLAY: Slide every displaced card smoothly from its old visual position to its new slot
        for (var i = 0; i < _vm.VisibleActiveTodos.Count; i++)
        {
            var item = _vm.VisibleActiveTodos[i];
            if (ReferenceEquals(item, _draggingTodo)) continue;
            if (!beforeVisualTops.TryGetValue(item, out var oldVisualTop)) continue;
            if (ActiveTodosList.ItemContainerGenerator.ContainerFromIndex(i) is not FrameworkElement cp)
                continue;

            var newLayoutTop = GetContainerLayoutTop(cp);
            var deltaY = oldVisualTop - newLayoutTop;
            if (Math.Abs(deltaY) < 0.8) continue;

            if (cp.RenderTransform is not TranslateTransform tt)
            {
                tt = new TranslateTransform();
                cp.RenderTransform = tt;
            }

            var slideAnim = new DoubleAnimation(deltaY, 0, TimeSpan.FromMilliseconds(195))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            tt.BeginAnimation(TranslateTransform.YProperty, slideAnim);
        }
    }

    private double GetContainerLayoutTop(FrameworkElement container)
    {
        // TranslatePoint includes RenderTransform; subtract TranslateTransform.Y to get pure layout slot Y
        var pt = container.TranslatePoint(new Point(0, 0), ActiveTodosList);
        var currentOffset = (container.RenderTransform as TranslateTransform)?.Y ?? 0;
        return pt.Y - currentOffset;
    }

    private void DragAutoScrollTimer_Tick(object? sender, EventArgs e)
    {
        if (!_isLiveDragging || _hoveredDropCategory is not null)
            return;

        try
        {
            var ptInScroll = OuterShell.TranslatePoint(_lastDragPointerPos, TodoScrollViewer);
            const double edgeZone = 34;

            if (ptInScroll.Y > 0 && ptInScroll.Y < edgeZone && TodoScrollViewer.VerticalOffset > 0)
            {
                TodoScrollViewer.ScrollToVerticalOffset(Math.Max(0, TodoScrollViewer.VerticalOffset - 7));
                EvaluateLiveFlipDisplacement(_lastDragPointerPos);
            }
            else if (ptInScroll.Y > TodoScrollViewer.ActualHeight - edgeZone &&
                     ptInScroll.Y < TodoScrollViewer.ActualHeight + 20 &&
                     TodoScrollViewer.VerticalOffset < TodoScrollViewer.ScrollableHeight)
            {
                TodoScrollViewer.ScrollToVerticalOffset(Math.Min(TodoScrollViewer.ScrollableHeight, TodoScrollViewer.VerticalOffset + 7));
                EvaluateLiveFlipDisplacement(_lastDragPointerPos);
            }
        }
        catch { }
    }

    private void EndPhoneStyleDrag(bool cancelled)
    {
        _dragAutoScrollTimer.Stop();
        _isLiveDragging = false;

        if (IsMouseCaptured)
            ReleaseMouseCapture();

        DragOverlayCanvas.Children.Clear();
        _floatingGhost = null;
        _floatingGhostScale = null;

        var droppedTodo = _draggingTodo;
        _draggingTodo = null;

        var targetCategory = _hoveredDropCategory;
        if (_hoveredDropCategory is not null)
        {
            _hoveredDropCategory.IsDropHovered = false;
            _hoveredDropCategory = null;
        }

        if (droppedTodo is not null)
        {
            droppedTodo.IsDragging = false;
        }

        if (cancelled)
        {
            _vm.CancelLiveDragOrder();
        }
        else if (targetCategory is not null && droppedTodo is not null)
        {
            if (_orderChangedDuringDrag)
                _vm.CancelLiveDragOrder();
            _vm.AssignTodoCategory(droppedTodo, targetCategory.Id);
        }
        else if (_orderChangedDuringDrag)
        {
            _vm.CommitLiveDragOrder();
        }

        _orderChangedDuringDrag = false;
    }

    #endregion

    #region Clipboard Card, Image Lightbox & External Drop

    private void ClipCard_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (IsInsideInteractiveControl(e.OriginalSource as DependencyObject))
            return;

        if (sender is FrameworkElement { DataContext: ClipItem clip })
        {
            var mods = Keyboard.Modifiers;
            if ((mods & ModifierKeys.Shift) == ModifierKeys.Shift)
            {
                _vm.IsClipSelectMode = true;
                _vm.SelectClipWithShift(clip, keepExisting: (mods & ModifierKeys.Control) == ModifierKeys.Control);
            }
            else if ((mods & ModifierKeys.Control) == ModifierKeys.Control)
            {
                _vm.IsClipSelectMode = true;
                _vm.ToggleClipSelected(clip);
            }
            else if (_vm.IsClipSelectMode)
            {
                _vm.ToggleClipSelected(clip);
            }
            else
            {
                _vm.CopyClip(clip);
            }
        }
    }

    private void ClipImage_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ClipItem clip })
        {
            OpenImagePreview(clip);
            e.Handled = true;
        }
    }

    private void OpenImagePreview(ClipItem clip)
    {
        if (!clip.IsImage) return;
        var path = _vm.Database.GetFullMediaPath(clip.ImagePath);
        if (!File.Exists(path)) return;

        var win = new ImagePreviewWindow(
            path,
            clip.HasTitle ? clip.Title : clip.PreviewText,
            () => _vm.CopyClip(clip));
        win.Owner = this;
        win.Show();
    }

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop) ||
            e.Data.GetDataPresent(DataFormats.UnicodeText) ||
            e.Data.GetDataPresent(DataFormats.Text))
        {
            e.Effects = DragDropEffects.Copy;
            e.Handled = true;
        }
    }

    private void Window_Drop(object sender, DragEventArgs e)
    {
        string[]? files = null;
        string? text = null;

        if (e.Data.GetDataPresent(DataFormats.FileDrop))
            files = e.Data.GetData(DataFormats.FileDrop) as string[];
        else if (e.Data.GetDataPresent(DataFormats.UnicodeText))
            text = e.Data.GetData(DataFormats.UnicodeText) as string;
        else if (e.Data.GetDataPresent(DataFormats.Text))
            text = e.Data.GetData(DataFormats.Text) as string;

        if (files is not null || !string.IsNullOrWhiteSpace(text))
        {
            _vm.HandleExternalDrop(text, files);
            e.Handled = true;
        }
    }

    #endregion

    #region Tray, Show/Hide & Shutdown

    private void MaximizeButton_Click(object sender, RoutedEventArgs e)
    {
        ToggleMaximizeWindow();
    }

    private void ResizeGrip_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _isMaximizedWindow || _vm.IsCollapsed)
            return;

        e.Handled = true;
        WindowNativeService.BeginResizeBottomRight(this);
    }

    private void ToggleMaximizeWindow()
    {
        RevealFromEdgeDock();

        if (!_isMaximizedWindow)
        {
            if (_vm.IsCollapsed)
                _vm.IsCollapsed = false;

            _preMaximizeBounds = new Rect(Left, Top, Width, Height);
            _isMaximizedWindow = true;

            var wa = GetCurrentMonitorWorkAreaDip();
            WindowNativeService.SetDwmThemeAndCorners(this, _themeService.IsCurrentlyDark, rounded: false);
            RootCard.CornerRadius = new CornerRadius(0);
            AmbientGlassLayer.CornerRadius = new CornerRadius(0);
            TopSheenLayer.CornerRadius = new CornerRadius(0);

            Left = wa.Left;
            Top = wa.Top;
            Width = wa.Width;
            Height = wa.Height;

            MaximizeIcon.Visibility = Visibility.Collapsed;
            RestoreWindowIcon.Visibility = Visibility.Visible;
            MaximizeButton.ToolTip = "还原窗口大小（也可按 F11）";
        }
        else
        {
            _isMaximizedWindow = false;
            WindowNativeService.SetDwmThemeAndCorners(this, _themeService.IsCurrentlyDark, rounded: true);
            RootCard.CornerRadius = new CornerRadius(16);
            AmbientGlassLayer.CornerRadius = new CornerRadius(15);
            TopSheenLayer.CornerRadius = new CornerRadius(15, 15, 0, 0);

            if (_preMaximizeBounds.Width >= MinExpandedWidth && _preMaximizeBounds.Height >= MinExpandedHeight)
            {
                Left = _preMaximizeBounds.Left;
                Top = _preMaximizeBounds.Top;
                Width = _preMaximizeBounds.Width;
                Height = _preMaximizeBounds.Height;
            }

            MaximizeIcon.Visibility = Visibility.Visible;
            RestoreWindowIcon.Visibility = Visibility.Collapsed;
            MaximizeButton.ToolTip = "放大窗口 / 还原（也可按 F11）";
            PersistGeometryIfNormal();
        }
    }

    private void HideToTrayButton_Click(object sender, RoutedEventArgs e)
    {
        _vm.CloseAllPopovers();
        _vm.FlushSettings();
        Hide();
    }

    private void PopoverBackdrop_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _vm.CloseAllPopovers();
    }

    private void SettingsPopup_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            _vm.IsSettingsOpen = false;
            e.Handled = true;
        }
    }

    private void ToggleShowHideFromHotkey()
    {
        if (IsVisible && IsActive && !_isEdgeHidden)
        {
            _vm.CloseAllPopovers();
            Hide();
        }
        else
        {
            ShowAndFocus();
        }
    }

    private void ToggleShowHideFromTray()
    {
        if (_vm.IsClickThroughLocked)
        {
            _vm.IsClickThroughLocked = false;
            ShowAndFocus();
            return;
        }

        if (IsVisible && !_isEdgeHidden)
        {
            _vm.CloseAllPopovers();
            Hide();
        }
        else
        {
            ShowAndFocus();
        }
    }

    public void ShowAndFocus()
    {
        RevealFromEdgeDock();
        ShowInTaskbar = true;
        WindowNativeService.ForceBringToFront(this);
        Topmost = _vm.IsAlwaysOnTop;
    }

    private void SyncTrayMenu()
    {
        _trayService.UpdateState(
            _vm.IsAlwaysOnTop,
            _vm.IsClickThroughLocked,
            _vm.ClipboardListenEnabled,
            _vm.ThemeMode);
    }

    private void MainWindow_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (!_isExplicitExit)
        {
            e.Cancel = true;
            _vm.FlushSettings();
            Hide();
            return;
        }

        _edgeDockTimer.Stop();
        _dragAutoScrollTimer.Stop();
        _vm.FlushAllOnExit();
        _hotkeyService.Dispose();
        _trayService.Dispose();
        _hwndSource?.RemoveHook(WndProc);
    }

    private void ExitApplication()
    {
        _isExplicitExit = true;
        Close();
        Application.Current.Shutdown();
    }

    #endregion

    #region Visual Tree Helpers

    private static bool IsInsideInteractiveControl(DependencyObject? source)
    {
        var current = source;
        while (current is not null)
        {
            if (current is ButtonBase or TextBox or Slider or ComboBox or Thumb or ScrollBar)
                return true;
            current = VisualTreeHelper.GetParent(current);
        }
        return false;
    }

    private static T? FindVisualChild<T>(DependencyObject parent) where T : DependencyObject
    {
        var count = VisualTreeHelper.GetChildrenCount(parent);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match)
                return match;
            var nested = FindVisualChild<T>(child);
            if (nested is not null)
                return nested;
        }
        return null;
    }

    #endregion
}
