namespace QuickPin.Models;

public sealed class AppSettings
{
    public double WindowLeft { get; set; } = double.NaN;
    public double WindowTop { get; set; } = double.NaN;
    public double WindowWidth { get; set; } = 396;
    public double WindowHeight { get; set; } = 580;
    public double ExpandedHeight { get; set; } = 580;
    public double ZoomFactor { get; set; } = 1.0;
    public double Opacity { get; set; } = 0.96;
    public bool IsBlurEnabled { get; set; } = true;
    public double BlurStrength { get; set; } = 0.72;
    public bool IsAlwaysOnTop { get; set; } = true;
    public bool IsCollapsed { get; set; }
    public bool EdgeDockEnabled { get; set; }
    public ThemeMode ThemeMode { get; set; } = ThemeMode.System;
    public AppTab ActiveTab { get; set; } = AppTab.Todos;
    public bool ClipboardListenEnabled { get; set; } = true;
    public int ClipboardMaxHistory { get; set; } = 300;
    public string GlobalHotkey { get; set; } = "Alt+Space";
    public bool LaunchAtStartup { get; set; }
    public bool ShowCompletedExpanded { get; set; } = true;
    public bool GlobalCompactTodos { get; set; }
}
