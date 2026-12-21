using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows.Input;
using System.Windows.Threading;
using QuickPin.Data;
using QuickPin.Helpers;
using QuickPin.Models;
using QuickPin.Services;

namespace QuickPin.ViewModels;

public sealed class TodoTagOption : ObservableObject
{
    private bool _isApplied;
    public required string Name { get; init; }
    public required string ColorHex { get; init; }

    public bool IsApplied
    {
        get => _isApplied;
        set => SetProperty(ref _isApplied, value);
    }
}

public sealed class MainViewModel : ObservableObject, IDisposable
{
    private readonly DatabaseService _db;
    private readonly UndoService _undoService;
    private readonly ThemeService? _themeService;
    private readonly ClipboardMonitorService? _clipboardService;
    private readonly DispatcherTimer? _settingsSaveTimer;
    private readonly DispatcherTimer? _flashTimer;

    private readonly List<TodoItem> _allTodos = new();
    private readonly List<ClipItem> _allClips = new();
    private readonly List<CategoryItem> _allCategories = new();
    private readonly List<TagItem> _allTags = new();

    private List<(long Id, bool IsPinned, double SortOrder)>? _dragBackupSnapshot;
    private readonly Stack<(string Label, Action UndoAction)> _ctrlZHistory = new();
    private long? _lastSelectedTodoId;
    private long? _lastSelectedClipId;

    private AppTab _activeTab;
    private TodoFilter _todoFilter = TodoFilter.All;
    private ClipFilter _clipFilter = ClipFilter.All;
    private ArchiveFilter _archiveFilter = ArchiveFilter.All;
    private long? _selectedCategoryId; // null = "全部" (default)
    private string _newTodoText = string.Empty;
    private string _searchQuery = string.Empty;
    private bool _isSettingsOpen;
    private bool _isAddCategoryOpen;
    private string _newCategoryName = string.Empty;
    private string _newCategoryColorHex = "#007AFF";
    private bool _isAddTagOpen;
    private string _newTagName = string.Empty;
    private string _newTagColorHex = "#007AFF";
    private TodoItem? _pickerTargetTodo;
    private string _pickerQuickTagName = string.Empty;
    private bool _isTagBrushActive;
    private bool _isTagBrushEraseMode;
    private bool _isClipSelectMode;
    private bool _isClickThroughLocked;
    private bool _isAlwaysOnTop = true;
    private bool _isCollapsed;
    private bool _edgeDockEnabled;
    private bool _clipboardListenEnabled = true;
    private bool _showCompletedExpanded = true;
    private bool _globalCompactTodos;
    private bool _launchAtStartup;
    private double _windowOpacity = 0.96;
    private bool _isBlurEnabled = true;
    private double _blurStrength = 0.72;
    private double _zoomFactor = 1.0;
    private ThemeMode _themeMode = ThemeMode.System;
    private string _globalHotkey = "Alt+Space";
    private string _saveStatusText = "已自动保存";
    private string _flashMessage = string.Empty;
    private bool _hotkeyConflictWarning;

    public static string[] AppleColorPalette { get; } =
    [
        "#007AFF", // Apple Blue
        "#34C759", // Apple Green
        "#FF9500", // Apple Orange
        "#FF3B30", // Apple Red
        "#AF52DE", // Apple Purple
        "#32ADE6", // Apple Cyan
        "#FF2D55", // Apple Pink
        "#8E8E93"  // Apple Gray
    ];

    public AppSettings Settings { get; }
    public DatabaseService Database => _db;
    public UndoService UndoService => _undoService;

    public ObservableCollection<CategoryItem> Categories { get; } = new();
    public ObservableCollection<TagItem> TagLibrary { get; } = new();
    public ObservableCollection<TodoTagOption> PickerTagOptions { get; } = new();

    public ObservableCollection<TodoItem> VisibleActiveTodos { get; } = new();
    public ObservableCollection<TodoItem> VisibleCompletedTodos { get; } = new();
    public ObservableCollection<ClipItem> VisibleClips { get; } = new();
    public ObservableCollection<TodoItem> VisibleArchivedTodos { get; } = new();
    public ObservableCollection<ClipItem> VisibleArchivedClips { get; } = new();

    public string[] AvailableHotkeys => HotkeyService.AvailablePresets;
    public string[] PresetColors => AppleColorPalette;

    public event Action<bool>? AlwaysOnTopChanged;
    public event Action<bool>? ClickThroughChanged;
    public event Action<bool>? CollapsedChanged;
    public event Action<bool>? EdgeDockChanged;
    public event Action<string>? GlobalHotkeyChanged;
    public event Action<ClipItem>? PreviewImageRequested;
    public event Action<TodoItem>? EditTodoRequested;
    public event Action<bool>? SettingsOpenChanged;
    public event Action? StateChangedForTray;

    public MainViewModel(
        DatabaseService db,
        UndoService undoService,
        ThemeService? themeService = null,
        ClipboardMonitorService? clipboardService = null,
        bool enableTimers = true)
    {
        _db = db;
        _undoService = undoService;
        _themeService = themeService;
        _clipboardService = clipboardService;

        MediaThumbnailConverter.MediaRootDirectory = _db.MediaDirectory;

        Settings = _db.LoadSettings();
        _activeTab = Settings.ActiveTab;
        _isAlwaysOnTop = Settings.IsAlwaysOnTop;
        _isCollapsed = Settings.IsCollapsed;
        _edgeDockEnabled = Settings.EdgeDockEnabled;
        _windowOpacity = Settings.Opacity;
        _isBlurEnabled = Settings.IsBlurEnabled;
        _blurStrength = Settings.BlurStrength;
        _zoomFactor = Settings.ZoomFactor;
        _themeMode = Settings.ThemeMode;
        _clipboardListenEnabled = Settings.ClipboardListenEnabled;
        _showCompletedExpanded = Settings.ShowCompletedExpanded;
        _globalCompactTodos = Settings.GlobalCompactTodos;
        _globalHotkey = Settings.GlobalHotkey;
        _launchAtStartup = Settings.LaunchAtStartup;

        if (_clipboardService is not null)
        {
            _clipboardService.IsEnabled = _clipboardListenEnabled;
            _clipboardService.ClipCaptured += HandleCapturedClip;
        }

        _undoService.StateChanged += OnUndoStateChanged;

        if (enableTimers)
        {
            _settingsSaveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            _settingsSaveTimer.Tick += (_, _) =>
            {
                _settingsSaveTimer.Stop();
                FlushSettings();
            };

            _flashTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(2000) };
            _flashTimer.Tick += (_, _) =>
            {
                _flashTimer.Stop();
                FlashMessage = string.Empty;
            };
        }

