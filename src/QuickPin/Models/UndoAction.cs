using System;

namespace QuickPin.Models;

public sealed class UndoAction
{
    public required UndoKind Kind { get; init; }
    public required string Message { get; init; }
    public required Action UndoCallback { get; init; }
    public Action? CommitCallback { get; init; }
    public DateTime CreatedAt { get; init; } = DateTime.UtcNow;
    public TimeSpan Duration { get; init; } = TimeSpan.FromSeconds(3);
}
