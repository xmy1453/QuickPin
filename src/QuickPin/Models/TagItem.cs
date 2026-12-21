using System;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace QuickPin.Models;

public sealed class TagItem : INotifyPropertyChanged
{
    private string _name = string.Empty;
    private string _colorHex = "#007AFF";
    private bool _isChecked;
    private int _todoCount;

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

    public DateTime CreatedAt { get; set; } = DateTime.Now;

    /// <summary>
    /// Whether this tag is checked in the quick-filter bar (or pre-selected in tag picker).
    /// </summary>
    public bool IsChecked
    {
        get => _isChecked;
        set { if (_isChecked != value) { _isChecked = value; OnPropertyChanged(); } }
    }

    public int TodoCount
    {
        get => _todoCount;
        set { if (_todoCount != value) { _todoCount = value; OnPropertyChanged(); } }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
