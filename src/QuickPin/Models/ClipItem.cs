using System;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace QuickPin.Models;

public sealed class ClipItem : INotifyPropertyChanged
{
    private string _content = string.Empty;
    private string _title = string.Empty;
    private bool _isPinned;
    private bool _isArchived;
    private int _useCount = 1;
    private DateTime _lastUsedAt = DateTime.Now;
    private DateTime? _archivedAt;
    private bool _isEditingTitle;
    private bool _isSelected;

    public long Id { get; set; }

    public ClipType ClipType { get; set; } = ClipType.Text;

    public string Content
    {
        get => _content;
        set
        {
            if (_content != value)
            {
                _content = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(PreviewText));
            }
        }
    }

    public string ContentHash { get; set; } = string.Empty;

    public string ImagePath { get; set; } = string.Empty;

    public int ImageWidth { get; set; }

    public int ImageHeight { get; set; }

    public string Title
    {
        get => _title;
        set
        {
            if (_title != value)
            {
                _title = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(HasTitle));
            }
        }
    }

    public bool HasTitle => !string.IsNullOrWhiteSpace(_title);

    public bool IsImage => ClipType == ClipType.Image;

    public bool IsLink => ClipType == ClipType.Link;

    public string PreviewText
    {
        get
        {
            if (ClipType == ClipType.Image)
            {
                return ImageWidth > 0 && ImageHeight > 0
                    ? $"图片截图 ({ImageWidth} × {ImageHeight})"
                    : "剪贴板图片";
            }

            if (string.IsNullOrEmpty(_content))
                return string.Empty;

            var normalized = _content.Replace("\r\n", "\n").Replace("\r", "\n").Trim();
            return normalized.Length > 260 ? normalized[..260] + "…" : normalized;
        }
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

    public int UseCount
    {
        get => _useCount;
        set { if (_useCount != value) { _useCount = value; OnPropertyChanged(); } }
    }

    public DateTime CreatedAt { get; set; } = DateTime.Now;

    public DateTime LastUsedAt
    {
        get => _lastUsedAt;
        set { if (_lastUsedAt != value) { _lastUsedAt = value; OnPropertyChanged(); } }
    }

    public DateTime? ArchivedAt
    {
        get => _archivedAt;
        set { if (_archivedAt != value) { _archivedAt = value; OnPropertyChanged(); } }
    }

    public bool IsEditingTitle
    {
        get => _isEditingTitle;
        set { if (_isEditingTitle != value) { _isEditingTitle = value; OnPropertyChanged(); } }
    }

    public bool IsSelected
    {
        get => _isSelected;
        set { if (_isSelected != value) { _isSelected = value; OnPropertyChanged(); } }
    }

    public ClipItem Clone() => new()
    {
        Id = Id,
        ClipType = ClipType,
        Content = Content,
        ContentHash = ContentHash,
        ImagePath = ImagePath,
        ImageWidth = ImageWidth,
        ImageHeight = ImageHeight,
        Title = Title,
        IsPinned = IsPinned,
        IsArchived = IsArchived,
        UseCount = UseCount,
        CreatedAt = CreatedAt,
        LastUsedAt = LastUsedAt,
        ArchivedAt = ArchivedAt
    };

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
