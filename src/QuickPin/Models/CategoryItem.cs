using System;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace QuickPin.Models;

public sealed class CategoryItem : INotifyPropertyChanged
{
    private string _name = string.Empty;
    private string _colorHex = "#007AFF";
    private double _sortOrder;
    private int _activeCount;
    private bool _isSelected;
    private bool _isDropHovered;

    public long Id { get; set; }

    public string Name
    {
        get => _name;
        set { if (_name != value) { _name = value; OnPropertyChanged(); } }
    }

    public string ColorHex
    {
        get => _colorHex;
        set { if (_colorHex != value) { _colorHex = value; OnPropertyChanged(); } }
    }

    public double SortOrder
    {
        get => _sortOrder;
        set { if (Math.Abs(_sortOrder - value) > 1e-9) { _sortOrder = value; OnPropertyChanged(); } }
    }

    public DateTime CreatedAt { get; set; } = DateTime.Now;

    public int ActiveCount
    {
        get => _activeCount;
        set { if (_activeCount != value) { _activeCount = value; OnPropertyChanged(); OnPropertyChanged(nameof(HasActiveCount)); } }
    }

    public bool HasActiveCount => _activeCount > 0;

    public bool IsSelected
    {
        get => _isSelected;
        set { if (_isSelected != value) { _isSelected = value; OnPropertyChanged(); } }
    }

    public bool IsDropHovered
    {
        get => _isDropHovered;
        set { if (_isDropHovered != value) { _isDropHovered = value; OnPropertyChanged(); } }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
