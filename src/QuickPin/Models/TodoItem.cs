using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;

namespace QuickPin.Models;

public sealed record TagBadge(string Name, string ColorHex);

public sealed class TodoItem : INotifyPropertyChanged
{
    private string _content = string.Empty;
    private string _shortTitle = string.Empty;
    private string _note = string.Empty;
    private bool _isDone;
    private bool _isPinned;
    private bool _isArchived;
    private int _priority; // 0 = normal, 1 = high
    private long? _categoryId;
    private string _categoryName = string.Empty;
    private string _categoryColorHex = "#007AFF";
    private string _tagsRaw = string.Empty;
    private IReadOnlyList<TagBadge> _displayTags = Array.Empty<TagBadge>();
    private double _sortOrder;
    private DateTime _updatedAt = DateTime.Now;
    private DateTime? _completedAt;
    private DateTime? _archivedAt;
    private bool _isEditing;
    private bool _isFolded;
    private bool _isEffectivelyFolded;
    private bool _isDragging;
    private bool _isSelected;

    public long Id { get; set; }

    public string Content
    {
        get => _content;
        set
        {
            if (_content != value)
            {
                _content = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(DisplayShortTitle));
            }
        }
    }

    /// <summary>
    /// Optional user-customized short summary shown when folded into 1-line mode.
    /// When empty, <see cref="DisplayShortTitle"/> auto-generates a concise summary from <see cref="Content"/>.
    /// </summary>
    public string ShortTitle
    {
        get => _shortTitle;
        set
        {
            if (_shortTitle != value)
            {
                _shortTitle = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(HasCustomShortTitle));
                OnPropertyChanged(nameof(DisplayShortTitle));
            }
        }
    }

    public bool HasCustomShortTitle => !string.IsNullOrWhiteSpace(_shortTitle);

    public string DisplayShortTitle =>
        !string.IsNullOrWhiteSpace(_shortTitle)
            ? _shortTitle.Trim()
            : GenerateAutoShortTitle(_content);

    public static string GenerateAutoShortTitle(string content)
    {
        if (string.IsNullOrWhiteSpace(content))
            return string.Empty;

        var single = content.Replace("\r\n", " ").Replace("\r", " ").Replace("\n", " ").Trim();
        while (single.Contains("  "))
            single = single.Replace("  ", " ");

        // Prefer a natural short leading clause if within a tidy length
        var sepIndex = single.IndexOfAny(['，', '。', '；', '：', '—', ';']);
        if (sepIndex >= 4 && sepIndex <= 18)
        {
            return single[..sepIndex].Trim() + (sepIndex < single.Length - 1 ? "…" : string.Empty);
        }

        const int maxLen = 16;
        return single.Length <= maxLen ? single : single[..maxLen].TrimEnd() + "…";
    }

    public string Note
    {
        get => _note;
        set { if (_note != value) { _note = value; OnPropertyChanged(); OnPropertyChanged(nameof(HasNote)); } }
    }

    public bool HasNote => !string.IsNullOrWhiteSpace(_note);

    public bool IsDone
    {
        get => _isDone;
        set { if (_isDone != value) { _isDone = value; OnPropertyChanged(); } }
    }

    public bool IsPinned
    {
        get => _isPinned;
        set { if (_isPinned != value) { _isPinned = value; OnPropertyChanged(); } }
    }

    public bool IsArchived
    {
        get => _isArchived;
        set { if (_isArchived != value) { _isArchived = value; OnPropertyChanged(); } }
    }

    public int Priority
    {
        get => _priority;
        set { if (_priority != value) { _priority = value; OnPropertyChanged(); OnPropertyChanged(nameof(IsHighPriority)); } }
    }

    public bool IsHighPriority => _priority > 0;

    public long? CategoryId
    {
        get => _categoryId;
        set { if (_categoryId != value) { _categoryId = value; OnPropertyChanged(); OnPropertyChanged(nameof(HasCategory)); } }
    }

    public bool HasCategory => _categoryId.HasValue && !string.IsNullOrWhiteSpace(_categoryName);

    public string CategoryName
    {
        get => _categoryName;
        set { if (_categoryName != value) { _categoryName = value; OnPropertyChanged(); OnPropertyChanged(nameof(HasCategory)); } }
    }

    public string CategoryColorHex
    {
        get => _categoryColorHex;
        set { if (_categoryColorHex != value) { _categoryColorHex = value; OnPropertyChanged(); } }
    }

    public string TagsRaw
    {
        get => _tagsRaw;
        set
        {
            if (_tagsRaw != value)
            {
                _tagsRaw = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(Tags));
                OnPropertyChanged(nameof(HasTags));
            }
        }
    }

    public IReadOnlyList<string> Tags =>
        string.IsNullOrWhiteSpace(_tagsRaw)
            ? Array.Empty<string>()
            : _tagsRaw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    public bool HasTags => Tags.Count > 0;

    /// <summary>
    /// Hydrated tag badges carrying each tag's custom color from TagLibrary.
    /// Used for compact color dots beside todos and full colored tag chips when expanded.
    /// </summary>
    public IReadOnlyList<TagBadge> DisplayTags
    {
        get => _displayTags;
        set { _displayTags = value; OnPropertyChanged(); OnPropertyChanged(nameof(HasDisplayTags)); }
    }

    public bool HasDisplayTags => _displayTags.Count > 0;

    public double SortOrder
    {
        get => _sortOrder;
        set { if (Math.Abs(_sortOrder - value) > 1e-9) { _sortOrder = value; OnPropertyChanged(); } }
    }

    public DateTime CreatedAt { get; set; } = DateTime.Now;

    public DateTime UpdatedAt
    {
        get => _updatedAt;
        set { if (_updatedAt != value) { _updatedAt = value; OnPropertyChanged(); } }
    }

    public DateTime? CompletedAt
    {
        get => _completedAt;
        set { if (_completedAt != value) { _completedAt = value; OnPropertyChanged(); } }
    }

    public DateTime? ArchivedAt
    {
        get => _archivedAt;
        set { if (_archivedAt != value) { _archivedAt = value; OnPropertyChanged(); } }
    }

    public bool IsEditing
    {
        get => _isEditing;
        set { if (_isEditing != value) { _isEditing = value; OnPropertyChanged(); } }
    }

    /// <summary>
    /// Persisted per-item fold state (folds plan to single compact line).
    /// </summary>
    public bool IsFolded
    {
        get => _isFolded;
        set { if (_isFolded != value) { _isFolded = value; OnPropertyChanged(); } }
    }

    /// <summary>
    /// Effective display fold state combining global 1-line mode and per-item fold toggle.
    /// </summary>
    public bool IsEffectivelyFolded
    {
        get => _isEffectivelyFolded;
        set { if (_isEffectivelyFolded != value) { _isEffectivelyFolded = value; OnPropertyChanged(); } }
    }

    /// <summary>
    /// Visual state while this card is being lifted and dragged like a phone app icon.
    /// </summary>
    public bool IsDragging
    {
        get => _isDragging;
        set { if (_isDragging != value) { _isDragging = value; OnPropertyChanged(); } }
    }

    public bool IsSelected
    {
        get => _isSelected;
        set { if (_isSelected != value) { _isSelected = value; OnPropertyChanged(); } }
    }

    public TodoItem Clone() => new()
    {
        Id = Id,
        Content = Content,
        ShortTitle = ShortTitle,
        Note = Note,
        IsDone = IsDone,
        IsPinned = IsPinned,
        IsArchived = IsArchived,
        Priority = Priority,
        CategoryId = CategoryId,
        CategoryName = CategoryName,
        CategoryColorHex = CategoryColorHex,
        TagsRaw = TagsRaw,
        SortOrder = SortOrder,
        IsFolded = IsFolded,
        CreatedAt = CreatedAt,
        UpdatedAt = UpdatedAt,
        CompletedAt = CompletedAt,
        ArchivedAt = ArchivedAt
    };

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
