using System;
using System.Linq;
using System.Windows;
using Microsoft.Win32;
using ThemeMode = QuickPin.Models.ThemeMode;

namespace QuickPin.Services;

public sealed class ThemeService : IDisposable
{
    private const string LightThemeUri = "Themes/Light.xaml";
    private const string DarkThemeUri = "Themes/Dark.xaml";

    private ThemeMode _mode = ThemeMode.System;
    private bool _isCurrentlyDark;
    private bool _subscribed;

    public ThemeMode CurrentMode => _mode;
    public bool IsCurrentlyDark => _isCurrentlyDark;

    public event Action<bool>? EffectiveThemeChanged;

    public ThemeService()
    {
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        _subscribed = true;
    }

    public void ApplyTheme(ThemeMode mode)
    {
        _mode = mode;
        var useDark = mode switch
        {
            ThemeMode.Dark => true,
            ThemeMode.Light => false,
            _ => IsSystemDarkMode()
        };

        ApplyEffectiveTheme(useDark);
    }

    public static bool IsSystemDarkMode()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            if (key?.GetValue("AppsUseLightTheme") is int value)
            {
                return value == 0;
            }
        }
        catch
        {
            // Default to light theme if registry unavailable
        }
        return false;
    }

    private void OnUserPreferenceChanged(object? sender, UserPreferenceChangedEventArgs e)
    {
        if (_mode != ThemeMode.System)
            return;

        if (e.Category is UserPreferenceCategory.General or UserPreferenceCategory.Color)
        {
            var app = Application.Current;
            if (app is null) return;

            app.Dispatcher.BeginInvoke(() =>
            {
                ApplyEffectiveTheme(IsSystemDarkMode());
            });
        }
    }

    private void ApplyEffectiveTheme(bool useDark)
    {
        _isCurrentlyDark = useDark;
        var app = Application.Current;
        if (app is null) return;

        var targetUri = new Uri(useDark ? DarkThemeUri : LightThemeUri, UriKind.Relative);
        var dictionaries = app.Resources.MergedDictionaries;

        var existingTheme = dictionaries.FirstOrDefault(d =>
            d.Source is not null &&
            (d.Source.OriginalString.EndsWith("Light.xaml", StringComparison.OrdinalIgnoreCase) ||
             d.Source.OriginalString.EndsWith("Dark.xaml", StringComparison.OrdinalIgnoreCase)));

        var newDict = new ResourceDictionary { Source = targetUri };

        if (existingTheme is not null)
        {
            var index = dictionaries.IndexOf(existingTheme);
            dictionaries[index] = newDict;
        }
        else
        {
            dictionaries.Insert(0, newDict);
        }

        EffectiveThemeChanged?.Invoke(useDark);
    }

    public void Dispose()
    {
        if (_subscribed)
        {
            SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
            _subscribed = false;
        }
    }
}