        InitializeCommands();
        LoadInitialData();
    }

    #region Bindable Properties

    public AppTab ActiveTab
    {
        get => _activeTab;
        set
        {
            if (SetProperty(ref _activeTab, value))
            {
                Settings.ActiveTab = value;
                ScheduleSettingsSave();
                OnPropertyChanged(nameof(SearchPlaceholder));
                OnPropertyChanged(nameof(IsTodoEmpty));
                OnPropertyChanged(nameof(IsClipEmpty));
                OnPropertyChanged(nameof(IsArchiveEmpty));
            }
        }
    }

    public long? SelectedCategoryId
    {
        get => _selectedCategoryId;
        set
        {
            if (SetProperty(ref _selectedCategoryId, value))
            {
                foreach (var c in _allCategories)
                    c.IsSelected = value.HasValue && c.Id == value.Value;

                OnPropertyChanged(nameof(IsAllCategorySelected));
                OnPropertyChanged(nameof(SelectedCategoryName));
                OnPropertyChanged(nameof(NewTodoPlaceholder));
                RefreshTodoViews();
            }
        }
    }

    public bool IsAllCategorySelected => !_selectedCategoryId.HasValue;

    public string SelectedCategoryName =>
        _selectedCategoryId.HasValue
            ? _allCategories.FirstOrDefault(c => c.Id == _selectedCategoryId.Value)?.Name ?? "全部"
            : "全部";

    public string NewTodoPlaceholder =>
        _selectedCategoryId.HasValue
            ? $"添加到「{SelectedCategoryName}」… 双击打开大框导入"
            : "新增待办… 双击打开大框一键导入";

    public TodoFilter TodoFilter
    {
        get => _todoFilter;
        set
        {
            if (SetProperty(ref _todoFilter, value))
                RefreshTodoViews();
        }
    }

    public ClipFilter ClipFilter
    {
        get => _clipFilter;
        set
        {
            if (SetProperty(ref _clipFilter, value))
                RefreshClipViews();
        }
    }

    public ArchiveFilter ArchiveFilter
    {
        get => _archiveFilter;
        set
        {
            if (SetProperty(ref _archiveFilter, value))
                RefreshArchiveViews();
        }
    }

    public string NewTodoText
    {
        get => _newTodoText;
        set => SetProperty(ref _newTodoText, value);
    }

    public string SearchQuery
    {
        get => _searchQuery;
        set
        {
            if (SetProperty(ref _searchQuery, value))
            {
                OnPropertyChanged(nameof(HasSearchQuery));
                RefreshAllViews();
            }
        }
    }

    public bool HasSearchQuery => !string.IsNullOrWhiteSpace(_searchQuery);

    public bool HasCheckedTags => _allTags.Any(t => t.IsChecked);

    public int CheckedTagCount => _allTags.Count(t => t.IsChecked);

    public bool HasAnyTags => _allTags.Count > 0;

    public bool IsTagBrushActive
    {
        get => _isTagBrushActive;
        set
        {
            if (SetProperty(ref _isTagBrushActive, value))
            {
                OnPropertyChanged(nameof(BrushHintText));
                OnPropertyChanged(nameof(BrushReadyToPaint));
                if (value)
                {
                    PickerTargetTodo = null;
                    IsSettingsOpen = false;
                    IsAddCategoryOpen = false;
                    IsAddTagOpen = false;
                    if (!HasCheckedTags && _allTags.Count == 1)
                    {
                        _allTags[0].IsChecked = true;
                        OnPropertyChanged(nameof(HasCheckedTags));
                        OnPropertyChanged(nameof(CheckedTagCount));
                        OnPropertyChanged(nameof(BrushHintText));
                        OnPropertyChanged(nameof(BrushReadyToPaint));
                    }
                    ShowFlash(HasCheckedTags ? "刷子模式已开启：划过待办快速打标" : "请先勾选要刷上的 Tag");
                }
                else
                {
                    IsTagBrushEraseMode = false;
                }
            }
        }
    }

    public bool IsTagBrushEraseMode
    {
        get => _isTagBrushEraseMode;
        set
        {
            if (SetProperty(ref _isTagBrushEraseMode, value))
            {
                OnPropertyChanged(nameof(BrushHintText));
                OnPropertyChanged(nameof(BrushDeleteButtonLabel));
                if (value && _isTagBrushActive)
                {
                    ShowFlash(HasCheckedTags ? "已切换为删除刷：点一下或划过待办去除 Tag" : "请先勾选要删除的 Tag");
                }
            }
        }
    }

    public string BrushDeleteButtonLabel => _isTagBrushEraseMode ? "切回刷上" : "删除";

    public bool BrushReadyToPaint => _isTagBrushActive && HasCheckedTags;

    public string BrushHintText
    {
        get
        {
            var names = _allTags.Where(t => t.IsChecked).Select(t => $"#{t.Name}").ToList();
            if (_isTagBrushEraseMode)
            {
                return names.Count == 0
                    ? "删除模式：请先勾选上方要去除的 Tag"
                    : $"删除模式：点击或划过待办一键去除 {string.Join(" ", names)}";
            }
            return names.Count == 0
                ? "请先勾选上方 Tag，再按住左键划过待办批量打标"
                : $"刷子模式：划过待办快速标上 {string.Join(" ", names)}（Esc 退出）";
        }
    }

    public bool IsSettingsOpen
    {
        get => _isSettingsOpen;
        set
        {
            if (SetProperty(ref _isSettingsOpen, value))
            {
                if (value)
                {
                    IsAddCategoryOpen = false;
                    IsAddTagOpen = false;
                    PickerTargetTodo = null;
                }
                SettingsOpenChanged?.Invoke(value);
            }
        }
    }

    public bool IsAddCategoryOpen
    {
        get => _isAddCategoryOpen;
        set
        {
            if (SetProperty(ref _isAddCategoryOpen, value) && value)
            {
                IsAddTagOpen = false;
                IsSettingsOpen = false;
                PickerTargetTodo = null;
            }
        }
    }

    public string NewCategoryName
    {
        get => _newCategoryName;
        set => SetProperty(ref _newCategoryName, value);
    }

    public string NewCategoryColorHex
    {
        get => _newCategoryColorHex;
        set => SetProperty(ref _newCategoryColorHex, value);
    }

    public bool IsAddTagOpen
    {
        get => _isAddTagOpen;
        set
        {
            if (SetProperty(ref _isAddTagOpen, value) && value)
            {
                IsAddCategoryOpen = false;
                IsSettingsOpen = false;
                PickerTargetTodo = null;
            }
        }
    }

    public string NewTagName
    {
        get => _newTagName;
        set => SetProperty(ref _newTagName, value);
    }

    public string NewTagColorHex
    {
        get => _newTagColorHex;
        set => SetProperty(ref _newTagColorHex, value);
    }

    public TodoItem? PickerTargetTodo
    {
        get => _pickerTargetTodo;
        set
        {
            if (SetProperty(ref _pickerTargetTodo, value))
            {
                OnPropertyChanged(nameof(IsTodoPickerOpen));
                OnPropertyChanged(nameof(PickerTodoHasNoCategory));
                if (value is not null)
                {
                    IsSettingsOpen = false;
                    IsAddCategoryOpen = false;
                    IsAddTagOpen = false;
                    RebuildPickerTagOptions();
                }
            }
        }
    }

    public bool IsTodoPickerOpen => _pickerTargetTodo is not null;

    public bool PickerTodoHasNoCategory => _pickerTargetTodo is not null && !_pickerTargetTodo.CategoryId.HasValue;

    public string PickerQuickTagName
    {
        get => _pickerQuickTagName;
        set => SetProperty(ref _pickerQuickTagName, value);
    }

    public bool GlobalCompactTodos
    {
        get => _globalCompactTodos;
        set
        {
            if (SetProperty(ref _globalCompactTodos, value))
            {
                Settings.GlobalCompactTodos = value;
                ScheduleSettingsSave();
                OnPropertyChanged(nameof(GlobalCompactLabel));
            }
        }
    }

    public string GlobalCompactLabel => _globalCompactTodos ? "展开全部" : "单行折叠";

    public bool IsAlwaysOnTop
    {
        get => _isAlwaysOnTop;
        set
        {
            if (SetProperty(ref _isAlwaysOnTop, value))
            {
                Settings.IsAlwaysOnTop = value;
                ScheduleSettingsSave();
                AlwaysOnTopChanged?.Invoke(value);
                StateChangedForTray?.Invoke();
            }
        }
    }

    public bool IsClickThroughLocked
    {
        get => _isClickThroughLocked;
        set
        {
            if (SetProperty(ref _isClickThroughLocked, value))
            {
                ClickThroughChanged?.Invoke(value);
                StateChangedForTray?.Invoke();
                if (value)
                {
                    CloseAllPopovers();
                }
            }
        }
    }

    public bool IsCollapsed
    {
        get => _isCollapsed;
        set
        {
            if (SetProperty(ref _isCollapsed, value))
            {
                Settings.IsCollapsed = value;
                ScheduleSettingsSave();
                CollapsedChanged?.Invoke(value);
            }
        }
    }

    public bool EdgeDockEnabled
    {
        get => _edgeDockEnabled;
        set
        {
            if (SetProperty(ref _edgeDockEnabled, value))
            {
                Settings.EdgeDockEnabled = value;
                ScheduleSettingsSave();
                EdgeDockChanged?.Invoke(value);
            }
        }
    }

    public bool ClipboardListenEnabled
    {
        get => _clipboardListenEnabled;
        set
        {
            if (SetProperty(ref _clipboardListenEnabled, value))
            {
                Settings.ClipboardListenEnabled = value;
                if (_clipboardService is not null)
                    _clipboardService.IsEnabled = value;
                ScheduleSettingsSave();
                StateChangedForTray?.Invoke();
                ShowFlash(value ? "剪贴板监听已开启" : "剪贴板监听已暂停");
            }
        }
    }

    public bool ShowCompletedExpanded
    {
        get => _showCompletedExpanded;
        set
        {
            if (SetProperty(ref _showCompletedExpanded, value))
            {
                Settings.ShowCompletedExpanded = value;
                ScheduleSettingsSave();
            }
        }
    }

    public bool LaunchAtStartup
    {
        get => _launchAtStartup;
        set
        {
            if (SetProperty(ref _launchAtStartup, value))
            {
                Settings.LaunchAtStartup = value;
                WindowNativeService.SetLaunchAtStartup(value);
                ScheduleSettingsSave();
            }
        }
    }

    public double WindowOpacity
    {
        get => _windowOpacity;
        set
        {
            var clamped = Math.Clamp(Math.Round(value, 2), 0.35, 1.0);
            if (SetProperty(ref _windowOpacity, clamped))
            {
                Settings.Opacity = clamped;
                if (!_isBlurEnabled)
                    OnPropertyChanged(nameof(GlassSliderValue));
                ScheduleSettingsSave();
            }
        }
    }

    public bool IsBlurEnabled
    {
        get => _isBlurEnabled;
        set
        {
            if (SetProperty(ref _isBlurEnabled, value))
            {
                Settings.IsBlurEnabled = value;
                OnPropertyChanged(nameof(GlassSliderValue));
                OnPropertyChanged(nameof(GlassSliderTitle));
                OnPropertyChanged(nameof(GlassSliderHint));
                ScheduleSettingsSave();
            }
        }
    }

    public double BlurStrength
    {
        get => _blurStrength;
        set
        {
            var clamped = Math.Clamp(Math.Round(value, 2), 0.35, 1.0);
            if (SetProperty(ref _blurStrength, clamped))
            {
                Settings.BlurStrength = clamped;
                if (_isBlurEnabled)
                    OnPropertyChanged(nameof(GlassSliderValue));
                ScheduleSettingsSave();
            }
        }
    }

    public double GlassSliderValue
    {
        get => _isBlurEnabled ? _blurStrength : _windowOpacity;
        set
        {
            if (_isBlurEnabled)
                BlurStrength = value;
            else
                WindowOpacity = value;
        }
    }

    public string GlassSliderTitle => _isBlurEnabled ? "高斯模糊程度" : "窗口不透明度";
    public string GlassSliderHint => _isBlurEnabled ? "关闭高斯模糊后，滑杆切换为调整透明度" : "当前已关闭模糊，可直接调整窗口透明度";

    public double ZoomFactor
    {
        get => _zoomFactor;
        set
        {
            var clamped = Math.Clamp(Math.Round(value, 2), 0.80, 1.50);
            if (SetProperty(ref _zoomFactor, clamped))
            {
                Settings.ZoomFactor = clamped;
                ScheduleSettingsSave();
            }
        }
    }

    public ThemeMode ThemeMode
    {
        get => _themeMode;
        set
        {
            if (SetProperty(ref _themeMode, value))
            {
                Settings.ThemeMode = value;
                _themeService?.ApplyTheme(value);
                ScheduleSettingsSave();
                StateChangedForTray?.Invoke();
                OnPropertyChanged(nameof(ThemeModeLabel));
            }
        }
    }

    public string ThemeModeLabel => _themeMode switch
    {
        ThemeMode.Light => "浅色",
        ThemeMode.Dark => "深色",
        _ => "跟随系统"
    };

    public string GlobalHotkey
    {
        get => _globalHotkey;
        set
        {
            if (SetProperty(ref _globalHotkey, value))
            {
                Settings.GlobalHotkey = value;
                ScheduleSettingsSave();
                GlobalHotkeyChanged?.Invoke(value);
            }
        }
    }

    public bool HotkeyConflictWarning
    {
        get => _hotkeyConflictWarning;
        set => SetProperty(ref _hotkeyConflictWarning, value);
    }

    public string SaveStatusText
    {
        get => _saveStatusText;
        private set => SetProperty(ref _saveStatusText, value);
    }

    public string FlashMessage
    {
        get => _flashMessage;
        private set
        {
            if (SetProperty(ref _flashMessage, value))
                OnPropertyChanged(nameof(HasFlashMessage));
        }
    }

    public bool HasFlashMessage => !string.IsNullOrEmpty(_flashMessage);

    public string SearchPlaceholder => _activeTab switch
    {
        AppTab.Clipboard => "检索剪贴板历史、链接或收藏备注…",
        AppTab.Archive => "检索已归档的待办与剪贴板…",
        _ => "检索待办、分类、备注或 #标签…"
    };

    // Counters & Summaries
    public int ActiveTodoCount => _allTodos.Count(t => !t.IsArchived && !t.IsDone);
    public int CompletedTodoCount => _allTodos.Count(t => !t.IsArchived && t.IsDone);
    public int ClipCount => _allClips.Count(c => !c.IsArchived);
    public int ArchiveCount => _allTodos.Count(t => t.IsArchived) + _allClips.Count(c => c.IsArchived);

    public bool IsClipSelectMode
    {
        get => _isClipSelectMode;
        set
        {
            if (SetProperty(ref _isClipSelectMode, value) && !value)
            {
                ClearClipSelection();
            }
        }
    }

    public int SelectedClipCount => VisibleClips.Count(c => c.IsSelected);
    public bool HasSelectedClips => SelectedClipCount > 0;
    public bool AllVisibleClipsSelected => VisibleClips.Count > 0 && VisibleClips.All(c => c.IsSelected);
    public string ClipSelectAllLabel => AllVisibleClipsSelected ? "取消全选" : "全选";

    public int SelectedTodoCount => VisibleActiveTodos.Count(t => t.IsSelected);
    public bool HasSelectedTodos => SelectedTodoCount > 0;

    public bool HasCompletedTodos => VisibleCompletedTodos.Count > 0;
    public bool IsTodoEmpty => VisibleActiveTodos.Count == 0 && VisibleCompletedTodos.Count == 0;
    public bool IsClipEmpty => VisibleClips.Count == 0;
    public bool IsArchiveEmpty => VisibleArchivedTodos.Count == 0 && VisibleArchivedClips.Count == 0;
    public bool ShowArchivedTodosSection => VisibleArchivedTodos.Count > 0 && _archiveFilter != ArchiveFilter.Clipboard;
    public bool ShowArchivedClipsSection => VisibleArchivedClips.Count > 0 && _archiveFilter != ArchiveFilter.Todos;

    public string MiniSummaryText
    {
        get
        {
            var top = _allTodos
                .Where(t => !t.IsArchived && !t.IsDone)
                .OrderByDescending(t => t.IsPinned)
                .ThenBy(t => t.SortOrder)
                .FirstOrDefault();

            if (top is null)
                return "暂无未完成待办 · 双击展开";

            var prefix = top.IsPinned ? "📌 " : (top.IsHighPriority ? "⚡ " : "");
            return prefix + top.Content;
        }
    }

    // 3-Second Undo Toast Binding Properties
    public bool IsUndoVisible => _undoService.HasActiveUndo;
    public string UndoMessage => _undoService.ActiveAction?.Message ?? string.Empty;
    public double UndoRemainingRatio => _undoService.RemainingRatio;
    public int UndoRemainingSeconds => _undoService.RemainingSeconds;
    public string UndoButtonLabel => $"撤销 ({_undoService.RemainingSeconds}s)";

    #endregion

    #region Commands

    public ICommand AddTodoCommand { get; private set; } = null!;
    public ICommand ToggleTodoDoneCommand { get; private set; } = null!;
    public ICommand ToggleTodoPinCommand { get; private set; } = null!;
    public ICommand ToggleTodoPriorityCommand { get; private set; } = null!;
    public ICommand ToggleTodoFoldCommand { get; private set; } = null!;
    public ICommand ToggleGlobalCompactCommand { get; private set; } = null!;
    public ICommand ArchiveTodoCommand { get; private set; } = null!;
    public ICommand DeleteTodoCommand { get; private set; } = null!;
    public ICommand RestoreTodoCommand { get; private set; } = null!;
    public ICommand CopyTodoCommand { get; private set; } = null!;
    public ICommand EditTodoCommand { get; private set; } = null!;
    public ICommand ArchiveCompletedCommand { get; private set; } = null!;
    public ICommand ClearTodoSelectionCommand { get; private set; } = null!;
    public ICommand ArchiveSelectedTodosCommand { get; private set; } = null!;
    public ICommand DeleteSelectedTodosCommand { get; private set; } = null!;
    public ICommand CompleteSelectedTodosCommand { get; private set; } = null!;

    // Category commands
    public ICommand SelectAllCategoryCommand { get; private set; } = null!;
    public ICommand SelectCategoryCommand { get; private set; } = null!;
    public ICommand OpenAddCategoryCommand { get; private set; } = null!;
    public ICommand SelectNewCategoryColorCommand { get; private set; } = null!;
    public ICommand CreateCategoryCommand { get; private set; } = null!;
    public ICommand DeleteCategoryCommand { get; private set; } = null!;

    // Tag & One-Click Tag/Category Picker commands
    public ICommand ToggleTagFilterCommand { get; private set; } = null!;
    public ICommand ClearCheckedTagsCommand { get; private set; } = null!;
    public ICommand ToggleTagBrushCommand { get; private set; } = null!;
    public ICommand ToggleTagBrushEraseModeCommand { get; private set; } = null!;
    public ICommand OpenAddTagCommand { get; private set; } = null!;
    public ICommand SelectNewTagColorCommand { get; private set; } = null!;
    public ICommand CreateCustomTagCommand { get; private set; } = null!;
    public ICommand DeleteCustomTagCommand { get; private set; } = null!;
    public ICommand OpenTodoPickerCommand { get; private set; } = null!;
    public ICommand ClosePopoversCommand { get; private set; } = null!;
    public ICommand PickerAssignCategoryCommand { get; private set; } = null!;
    public ICommand PickerClearCategoryCommand { get; private set; } = null!;
    public ICommand PickerToggleTagCommand { get; private set; } = null!;
    public ICommand PickerAddAndApplyTagCommand { get; private set; } = null!;

    // Clipboard commands
    public ICommand CopyClipCommand { get; private set; } = null!;
    public ICommand ToggleClipPinCommand { get; private set; } = null!;
    public ICommand ConvertClipToTodoCommand { get; private set; } = null!;
    public ICommand ArchiveClipCommand { get; private set; } = null!;
    public ICommand DeleteClipCommand { get; private set; } = null!;
    public ICommand RestoreClipCommand { get; private set; } = null!;
    public ICommand OpenClipLinkCommand { get; private set; } = null!;
    public ICommand PreviewClipImageCommand { get; private set; } = null!;
    public ICommand ClearArchiveCommand { get; private set; } = null!;
    public ICommand ToggleClipSelectModeCommand { get; private set; } = null!;
    public ICommand ToggleClipSelectedCommand { get; private set; } = null!;
    public ICommand SelectAllClipsCommand { get; private set; } = null!;
    public ICommand ArchiveSelectedClipsCommand { get; private set; } = null!;
    public ICommand DeleteSelectedClipsCommand { get; private set; } = null!;

    // General / Window / Export commands
    public ICommand UndoCommand { get; private set; } = null!;
    public ICommand DismissUndoCommand { get; private set; } = null!;
    public ICommand ClearSearchCommand { get; private set; } = null!;
    public ICommand SetTabCommand { get; private set; } = null!;
    public ICommand SetThemeCommand { get; private set; } = null!;
    public ICommand CycleThemeCommand { get; private set; } = null!;
    public ICommand TogglePinWindowCommand { get; private set; } = null!;
    public ICommand ToggleCollapseCommand { get; private set; } = null!;
    public ICommand ToggleClickThroughCommand { get; private set; } = null!;
    public ICommand ToggleClipListenCommand { get; private set; } = null!;
    public ICommand ToggleCompletedExpandedCommand { get; private set; } = null!;
    public ICommand ToggleSettingsCommand { get; private set; } = null!;
    public ICommand ResetZoomCommand { get; private set; } = null!;
    public ICommand CycleZoomCommand { get; private set; } = null!;
    public ICommand ZoomInCommand { get; private set; } = null!;
    public ICommand ZoomOutCommand { get; private set; } = null!;
    public ICommand OpenDataFolderCommand { get; private set; } = null!;
    public ICommand ExportMarkdownCommand { get; private set; } = null!;
    public ICommand ExportJsonCommand { get; private set; } = null!;

    private void InitializeCommands()
    {
        AddTodoCommand = new RelayCommand(() => AddTodoFromInput());
        ToggleTodoDoneCommand = new RelayCommand(p => { if (p is TodoItem t) ToggleTodoDone(t); });
        ToggleTodoPinCommand = new RelayCommand(p => { if (p is TodoItem t) ToggleTodoPin(t); });
        ToggleTodoPriorityCommand = new RelayCommand(p => { if (p is TodoItem t) ToggleTodoPriority(t); });
        ToggleTodoFoldCommand = new RelayCommand(p => { if (p is TodoItem t) ToggleTodoFold(t); });
        ToggleGlobalCompactCommand = new RelayCommand(ToggleGlobalCompactTodos);
        ArchiveTodoCommand = new RelayCommand(p => { if (p is TodoItem t) ArchiveTodo(t); });
        DeleteTodoCommand = new RelayCommand(p => { if (p is TodoItem t) DeleteTodo(t); });
        RestoreTodoCommand = new RelayCommand(p => { if (p is TodoItem t) RestoreTodo(t); });
        CopyTodoCommand = new RelayCommand(p => { if (p is TodoItem t) CopyTodo(t); });
        EditTodoCommand = new RelayCommand(p => { if (p is TodoItem t) EditTodoRequested?.Invoke(t); });
        ArchiveCompletedCommand = new RelayCommand(ArchiveAllCompletedTodos);
        ClearTodoSelectionCommand = new RelayCommand(ClearTodoSelection);
        ArchiveSelectedTodosCommand = new RelayCommand(ArchiveSelectedTodos);
        DeleteSelectedTodosCommand = new RelayCommand(DeleteSelectedTodos);
        CompleteSelectedTodosCommand = new RelayCommand(CompleteSelectedTodos);

        // Categories
        SelectAllCategoryCommand = new RelayCommand(() => SelectedCategoryId = null);
        SelectCategoryCommand = new RelayCommand(p =>
        {
            if (p is CategoryItem cat)
                SelectedCategoryId = SelectedCategoryId == cat.Id ? null : cat.Id;
        });
        OpenAddCategoryCommand = new RelayCommand(() =>
        {
            NewCategoryName = string.Empty;
            IsAddCategoryOpen = !IsAddCategoryOpen;
        });
        SelectNewCategoryColorCommand = new RelayCommand(p =>
        {
            if (p is string hex) NewCategoryColorHex = hex;
        });
        CreateCategoryCommand = new RelayCommand(() =>
        {
            if (CreateCategory(NewCategoryName, NewCategoryColorHex) is not null)
            {
                NewCategoryName = string.Empty;
                IsAddCategoryOpen = false;
            }
        });
        DeleteCategoryCommand = new RelayCommand(p =>
        {
            if (p is CategoryItem cat) DeleteCategory(cat);
        });

        // Tags & Picker
        ToggleTagFilterCommand = new RelayCommand(p =>
        {
            if (p is TagItem tag) ToggleTagFilter(tag);
        });
        ClearCheckedTagsCommand = new RelayCommand(ClearCheckedTags);
        ToggleTagBrushCommand = new RelayCommand(() => IsTagBrushActive = !IsTagBrushActive);
        ToggleTagBrushEraseModeCommand = new RelayCommand(() => IsTagBrushEraseMode = !IsTagBrushEraseMode);
        OpenAddTagCommand = new RelayCommand(() =>
        {
            NewTagName = string.Empty;
            IsAddTagOpen = !IsAddTagOpen;
        });
        SelectNewTagColorCommand = new RelayCommand(p =>
        {
            if (p is string hex) NewTagColorHex = hex;
        });
        CreateCustomTagCommand = new RelayCommand(() =>
        {
            if (CreateCustomTag(NewTagName, NewTagColorHex) is not null)
            {
                NewTagName = string.Empty;
                IsAddTagOpen = false;
            }
        });
        DeleteCustomTagCommand = new RelayCommand(p =>
        {
            if (p is TagItem tag) DeleteCustomTag(tag);
        });
        OpenTodoPickerCommand = new RelayCommand(p =>
        {
            if (p is TodoItem todo)
            {
                PickerQuickTagName = string.Empty;
                PickerTargetTodo = ReferenceEquals(PickerTargetTodo, todo) ? null : todo;
            }
        });
        ClosePopoversCommand = new RelayCommand(CloseAllPopovers);
        PickerAssignCategoryCommand = new RelayCommand(p =>
        {
            if (PickerTargetTodo is not null && p is CategoryItem cat)
            {
                AssignTodoCategory(PickerTargetTodo, cat.Id);
                OnPropertyChanged(nameof(PickerTodoHasNoCategory));
            }
        });
        PickerClearCategoryCommand = new RelayCommand(() =>
        {
            if (PickerTargetTodo is not null)
            {
                AssignTodoCategory(PickerTargetTodo, null);
                OnPropertyChanged(nameof(PickerTodoHasNoCategory));
            }
        });
        PickerToggleTagCommand = new RelayCommand(p =>
        {
            if (PickerTargetTodo is not null && p is TodoTagOption opt)
            {
                ToggleTagOnTodo(PickerTargetTodo, opt.Name);
                RebuildPickerTagOptions();
            }
        });
        PickerAddAndApplyTagCommand = new RelayCommand(() =>
        {
            if (PickerTargetTodo is null || string.IsNullOrWhiteSpace(PickerQuickTagName)) return;
            var tag = CreateCustomTag(PickerQuickTagName, NewTagColorHex);
            if (tag is not null)
            {
                EnsureTagOnTodo(PickerTargetTodo, tag.Name);
                PickerQuickTagName = string.Empty;
                RebuildPickerTagOptions();
            }
        });

        // Clipboard
        CopyClipCommand = new RelayCommand(p => { if (p is ClipItem c) CopyClip(c); });
        ToggleClipPinCommand = new RelayCommand(p => { if (p is ClipItem c) ToggleClipPin(c); });
        ConvertClipToTodoCommand = new RelayCommand(p => { if (p is ClipItem c) ConvertClipToTodo(c); });
        ArchiveClipCommand = new RelayCommand(p => { if (p is ClipItem c) ArchiveClip(c); });
        DeleteClipCommand = new RelayCommand(p => { if (p is ClipItem c) DeleteClip(c); });
        RestoreClipCommand = new RelayCommand(p => { if (p is ClipItem c) RestoreClip(c); });
        OpenClipLinkCommand = new RelayCommand(p => { if (p is ClipItem c) OpenClipLink(c); });
        PreviewClipImageCommand = new RelayCommand(p => { if (p is ClipItem c) PreviewImageRequested?.Invoke(c); });
        ClearArchiveCommand = new RelayCommand(ClearArchive);
        ToggleClipSelectModeCommand = new RelayCommand(() => IsClipSelectMode = !IsClipSelectMode);
        ToggleClipSelectedCommand = new RelayCommand(p => { if (p is ClipItem c) ToggleClipSelected(c); });
        SelectAllClipsCommand = new RelayCommand(ToggleSelectAllVisibleClips);
        ArchiveSelectedClipsCommand = new RelayCommand(ArchiveSelectedClips);
        DeleteSelectedClipsCommand = new RelayCommand(DeleteSelectedClips);

        UndoCommand = new RelayCommand(() =>
        {
            TryUndoLastAction();
        });
        DismissUndoCommand = new RelayCommand(() => _undoService.DismissAndCommit());
        ClearSearchCommand = new RelayCommand(() => SearchQuery = string.Empty);

        SetTabCommand = new RelayCommand(p =>
        {
            if (p is AppTab tab) ActiveTab = tab;
            else if (p is string s && Enum.TryParse<AppTab>(s, true, out var parsed)) ActiveTab = parsed;
        });
        SetThemeCommand = new RelayCommand(p =>
        {
            if (p is ThemeMode tm) ThemeMode = tm;
            else if (p is string s && Enum.TryParse<ThemeMode>(s, true, out var parsed)) ThemeMode = parsed;
        });
        CycleThemeCommand = new RelayCommand(() =>
        {
            ThemeMode = ThemeMode switch
            {
                ThemeMode.System => ThemeMode.Light,
                ThemeMode.Light => ThemeMode.Dark,
                _ => ThemeMode.System
            };
            ShowFlash($"外观：{ThemeModeLabel}");
        });

        TogglePinWindowCommand = new RelayCommand(() => IsAlwaysOnTop = !IsAlwaysOnTop);
        ToggleCollapseCommand = new RelayCommand(() => IsCollapsed = !IsCollapsed);
        ToggleClickThroughCommand = new RelayCommand(() => IsClickThroughLocked = !IsClickThroughLocked);
        ToggleClipListenCommand = new RelayCommand(() => ClipboardListenEnabled = !ClipboardListenEnabled);
        ToggleCompletedExpandedCommand = new RelayCommand(() => ShowCompletedExpanded = !ShowCompletedExpanded);
        ToggleSettingsCommand = new RelayCommand(() => IsSettingsOpen = !IsSettingsOpen);

        ResetZoomCommand = new RelayCommand(() => ZoomFactor = 1.0);
        CycleZoomCommand = new RelayCommand(() =>
        {
            var currentPercent = (int)Math.Round(ZoomFactor * 100);
            ZoomFactor = currentPercent switch
            {
                100 => 0.90,
                90 => 0.80,
                80 => 1.10,
                110 => 1.00,
                _ => 0.90
            };
        });
        ZoomInCommand = new RelayCommand(() => ZoomFactor += 0.05);
        ZoomOutCommand = new RelayCommand(() => ZoomFactor -= 0.05);

        OpenDataFolderCommand = new RelayCommand(() =>
        {
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = _db.DataDirectory,
                    UseShellExecute = true
                });
            }
            catch { }
        });
        ExportMarkdownCommand = new RelayCommand(() =>
        {
            var path = _db.ExportToMarkdown();
            ShowFlash($"已导出：{Path.GetFileName(path)}");
        });
        ExportJsonCommand = new RelayCommand(() =>
        {
            var path = _db.ExportToJson();
            ShowFlash($"已备份：{Path.GetFileName(path)}");
        });
    }

    public void CloseAllPopovers()
    {
        IsSettingsOpen = false;
        IsAddCategoryOpen = false;
        IsAddTagOpen = false;
        PickerTargetTodo = null;
        if (IsTagBrushActive)
            IsTagBrushActive = false;
    }

    #endregion

    #region Category & Custom Tag Operations

    public CategoryItem? CreateCategory(string rawName, string? colorHex = null)
    {
        var name = rawName.Trim();
        if (string.IsNullOrEmpty(name)) return null;

        var existing = _allCategories.FirstOrDefault(c => c.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            SelectedCategoryId = existing.Id;
            ShowFlash($"已切换到分类「{existing.Name}」");
            return existing;
        }

        var nextOrder = _allCategories.Select(c => c.SortOrder).DefaultIfEmpty(0).Max() + 1000.0;
        var cat = new CategoryItem
        {
            Name = name,
            ColorHex = string.IsNullOrWhiteSpace(colorHex) ? "#007AFF" : colorHex,
            SortOrder = nextOrder,
            CreatedAt = DateTime.Now
        };
        _db.InsertCategory(cat);
        _allCategories.Add(cat);
        MarkSaved();
        RefreshCategoriesAndTags();
        ShowFlash($"已创建分类「{cat.Name}」");
        return cat;
    }

    public void DeleteCategory(CategoryItem cat)
    {
        if (!_allCategories.Remove(cat)) return;

        var affectedTodos = _allTodos.Where(t => t.CategoryId == cat.Id).ToList();
        foreach (var t in affectedTodos)
        {
            t.CategoryId = null;
            HydrateTodoCategory(t);
        }

        var wasSelected = SelectedCategoryId == cat.Id;
        if (wasSelected)
            SelectedCategoryId = null;

        RefreshAllViews();

        _undoService.Push(new UndoAction
        {
            Kind = UndoKind.DeleteCategory,
            Message = $"已删除分类「{cat.Name}」",
            UndoCallback = () =>
            {
                if (!_allCategories.Contains(cat))
                    _allCategories.Add(cat);
                foreach (var t in affectedTodos)
                {
                    t.CategoryId = cat.Id;
                    HydrateTodoCategory(t);
                }
                if (wasSelected)
                    SelectedCategoryId = cat.Id;
                RefreshAllViews();
            },
            CommitCallback = () =>
            {
                _db.DeleteCategoryPermanent(cat.Id);
                MarkSaved();
            }
        });
    }

    public void AssignTodoCategory(TodoItem todo, long? categoryId)
    {
        if (todo.CategoryId == categoryId) return;

        todo.CategoryId = categoryId;
        todo.UpdatedAt = DateTime.Now;
        HydrateTodoCategory(todo);
        _db.UpdateTodo(todo);
        MarkSaved();
        RefreshAllViews();

        if (categoryId.HasValue)
        {
            var name = _allCategories.FirstOrDefault(c => c.Id == categoryId.Value)?.Name ?? "";
            ShowFlash($"已移入分类「{name}」");
        }
        else
        {
            ShowFlash("已移出分类");
        }
    }

    public TagItem? CreateCustomTag(string rawName, string? colorHex = null)
    {
        var clean = rawName.Trim().TrimStart('#');
        if (string.IsNullOrWhiteSpace(clean)) return null;

        var existing = _allTags.FirstOrDefault(t => t.Name.Equals(clean, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
            return existing;

        var saved = _db.UpsertTag(clean, string.IsNullOrWhiteSpace(colorHex) ? "#007AFF" : colorHex);
        _allTags.Add(saved);
        MarkSaved();
        RefreshCategoriesAndTags();
        ShowFlash($"已添加标签 #{saved.Name}");
        return saved;
    }

    public void DeleteCustomTag(TagItem tag)
    {
        if (!_allTags.Remove(tag)) return;

        var wasChecked = tag.IsChecked;
        tag.IsChecked = false;
        RefreshAllViews();

        _undoService.Push(new UndoAction
        {
            Kind = UndoKind.DeleteTag,
            Message = $"已删除标签 #{tag.Name}",
            UndoCallback = () =>
            {
                tag.IsChecked = wasChecked;
                if (!_allTags.Contains(tag))
                    _allTags.Add(tag);
                RefreshAllViews();
            },
            CommitCallback = () =>
            {
                _db.DeleteTagPermanent(tag.Id);
                MarkSaved();
            }
        });
    }

    public void ToggleTagFilter(TagItem tag)
    {
        tag.IsChecked = !tag.IsChecked;
        OnPropertyChanged(nameof(HasCheckedTags));
        OnPropertyChanged(nameof(CheckedTagCount));
        OnPropertyChanged(nameof(BrushHintText));
        OnPropertyChanged(nameof(BrushReadyToPaint));
        // When Tag Brush is active, keep all todos visible so the user can sweep tags onto untagged items!
        if (!IsTagBrushActive)
            RefreshTodoViews();
    }

    public void ClearCheckedTags()
    {
        foreach (var t in _allTags)
            t.IsChecked = false;

        OnPropertyChanged(nameof(HasCheckedTags));
        OnPropertyChanged(nameof(CheckedTagCount));
        OnPropertyChanged(nameof(BrushHintText));
        OnPropertyChanged(nameof(BrushReadyToPaint));
        RefreshTodoViews();
    }

    /// <summary>
    /// Paints all currently checked brush tags onto the target todo.
    /// Returns the number of newly added tags (0 if all were already present).
    /// </summary>
    public int ApplyBrushToTodo(TodoItem todo)
    {
        var brushTags = _allTags.Where(t => t.IsChecked).Select(t => t.Name).ToList();
        if (brushTags.Count == 0) return 0;

        var current = todo.Tags.ToList();
        var added = 0;
        foreach (var name in brushTags)
        {
            if (!current.Any(x => x.Equals(name, StringComparison.OrdinalIgnoreCase)))
            {
                current.Add(name);
                added++;
            }
        }

        if (added == 0) return 0;

        todo.TagsRaw = string.Join(",", current);
        todo.UpdatedAt = DateTime.Now;
        HydrateTodoTags(todo);
        _db.UpdateTodo(todo);
        MarkSaved();
        RefreshCategoriesAndTags();
        return added;
    }

    /// <summary>
    /// Removes all currently checked brush tags from the target todo.
    /// Returns the number of removed tags (0 if none matched).
    /// </summary>
    public int RemoveBrushFromTodo(TodoItem todo)
    {
        var brushTags = _allTags.Where(t => t.IsChecked).Select(t => t.Name).ToList();
        if (brushTags.Count == 0) return 0;

        var current = todo.Tags.ToList();
        var removed = current.RemoveAll(existing =>
            brushTags.Any(bt => bt.Equals(existing, StringComparison.OrdinalIgnoreCase)));

        if (removed == 0) return 0;

        todo.TagsRaw = string.Join(",", current);
        todo.UpdatedAt = DateTime.Now;
        HydrateTodoTags(todo);
        _db.UpdateTodo(todo);
        MarkSaved();
        RefreshCategoriesAndTags();
        return removed;
    }

    public void RemoveTagFromTodo(TodoItem todo, string tagName)
    {
        var clean = tagName.Trim().TrimStart('#');
        if (string.IsNullOrEmpty(clean)) return;

        var current = todo.Tags.ToList();
        var removed = current.RemoveAll(t => t.Equals(clean, StringComparison.OrdinalIgnoreCase));
        if (removed == 0) return;

        todo.TagsRaw = string.Join(",", current);
        todo.UpdatedAt = DateTime.Now;
        HydrateTodoTags(todo);
        _db.UpdateTodo(todo);
        MarkSaved();
        RefreshAllViews();
        ShowFlash($"已去除 #{clean}");
    }

    public void ToggleTagOnTodo(TodoItem todo, string tagName)
    {
        var clean = tagName.Trim().TrimStart('#');
        if (string.IsNullOrEmpty(clean)) return;

        var current = todo.Tags.ToList();
        var idx = current.FindIndex(t => t.Equals(clean, StringComparison.OrdinalIgnoreCase));
        if (idx >= 0)
        {
            current.RemoveAt(idx);
        }
        else
        {
            current.Add(clean);
            EnsureTagInLibrary(clean);
        }

        todo.TagsRaw = string.Join(",", current);
        todo.UpdatedAt = DateTime.Now;
        _db.UpdateTodo(todo);
        MarkSaved();
        RefreshAllViews();
    }

    public void EnsureTagOnTodo(TodoItem todo, string tagName)
    {
        var clean = tagName.Trim().TrimStart('#');
        if (string.IsNullOrEmpty(clean)) return;

        if (!todo.Tags.Any(t => t.Equals(clean, StringComparison.OrdinalIgnoreCase)))
        {
            ToggleTagOnTodo(todo, clean);
        }
    }

    private void EnsureTagInLibrary(string tagName)
    {
        var clean = tagName.Trim().TrimStart('#');
        if (string.IsNullOrEmpty(clean)) return;

        if (!_allTags.Any(t => t.Name.Equals(clean, StringComparison.OrdinalIgnoreCase)))
        {
            var saved = _db.UpsertTag(clean, "#007AFF");
            _allTags.Add(saved);
        }
    }

    private void RebuildPickerTagOptions()
    {
        PickerTagOptions.Clear();
        if (_pickerTargetTodo is null) return;

        var appliedSet = _pickerTargetTodo.Tags.ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var tag in _allTags)
        {
            PickerTagOptions.Add(new TodoTagOption
            {
                Name = tag.Name,
                ColorHex = tag.ColorHex,
                IsApplied = appliedSet.Contains(tag.Name)
            });
        }
    }

    #endregion

    #region Todo Operations & Fold

    public TodoItem? AddTodoFromInput(string? overrideText = null, long? overrideCategoryId = null)
    {
        var raw = overrideText ?? NewTodoText;
        var batch = TagParser.ParseBatch(raw);
        if (batch.Count == 0)
            return null;

        var minOrder = _allTodos
            .Where(t => !t.IsArchived && !t.IsDone)
            .Select(t => t.SortOrder)
            .DefaultIfEmpty(1000.0)
            .Min();

        TodoItem? firstCreated = null;
        var startOrder = minOrder - (batch.Count * 1000.0);

        // Insert batch items so that batch[0] appears at the top and batch[1], batch[2]... follow in order
        for (var i = 0; i < batch.Count; i++)
        {
            var parsed = batch[i];
            var tags = parsed.TagsRaw
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .ToList();

            foreach (var t in tags)
                EnsureTagInLibrary(t);

            if (overrideText is null && !IsTagBrushActive)
            {
                foreach (var checkedTag in _allTags.Where(t => t.IsChecked))
                {
                    if (!tags.Any(x => x.Equals(checkedTag.Name, StringComparison.OrdinalIgnoreCase)))
                        tags.Add(checkedTag.Name);
                }
            }

            var item = new TodoItem
            {
                Content = parsed.CleanContent,
                Note = parsed.Note,
                Priority = parsed.Priority,
                CategoryId = overrideCategoryId ?? _selectedCategoryId,
                IsFolded = _globalCompactTodos,
                IsEffectivelyFolded = _globalCompactTodos,
                TagsRaw = string.Join(",", tags),
                SortOrder = startOrder + (i * 1000.0),
                CreatedAt = DateTime.Now,
                UpdatedAt = DateTime.Now
            };
            HydrateTodoCategory(item);
            HydrateTodoTags(item);

            _db.InsertTodo(item);
            _allTodos.Insert(i, item);
            firstCreated ??= item;
        }

        if (overrideText is null)
            NewTodoText = string.Empty;

        MarkSaved();
        RefreshAllViews();

        if (batch.Count >= 2)
        {
            ShowFlash($"已批量识别并添加 {batch.Count} 条待办");
        }

        return firstCreated;
    }

    public int AddBatchTodos(IReadOnlyList<ParsedTodoInput> items, long? targetCategoryId)
    {
        if (items.Count == 0) return 0;

        var minOrder = _allTodos
            .Where(t => !t.IsArchived && !t.IsDone)
            .Select(t => t.SortOrder)
            .DefaultIfEmpty(1000.0)
            .Min();

        var startOrder = minOrder - (items.Count * 1000.0);
        for (var i = 0; i < items.Count; i++)
        {
            var parsed = items[i];
            var tags = parsed.TagsRaw
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .ToList();

            foreach (var t in tags)
                EnsureTagInLibrary(t);

            var item = new TodoItem
            {
                Content = parsed.CleanContent,
                Note = parsed.Note,
                Priority = parsed.Priority,
                CategoryId = targetCategoryId,
                IsFolded = _globalCompactTodos,
                IsEffectivelyFolded = _globalCompactTodos,
                TagsRaw = string.Join(",", tags),
                SortOrder = startOrder + (i * 1000.0),
                CreatedAt = DateTime.Now,
                UpdatedAt = DateTime.Now
            };
            HydrateTodoCategory(item);
            HydrateTodoTags(item);

            _db.InsertTodo(item);
            _allTodos.Insert(i, item);
        }

        MarkSaved();
        RefreshAllViews();
        ShowFlash($"已一键导入 {items.Count} 条待办");
        return items.Count;
    }

    public void SaveTodoEdit(TodoItem item, string newRawText)
    {
        item.IsEditing = false;
        var parsed = TagParser.Parse(newRawText);
        if (string.IsNullOrWhiteSpace(parsed.CleanContent))
            return;

        item.Content = parsed.CleanContent;
        if (!string.IsNullOrWhiteSpace(parsed.Note))
            item.Note = parsed.Note;
        if (parsed.Priority > 0)
            item.Priority = parsed.Priority;
        if (!string.IsNullOrWhiteSpace(parsed.TagsRaw))
        {
            item.TagsRaw = parsed.TagsRaw;
            foreach (var t in item.Tags)
                EnsureTagInLibrary(t);
        }
        item.UpdatedAt = DateTime.Now;

        _db.UpdateTodo(item);
        MarkSaved();
        RefreshAllViews();
    }

    public void SaveTodoShortTitle(TodoItem item, string newShortTitle)
    {
        item.IsEditing = false;
        item.ShortTitle = newShortTitle.Trim();
        item.UpdatedAt = DateTime.Now;
        _db.UpdateTodo(item);
        MarkSaved();
        ShowFlash(string.IsNullOrEmpty(item.ShortTitle) ? "已恢复自动简短标题" : "已保存简短标题");
    }

    public void ToggleTodoFold(TodoItem item)
    {
        item.IsFolded = !item.IsFolded;
        item.IsEffectivelyFolded = item.IsFolded;
        item.UpdatedAt = DateTime.Now;
        _db.UpdateTodo(item);
        MarkSaved();
    }

    public void ToggleGlobalCompactTodos()
    {
        var active = _allTodos.Where(t => !t.IsArchived && !t.IsDone).ToList();
        var shouldFold = !_globalCompactTodos || active.Any(t => !t.IsFolded);
        GlobalCompactTodos = shouldFold;

        foreach (var t in active)
        {
            if (t.IsFolded != shouldFold)
            {
                t.IsFolded = shouldFold;
                t.IsEffectivelyFolded = shouldFold;
                t.UpdatedAt = DateTime.Now;
                _db.UpdateTodo(t);
            }
            else
            {
                t.IsEffectivelyFolded = shouldFold;
            }
        }

        MarkSaved();
        ShowFlash(shouldFold ? "已全部折叠为单行" : "已展开全部待办");
    }

    public void ToggleTodoDone(TodoItem item)
    {
        item.IsDone = !item.IsDone;
        item.CompletedAt = item.IsDone ? DateTime.Now : null;
        item.UpdatedAt = DateTime.Now;
        _db.UpdateTodo(item);
        MarkSaved();
        RefreshAllViews();
    }

    public void ToggleTodoPin(TodoItem item)
    {
        item.IsPinned = !item.IsPinned;
        item.UpdatedAt = DateTime.Now;
        _db.UpdateTodo(item);
        MarkSaved();
        RefreshAllViews();
    }

    public void ToggleTodoPriority(TodoItem item)
    {
        item.Priority = item.Priority > 0 ? 0 : 1;
        item.UpdatedAt = DateTime.Now;
        _db.UpdateTodo(item);
        MarkSaved();
        RefreshAllViews();
    }

    public void ArchiveTodo(TodoItem item)
    {
        if (item.IsArchived) return;

        if (ReferenceEquals(PickerTargetTodo, item))
            PickerTargetTodo = null;

        item.IsArchived = true;
        item.ArchivedAt = DateTime.Now;
        item.UpdatedAt = DateTime.Now;
        _db.UpdateTodo(item);
        MarkSaved();
        RefreshAllViews();

        var shortName = TruncateForToast(item.Content);
        void RestoreArchive()
        {
            item.IsArchived = false;
            item.ArchivedAt = null;
            item.UpdatedAt = DateTime.Now;
            _db.UpdateTodo(item);
            MarkSaved();
            RefreshAllViews();
        }

        _undoService.Push(new UndoAction
        {
            Kind = UndoKind.ArchiveTodo,
            Message = $"已归档“{shortName}”",
            UndoCallback = RestoreArchive
        });
        PushCtrlZ($"撤销归档“{shortName}”", RestoreArchive);
    }

    public void ArchiveAllCompletedTodos()
    {
        var targets = _allTodos.Where(t => !t.IsArchived && t.IsDone).ToList();
        if (targets.Count == 0) return;

        var now = DateTime.Now;
        foreach (var t in targets)
        {
            t.IsArchived = true;
            t.ArchivedAt = now;
            t.UpdatedAt = now;
            _db.UpdateTodo(t);
        }

        MarkSaved();
        RefreshAllViews();

        _undoService.Push(new UndoAction
        {
            Kind = UndoKind.ArchiveCompletedTodos,
            Message = $"已归档 {targets.Count} 条已完成待办",
            UndoCallback = () =>
            {
                foreach (var t in targets)
                {
                    t.IsArchived = false;
                    t.ArchivedAt = null;
                    t.UpdatedAt = DateTime.Now;
                    _db.UpdateTodo(t);
                }
                MarkSaved();
                RefreshAllViews();
            }
        });
    }

    public void RestoreTodo(TodoItem item)
    {
        if (!item.IsArchived) return;

        item.IsArchived = false;
        item.ArchivedAt = null;
        item.UpdatedAt = DateTime.Now;
        _db.UpdateTodo(item);
        MarkSaved();
        RefreshAllViews();
        ShowFlash("已还原待办");
    }

    public void DeleteTodo(TodoItem item)
    {
        if (!_allTodos.Remove(item)) return;

        if (ReferenceEquals(PickerTargetTodo, item))
            PickerTargetTodo = null;

        RefreshAllViews();
        var shortName = TruncateForToast(item.Content);
        var committed = false;

        void RestoreDeleted()
        {
            if (committed)
            {
                var cloned = item.Clone();
                _db.InsertTodo(cloned);
                _allTodos.Add(cloned);
                committed = false;
            }
            else if (!_allTodos.Contains(item))
            {
                _allTodos.Add(item);
            }
            RefreshAllViews();
        }

        _undoService.Push(new UndoAction
        {
            Kind = UndoKind.DeleteTodo,
            Message = $"已删除“{shortName}”",
            UndoCallback = RestoreDeleted,
            CommitCallback = () =>
            {
                committed = true;
                _db.DeleteTodoPermanent(item.Id);
                MarkSaved();
            }
        });
        PushCtrlZ($"撤销删除“{shortName}”", RestoreDeleted);
    }

    #region Desktop Ctrl+Z History & Multi-Select (Ctrl/Shift Click)

    private void PushCtrlZ(string label, Action undoAction)
    {
        _ctrlZHistory.Push((label, undoAction));
        if (_ctrlZHistory.Count > 20)
        {
            var kept = _ctrlZHistory.ToArray().Take(15).Reverse().ToList();
            _ctrlZHistory.Clear();
            foreach (var entry in kept)
                _ctrlZHistory.Push(entry);
        }
    }

    public bool TryUndoLastAction()
    {
        if (_undoService.HasActiveUndo)
        {
            if (_ctrlZHistory.Count > 0)
                _ctrlZHistory.Pop();
            if (_undoService.Undo())
            {
                ShowFlash("已撤销");
                return true;
            }
        }

        if (_ctrlZHistory.Count > 0)
        {
            var entry = _ctrlZHistory.Pop();
            entry.UndoAction();
            ShowFlash($"已{entry.Label}");
            return true;
        }

        return false;
    }

    public void SelectTodoWithCtrl(TodoItem item)
    {
        item.IsSelected = !item.IsSelected;
        _lastSelectedTodoId = item.Id;
        NotifyTodoSelectionChanged();
    }

    public void SelectTodoWithShift(TodoItem target, bool keepExisting = false)
    {
        var targetIndex = VisibleActiveTodos.IndexOf(target);
        if (targetIndex < 0) return;

        var anchorIndex = 0;
        if (_lastSelectedTodoId.HasValue)
        {
            for (var i = 0; i < VisibleActiveTodos.Count; i++)
            {
                if (VisibleActiveTodos[i].Id == _lastSelectedTodoId.Value)
                {
                    anchorIndex = i;
                    break;
                }
            }
        }

        var start = Math.Min(anchorIndex, targetIndex);
        var end = Math.Max(anchorIndex, targetIndex);

        if (!keepExisting)
        {
            foreach (var t in VisibleActiveTodos)
                t.IsSelected = false;
        }

        for (var i = start; i <= end; i++)
            VisibleActiveTodos[i].IsSelected = true;

        NotifyTodoSelectionChanged();
    }

    public void ClearTodoSelection()
    {
        foreach (var t in _allTodos)
            t.IsSelected = false;
        NotifyTodoSelectionChanged();
    }

    public void CompleteSelectedTodos()
    {
        var targets = VisibleActiveTodos.Where(t => t.IsSelected).ToList();
        if (targets.Count == 0) return;
        var now = DateTime.Now;
        foreach (var t in targets)
        {
            t.IsSelected = false;
            t.IsDone = true;
            t.CompletedAt = now;
            t.UpdatedAt = now;
            _db.UpdateTodo(t);
        }
        MarkSaved();
        RefreshAllViews();
        NotifyTodoSelectionChanged();
        ShowFlash($"已完成 {targets.Count} 条待办");
    }

    public void ArchiveSelectedTodos()
    {
        var targets = VisibleActiveTodos.Where(t => t.IsSelected).ToList();
        if (targets.Count == 0) return;
        var now = DateTime.Now;
        foreach (var t in targets)
        {
            t.IsSelected = false;
            t.IsArchived = true;
            t.ArchivedAt = now;
            t.UpdatedAt = now;
            _db.UpdateTodo(t);
        }
        MarkSaved();
        RefreshAllViews();
        NotifyTodoSelectionChanged();

        void RestoreAll()
        {
            foreach (var t in targets)
            {
                t.IsArchived = false;
                t.ArchivedAt = null;
                t.UpdatedAt = DateTime.Now;
                _db.UpdateTodo(t);
            }
            MarkSaved();
            RefreshAllViews();
        }

        _undoService.Push(new UndoAction
        {
            Kind = UndoKind.ArchiveTodo,
            Message = $"已归档 {targets.Count} 条待办",
            UndoCallback = RestoreAll
        });
        PushCtrlZ($"撤销归档 {targets.Count} 条待办", RestoreAll);
    }

    public void DeleteSelectedTodos()
    {
        var targets = VisibleActiveTodos.Where(t => t.IsSelected).ToList();
        if (targets.Count == 0) return;
        foreach (var t in targets)
        {
            t.IsSelected = false;
            _allTodos.Remove(t);
        }
        RefreshAllViews();
        NotifyTodoSelectionChanged();

        var committed = false;
        void RestoreAll()
        {
            if (committed)
            {
                foreach (var t in targets)
                {
                    var cloned = t.Clone();
                    _db.InsertTodo(cloned);
                    _allTodos.Add(cloned);
                }
                committed = false;
            }
            else
            {
                foreach (var t in targets)
                {
                    if (!_allTodos.Contains(t))
                        _allTodos.Add(t);
                }
            }
            RefreshAllViews();
        }

        _undoService.Push(new UndoAction
        {
            Kind = UndoKind.DeleteTodo,
            Message = $"已删除 {targets.Count} 条待办",
            UndoCallback = RestoreAll,
            CommitCallback = () =>
            {
                committed = true;
                foreach (var t in targets)
                    _db.DeleteTodoPermanent(t.Id);
                MarkSaved();
            }
        });
        PushCtrlZ($"撤销删除 {targets.Count} 条待办", RestoreAll);
    }

    private void NotifyTodoSelectionChanged()
    {
        OnPropertyChanged(nameof(SelectedTodoCount));
        OnPropertyChanged(nameof(HasSelectedTodos));
    }

    #endregion

    #region Phone-Style Live Reorder (FLIP Displacement)

    public void BeginLiveDrag()
    {
        _dragBackupSnapshot = VisibleActiveTodos
            .Select(t => (t.Id, t.IsPinned, t.SortOrder))
            .ToList();
    }

    public bool LiveMoveActiveTodo(int fromIndex, int toIndex)
    {
        if (fromIndex == toIndex) return false;
        if (fromIndex < 0 || fromIndex >= VisibleActiveTodos.Count) return false;
        if (toIndex < 0 || toIndex >= VisibleActiveTodos.Count) return false;

        var moved = VisibleActiveTodos[fromIndex];
        var displaced = VisibleActiveTodos[toIndex];

        // If dragged across pinned/unpinned section, match target's pin state smoothly
        if (moved.IsPinned != displaced.IsPinned)
        {
            moved.IsPinned = displaced.IsPinned;
        }

        VisibleActiveTodos.Move(fromIndex, toIndex);
        return true;
    }

    public void CommitLiveDragOrder()
    {
        _dragBackupSnapshot = null;
        if (VisibleActiveTodos.Count == 0) return;

        var updates = new List<(long Id, double SortOrder)>(VisibleActiveTodos.Count);
        for (var i = 0; i < VisibleActiveTodos.Count; i++)
        {
            var todo = VisibleActiveTodos[i];
            var order = (i + 1) * 1000.0;
            todo.SortOrder = order;
            todo.UpdatedAt = DateTime.Now;
            updates.Add((todo.Id, order));
            _db.UpdateTodo(todo);
        }

        _db.UpdateTodoSortOrders(updates);
        MarkSaved();
        OnPropertyChanged(nameof(MiniSummaryText));
    }

    public void CancelLiveDragOrder()
    {
        if (_dragBackupSnapshot is not null)
        {
            var map = _dragBackupSnapshot.ToDictionary(x => x.Id);
            foreach (var t in _allTodos)
            {
                if (map.TryGetValue(t.Id, out var snap))
                {
                    t.IsPinned = snap.IsPinned;
                    t.SortOrder = snap.SortOrder;
                }
            }
            _dragBackupSnapshot = null;
            RefreshTodoViews();
        }
    }

    /// <summary>
    /// Programmatic reorder helper (also used by automated tests).
    /// </summary>
    public void ReorderTodo(TodoItem dragged, TodoItem target, bool insertAfter)
    {
        var fromIndex = VisibleActiveTodos.IndexOf(dragged);
        var targetIndex = VisibleActiveTodos.IndexOf(target);
        if (fromIndex < 0 || targetIndex < 0 || fromIndex == targetIndex) return;

        var toIndex = insertAfter
            ? (fromIndex < targetIndex ? targetIndex : Math.Min(VisibleActiveTodos.Count - 1, targetIndex + 1))
            : (fromIndex < targetIndex ? Math.Max(0, targetIndex - 1) : targetIndex);

        if (LiveMoveActiveTodo(fromIndex, toIndex))
        {
            CommitLiveDragOrder();
        }
    }

    #endregion

    public void CopyTodo(TodoItem item)
    {
        var text = item.HasNote ? $"{item.Content}\n{item.Note}" : item.Content;
        if (_clipboardService?.CopyPlainText(text) == true)
        {
            ShowFlash("已复制待办");
        }
    }

    #endregion

    #region Clipboard Operations

    public void HandleCapturedClip(ClipItem captured)
    {
        var (saved, wasUpdated, prunedIds) = _db.UpsertClip(captured, Settings.ClipboardMaxHistory);

        if (prunedIds.Count > 0)
        {
            var pruneSet = prunedIds.ToHashSet();
            _allClips.RemoveAll(c => pruneSet.Contains(c.Id));
        }

        if (wasUpdated)
        {
            var existing = _allClips.FirstOrDefault(c => c.Id == saved.Id);
            if (existing is not null)
            {
                existing.UseCount = saved.UseCount;
                existing.LastUsedAt = saved.LastUsedAt;
            }
            else
            {
                _allClips.Insert(0, saved);
            }
        }
        else
        {
            _allClips.Insert(0, saved);
        }

        MarkSaved();
        RefreshAllViews();
    }

    public void CopyClip(ClipItem item)
    {
        var fullMedia = item.IsImage ? _db.GetFullMediaPath(item.ImagePath) : string.Empty;
        if (_clipboardService?.CopyItemToClipboard(item, fullMedia) == true)
        {
            item.UseCount += 1;
            item.LastUsedAt = DateTime.Now;
            _db.UpdateClip(item);
            MarkSaved();
            RefreshClipViews();
            ShowFlash(item.IsImage ? "已复制图片到剪贴板" : "已复制到剪贴板");
        }
    }

    public void ToggleClipPin(ClipItem item)
    {
        item.IsPinned = !item.IsPinned;
        _db.UpdateClip(item);
        MarkSaved();
        RefreshAllViews();
        ShowFlash(item.IsPinned ? "已固定收藏（永不自动清理）" : "已取消固定");
    }

    public void SaveClipTitle(ClipItem item, string newTitle)
    {
        item.IsEditingTitle = false;
        item.Title = newTitle.Trim();
        _db.UpdateClip(item);
        MarkSaved();
    }

    public void ConvertClipToTodo(ClipItem item)
    {
        var text = item.IsImage
            ? (item.HasTitle ? item.Title : $"查看截图：{item.PreviewText}")
            : (item.HasTitle ? $"{item.Title}\n{item.Content}" : item.Content);

        if (AddTodoFromInput(text) is not null)
        {
            ShowFlash("已一键转为待办");
        }
    }

    public void ArchiveClip(ClipItem item)
    {
        if (item.IsArchived) return;

        item.IsArchived = true;
        item.ArchivedAt = DateTime.Now;
        _db.UpdateClip(item);
        MarkSaved();
        RefreshAllViews();

        var shortName = TruncateForToast(item.HasTitle ? item.Title : item.PreviewText);
        _undoService.Push(new UndoAction
        {
            Kind = UndoKind.ArchiveClip,
            Message = $"已归档剪贴板“{shortName}”",
            UndoCallback = () =>
            {
                item.IsArchived = false;
                item.ArchivedAt = null;
                _db.UpdateClip(item);
                MarkSaved();
                RefreshAllViews();
            }
        });
    }

    public void RestoreClip(ClipItem item)
    {
        if (!item.IsArchived) return;

        item.IsArchived = false;
        item.ArchivedAt = null;
        item.LastUsedAt = DateTime.Now;
        _db.UpdateClip(item);
        MarkSaved();
        RefreshAllViews();
        ShowFlash("已还原剪贴板记录");
    }

    public void DeleteClip(ClipItem item)
    {
        if (!_allClips.Remove(item)) return;

        RefreshAllViews();
        var shortName = TruncateForToast(item.HasTitle ? item.Title : item.PreviewText);

        _undoService.Push(new UndoAction
        {
            Kind = UndoKind.DeleteClip,
            Message = $"已删除剪贴板“{shortName}”",
            UndoCallback = () =>
            {
                if (!_allClips.Contains(item))
                    _allClips.Add(item);
                RefreshAllViews();
            },
            CommitCallback = () =>
            {
                _db.DeleteClipPermanent(item.Id, item.ImagePath);
                MarkSaved();
            }
        });
    }

    public void OpenClipLink(ClipItem item)
    {
        if (!item.IsLink || string.IsNullOrWhiteSpace(item.Content)) return;
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = item.Content.Trim(),
                UseShellExecute = true
            });
        }
        catch { }
    }

    public void ToggleClipSelected(ClipItem item)
    {
        item.IsSelected = !item.IsSelected;
        _lastSelectedClipId = item.Id;
        NotifyClipSelectionChanged();
    }

    public void SelectClipWithShift(ClipItem target, bool keepExisting = false)
    {
        var targetIndex = VisibleClips.IndexOf(target);
        if (targetIndex < 0) return;

        var anchorIndex = 0;
        if (_lastSelectedClipId.HasValue)
        {
            for (var i = 0; i < VisibleClips.Count; i++)
            {
                if (VisibleClips[i].Id == _lastSelectedClipId.Value)
                {
                    anchorIndex = i;
                    break;
                }
            }
        }

        var start = Math.Min(anchorIndex, targetIndex);
        var end = Math.Max(anchorIndex, targetIndex);

        if (!keepExisting)
        {
            foreach (var c in VisibleClips)
                c.IsSelected = false;
        }

        for (var i = start; i <= end; i++)
            VisibleClips[i].IsSelected = true;

        NotifyClipSelectionChanged();
    }

    public void ToggleSelectAllVisibleClips()
    {
        var shouldSelectAll = !AllVisibleClipsSelected;
        foreach (var c in VisibleClips)
            c.IsSelected = shouldSelectAll;
        NotifyClipSelectionChanged();
    }

    public void ClearClipSelection()
    {
        foreach (var c in _allClips)
            c.IsSelected = false;
        NotifyClipSelectionChanged();
    }

    public void ArchiveSelectedClips()
    {
        var targets = VisibleClips.Where(c => c.IsSelected).ToList();
        if (targets.Count == 0) return;

        var now = DateTime.Now;
        foreach (var c in targets)
        {
            c.IsSelected = false;
            c.IsArchived = true;
            c.ArchivedAt = now;
            _db.UpdateClip(c);
        }

        _isClipSelectMode = false;
        OnPropertyChanged(nameof(IsClipSelectMode));
        MarkSaved();
        RefreshAllViews();
        NotifyClipSelectionChanged();

        _undoService.Push(new UndoAction
        {
            Kind = UndoKind.ArchiveClip,
            Message = $"已归档 {targets.Count} 条剪贴板记录",
            UndoCallback = () =>
            {
                foreach (var c in targets)
                {
                    c.IsArchived = false;
                    c.ArchivedAt = null;
                    _db.UpdateClip(c);
                }
                MarkSaved();
                RefreshAllViews();
            }
        });
    }

    public void DeleteSelectedClips()
    {
        var targets = VisibleClips.Where(c => c.IsSelected).ToList();
        if (targets.Count == 0) return;

        foreach (var c in targets)
        {
            c.IsSelected = false;
            _allClips.Remove(c);
        }

        _isClipSelectMode = false;
        OnPropertyChanged(nameof(IsClipSelectMode));
        RefreshAllViews();
        NotifyClipSelectionChanged();

        _undoService.Push(new UndoAction
        {
            Kind = UndoKind.DeleteClip,
            Message = $"已删除 {targets.Count} 条剪贴板记录",
            UndoCallback = () =>
            {
                foreach (var c in targets)
                {
                    if (!_allClips.Contains(c))
                        _allClips.Add(c);
                }
                RefreshAllViews();
            },
            CommitCallback = () =>
            {
                foreach (var c in targets)
                    _db.DeleteClipPermanent(c.Id, c.ImagePath);
                MarkSaved();
            }
        });
    }

    private void NotifyClipSelectionChanged()
    {
        OnPropertyChanged(nameof(SelectedClipCount));
        OnPropertyChanged(nameof(HasSelectedClips));
        OnPropertyChanged(nameof(AllVisibleClipsSelected));
        OnPropertyChanged(nameof(ClipSelectAllLabel));
    }

    public void ClearArchive()
    {
        var archivedTodos = _allTodos.Where(t => t.IsArchived).ToList();
        var archivedClips = _allClips.Where(c => c.IsArchived).ToList();
        var total = archivedTodos.Count + archivedClips.Count;
        if (total == 0) return;

        foreach (var t in archivedTodos) _allTodos.Remove(t);
        foreach (var c in archivedClips) _allClips.Remove(c);
        RefreshAllViews();

        _undoService.Push(new UndoAction
        {
            Kind = UndoKind.ClearArchive,
            Message = $"已清空 {total} 条归档记录",
            UndoCallback = () =>
            {
                foreach (var t in archivedTodos)
                {
                    if (!_allTodos.Contains(t)) _allTodos.Add(t);
                }
                foreach (var c in archivedClips)
                {
                    if (!_allClips.Contains(c)) _allClips.Add(c);
                }
                RefreshAllViews();
            },
            CommitCallback = () =>
            {
                foreach (var t in archivedTodos) _db.DeleteTodoPermanent(t.Id);
                foreach (var c in archivedClips) _db.DeleteClipPermanent(c.Id, c.ImagePath);
                MarkSaved();
            }
        });
    }

    public void HandleExternalDrop(string? droppedText, string[]? droppedFiles)
    {
        var added = 0;

        if (droppedFiles is { Length: > 0 })
        {
            foreach (var file in droppedFiles)
            {
                var ext = Path.GetExtension(file).ToLowerInvariant();
                if (ext is ".png" or ".jpg" or ".jpeg" or ".bmp" or ".webp")
                {
                    var clip = _clipboardService?.CreateClipFromImageFile(file);
                    if (clip is not null)
                    {
                        HandleCapturedClip(clip);
                        added++;
                    }
                }
                else
                {
                    AddTodoFromInput(Path.GetFileName(file) + "\n" + file);
                    added++;
                }
            }
        }
        else if (!string.IsNullOrWhiteSpace(droppedText))
        {
            if (ActiveTab == AppTab.Clipboard)
            {
                var clip = _clipboardService?.CreateClipFromText(droppedText);
                if (clip is not null)
                {
                    HandleCapturedClip(clip);
                    added++;
                }
            }
            else
            {
                if (AddTodoFromInput(droppedText) is not null)
                    added++;
            }
        }

        if (added > 0)
            ShowFlash($"已拖入保存 {added} 项");
    }

    #endregion

    #region Filtering, Views & Persistence

    private void LoadInitialData()
    {
        _allCategories.Clear();
        _allCategories.AddRange(_db.GetAllCategories());

        _allTags.Clear();
        _allTags.AddRange(_db.GetAllTags());

        _allTodos.Clear();
        _allTodos.AddRange(_db.GetAllTodos());

        // Hydrate categories, fold states, and sync any existing inline #tags into TagLibrary
        foreach (var todo in _allTodos)
        {
            todo.IsEffectivelyFolded = todo.IsFolded;
            HydrateTodoCategory(todo);
            foreach (var tagName in todo.Tags)
                EnsureTagInLibrary(tagName);
            HydrateTodoTags(todo);
        }

        _allClips.Clear();
        _allClips.AddRange(_db.GetAllClips());

        // Always start cleanly on the "全部" category bar
        _selectedCategoryId = null;
        RefreshAllViews();
    }

    private void HydrateTodoCategory(TodoItem todo)
    {
        if (todo.CategoryId.HasValue)
        {
            var cat = _allCategories.FirstOrDefault(c => c.Id == todo.CategoryId.Value);
            if (cat is not null)
            {
                todo.CategoryName = cat.Name;
                todo.CategoryColorHex = cat.ColorHex;
                return;
            }
        }
        todo.CategoryName = string.Empty;
        todo.CategoryColorHex = "#007AFF";
    }

    private void HydrateTodoTags(TodoItem todo)
    {
        var tags = todo.Tags;
        if (tags.Count == 0)
        {
            todo.DisplayTags = Array.Empty<TagBadge>();
            return;
        }

        var badges = new List<TagBadge>(tags.Count);
        foreach (var name in tags)
        {
            var match = _allTags.FirstOrDefault(t => t.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            badges.Add(new TagBadge(name, match?.ColorHex ?? "#007AFF"));
        }
        todo.DisplayTags = badges;
    }

    public void RefreshAllViews()
    {
        RefreshCategoriesAndTags();
        RefreshTodoViews();
        RefreshClipViews();
        RefreshArchiveViews();
        NotifyCounters();
    }

    private void RefreshCategoriesAndTags()
    {
        foreach (var cat in _allCategories)
        {
            cat.ActiveCount = _allTodos.Count(t => !t.IsArchived && !t.IsDone && t.CategoryId == cat.Id);
            cat.IsSelected = _selectedCategoryId.HasValue && _selectedCategoryId.Value == cat.Id;
        }
        SyncCollection(Categories, _allCategories.OrderBy(c => c.SortOrder).ThenBy(c => c.Id));

        foreach (var tag in _allTags)
        {
            tag.TodoCount = _allTodos.Count(t => !t.IsArchived &&
                t.Tags.Any(x => x.Equals(tag.Name, StringComparison.OrdinalIgnoreCase)));
        }
        SyncCollection(TagLibrary, _allTags);

        foreach (var todo in _allTodos)
            HydrateTodoTags(todo);

        OnPropertyChanged(nameof(HasAnyTags));
        OnPropertyChanged(nameof(HasCheckedTags));
        OnPropertyChanged(nameof(CheckedTagCount));
        OnPropertyChanged(nameof(BrushHintText));
        OnPropertyChanged(nameof(BrushReadyToPaint));
        OnPropertyChanged(nameof(IsAllCategorySelected));
        OnPropertyChanged(nameof(SelectedCategoryName));
    }

    private void RefreshTodoViews()
    {
        var q = _searchQuery.Trim();
        // While Tag Brush mode is active, temporarily show ALL todos in the current category so user can sweep tags onto any item!
        var checkedTags = _isTagBrushActive
            ? null
            : _allTags.Where(t => t.IsChecked).Select(t => t.Name).ToList();

        var activeQuery = _allTodos
            .Where(t => !t.IsArchived && !t.IsDone)
            .Where(t => MatchesTodoFilter(t, q, _selectedCategoryId, checkedTags));

        var completedQuery = _allTodos
            .Where(t => !t.IsArchived && t.IsDone)
            .Where(t => MatchesTodoFilter(t, q, _selectedCategoryId, checkedTags));

        if (_todoFilter == TodoFilter.Pinned)
        {
            activeQuery = activeQuery.Where(t => t.IsPinned);
            completedQuery = completedQuery.Where(t => t.IsPinned);
        }
        else if (_todoFilter == TodoFilter.Active)
        {
            completedQuery = Enumerable.Empty<TodoItem>();
        }
        else if (_todoFilter == TodoFilter.Completed)
        {
            activeQuery = Enumerable.Empty<TodoItem>();
        }

        SyncCollection(VisibleActiveTodos,
            activeQuery.OrderByDescending(t => t.IsPinned).ThenBy(t => t.SortOrder).ThenByDescending(t => t.Id));

        NotifyTodoSelectionChanged();

        SyncCollection(VisibleCompletedTodos,
            completedQuery.OrderByDescending(t => t.CompletedAt ?? t.UpdatedAt));

        OnPropertyChanged(nameof(HasCompletedTodos));
        OnPropertyChanged(nameof(IsTodoEmpty));
        OnPropertyChanged(nameof(MiniSummaryText));
    }

    private void RefreshClipViews()
    {
        var q = _searchQuery.Trim();

        var query = _allClips
            .Where(c => !c.IsArchived)
            .Where(c => MatchesClipSearch(c, q));

        query = _clipFilter switch
        {
            ClipFilter.Pinned => query.Where(c => c.IsPinned),
            ClipFilter.Text => query.Where(c => c.ClipType == ClipType.Text),
            ClipFilter.Link => query.Where(c => c.ClipType == ClipType.Link),
            ClipFilter.Image => query.Where(c => c.ClipType == ClipType.Image),
            _ => query
        };

        SyncCollection(VisibleClips,
            query.OrderByDescending(c => c.IsPinned).ThenByDescending(c => c.LastUsedAt).ThenByDescending(c => c.Id));

        NotifyClipSelectionChanged();
        OnPropertyChanged(nameof(IsClipEmpty));
    }

    private void RefreshArchiveViews()
    {
        var q = _searchQuery.Trim();

        var todos = _archiveFilter == ArchiveFilter.Clipboard
            ? Enumerable.Empty<TodoItem>()
            : _allTodos
                .Where(t => t.IsArchived)
                .Where(t => MatchesTodoFilter(t, q, null, null))
                .OrderByDescending(t => t.ArchivedAt ?? t.UpdatedAt);

        var clips = _archiveFilter == ArchiveFilter.Todos
            ? Enumerable.Empty<ClipItem>()
            : _allClips
                .Where(c => c.IsArchived)
                .Where(c => MatchesClipSearch(c, q))
                .OrderByDescending(c => c.ArchivedAt ?? c.LastUsedAt);

        SyncCollection(VisibleArchivedTodos, todos);
        SyncCollection(VisibleArchivedClips, clips);

        OnPropertyChanged(nameof(ShowArchivedTodosSection));
        OnPropertyChanged(nameof(ShowArchivedClipsSection));
        OnPropertyChanged(nameof(IsArchiveEmpty));
    }

    private void NotifyCounters()
    {
        OnPropertyChanged(nameof(ActiveTodoCount));
        OnPropertyChanged(nameof(CompletedTodoCount));
        OnPropertyChanged(nameof(ClipCount));
        OnPropertyChanged(nameof(ArchiveCount));
        OnPropertyChanged(nameof(MiniSummaryText));
    }

    private static bool MatchesTodoFilter(TodoItem t, string query, long? categoryId, List<string>? checkedTags)
    {
        if (categoryId.HasValue && t.CategoryId != categoryId.Value)
            return false;

        if (checkedTags is { Count: > 0 })
        {
            var matchedAnyTag = checkedTags.Any(ct =>
                t.Tags.Any(x => x.Equals(ct, StringComparison.OrdinalIgnoreCase)));
            if (!matchedAnyTag)
                return false;
        }

        if (string.IsNullOrEmpty(query))
            return true;

        var tokens = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        foreach (var token in tokens)
        {
            var hit = t.Content.Contains(token, StringComparison.OrdinalIgnoreCase)
                      || t.Note.Contains(token, StringComparison.OrdinalIgnoreCase)
                      || t.CategoryName.Contains(token, StringComparison.OrdinalIgnoreCase)
                      || t.TagsRaw.Contains(token.TrimStart('#'), StringComparison.OrdinalIgnoreCase);
            if (!hit) return false;
        }
        return true;
    }

    private static bool MatchesClipSearch(ClipItem c, string query)
    {
        if (string.IsNullOrEmpty(query))
            return true;

        var tokens = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        foreach (var token in tokens)
        {
            var hit = c.Content.Contains(token, StringComparison.OrdinalIgnoreCase)
                      || c.Title.Contains(token, StringComparison.OrdinalIgnoreCase)
                      || (c.IsImage && ("图片".Contains(token, StringComparison.OrdinalIgnoreCase) || "image".Contains(token, StringComparison.OrdinalIgnoreCase)))
                      || (c.IsLink && ("链接".Contains(token, StringComparison.OrdinalIgnoreCase) || "url".Contains(token, StringComparison.OrdinalIgnoreCase)));
            if (!hit) return false;
        }
        return true;
    }

    private static void SyncCollection<T>(ObservableCollection<T> target, IEnumerable<T> source)
    {
        target.Clear();
        foreach (var item in source)
            target.Add(item);
    }

    public void UpdateWindowBounds(double left, double top, double width, double height)
    {
        Settings.WindowLeft = left;
        Settings.WindowTop = top;
        Settings.WindowWidth = width;
        Settings.WindowHeight = height;
        if (!IsCollapsed && height >= 200)
        {
            Settings.ExpandedHeight = height;
        }
        ScheduleSettingsSave();
    }

    public void ScheduleSettingsSave()
    {
        if (_settingsSaveTimer is not null)
        {
            _settingsSaveTimer.Stop();
            _settingsSaveTimer.Start();
        }
        else
        {
            FlushSettings();
        }
    }

    public void FlushSettings()
    {
        _settingsSaveTimer?.Stop();
        _db.SaveSettings(Settings);
        MarkSaved();
    }

    public void FlushAllOnExit()
    {
        _undoService.FlushPending();
        FlushSettings();
    }

    private void MarkSaved()
    {
        SaveStatusText = $"已保存 · {DateTime.Now:HH:mm}";
    }

    public void ShowFlash(string message)
    {
        FlashMessage = message;
        if (_flashTimer is not null)
        {
            _flashTimer.Stop();
            _flashTimer.Start();
        }
    }

    private void OnUndoStateChanged()
    {
        OnPropertyChanged(nameof(IsUndoVisible));
        OnPropertyChanged(nameof(UndoMessage));
        OnPropertyChanged(nameof(UndoRemainingRatio));
        OnPropertyChanged(nameof(UndoRemainingSeconds));
        OnPropertyChanged(nameof(UndoButtonLabel));
    }

    private static string TruncateForToast(string text)
    {
        var single = text.Replace("\r", " ").Replace("\n", " ").Trim();
        return single.Length > 18 ? single[..18] + "…" : single;
    }

    public void Dispose()
    {
        FlushAllOnExit();
        _undoService.StateChanged -= OnUndoStateChanged;
        if (_clipboardService is not null)
            _clipboardService.ClipCaptured -= HandleCapturedClip;
        _settingsSaveTimer?.Stop();
        _flashTimer?.Stop();
    }

    #endregion
}
