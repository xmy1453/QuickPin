namespace QuickPin.Models;

public enum AppTab
{
    Todos = 0,
    Clipboard = 1,
    Archive = 2
}

public enum ThemeMode
{
    System = 0,
    Light = 1,
    Dark = 2
}

public enum TodoFilter
{
    All = 0,
    Active = 1,
    Pinned = 2,
    Completed = 3
}

public enum ClipType
{
    Text = 0,
    Link = 1,
    Image = 2
}

public enum ClipFilter
{
    All = 0,
    Pinned = 1,
    Text = 2,
    Link = 3,
    Image = 4
}

public enum ArchiveFilter
{
    All = 0,
    Todos = 1,
    Clipboard = 2
}

public enum DockEdge
{
    None = 0,
    Left = 1,
    Right = 2,
    Top = 3
}

public enum UndoKind
{
    ArchiveTodo,
    DeleteTodo,
    ArchiveCompletedTodos,
    ArchiveClip,
    DeleteClip,
    ClearArchive,
    DeleteCategory,
    DeleteTag
}
