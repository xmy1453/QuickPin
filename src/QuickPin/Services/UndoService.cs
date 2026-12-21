using System;
using System.Windows.Threading;
using QuickPin.Models;

namespace QuickPin.Services;

public sealed class UndoService : IDisposable
{
    private readonly DispatcherTimer? _timer;
    private UndoAction? _activeAction;

    public UndoAction? ActiveAction => _activeAction;
    public bool HasActiveUndo => _activeAction is not null;
    public double RemainingRatio { get; private set; }
    public int RemainingSeconds { get; private set; }

    public event Action? StateChanged;

    public UndoService(bool enableUiTimer = true)
    {
        if (enableUiTimer)
        {
            _timer = new DispatcherTimer(DispatcherPriority.Normal)
            {
                Interval = TimeSpan.FromMilliseconds(33)
            };
            _timer.Tick += OnTimerTick;
        }
    }

    public void Push(UndoAction action)
    {
        // Commit any previous pending destructive action immediately before starting a new 3s window
        CommitPendingWithoutNotify();

        _activeAction = action;
        RemainingRatio = 1.0;
        RemainingSeconds = Math.Max(1, (int)Math.Ceiling(action.Duration.TotalSeconds));
        _timer?.Start();
        StateChanged?.Invoke();
    }

    public bool Undo()
    {
        if (_activeAction is null)
            return false;

        var action = _activeAction;
        _activeAction = null;
        _timer?.Stop();
        RemainingRatio = 0;
        RemainingSeconds = 0;

        action.UndoCallback.Invoke();
        StateChanged?.Invoke();
        return true;
    }

    public void DismissAndCommit()
    {
        if (_activeAction is null)
            return;

        CommitPendingWithoutNotify();
        StateChanged?.Invoke();
    }

    public void FlushPending()
    {
        CommitPendingWithoutNotify();
    }

    /// <summary>
    /// Allows deterministic testing of timer expiration without waiting on real wall clock.
    /// </summary>
    public void AdvanceForTesting(DateTime simulatedUtcNow)
    {
        EvaluateElapsed(simulatedUtcNow);
    }

    private void OnTimerTick(object? sender, EventArgs e)
    {
        EvaluateElapsed(DateTime.UtcNow);
    }

    private void EvaluateElapsed(DateTime utcNow)
    {
        if (_activeAction is null)
        {
            _timer?.Stop();
            return;
        }

        var elapsed = utcNow - _activeAction.CreatedAt;
        var total = _activeAction.Duration;

        if (elapsed >= total)
        {
            CommitPendingWithoutNotify();
            StateChanged?.Invoke();
            return;
        }

        var remaining = total - elapsed;
        RemainingRatio = Math.Clamp(remaining.TotalMilliseconds / total.TotalMilliseconds, 0.0, 1.0);
        RemainingSeconds = Math.Max(1, (int)Math.Ceiling(remaining.TotalSeconds));
        StateChanged?.Invoke();
    }

    private void CommitPendingWithoutNotify()
    {
        if (_activeAction is null)
            return;

        var pending = _activeAction;
        _activeAction = null;
        _timer?.Stop();
        RemainingRatio = 0;
        RemainingSeconds = 0;
        pending.CommitCallback?.Invoke();
    }

    public void Dispose()
    {
        FlushPending();
        if (_timer is not null)
        {
            _timer.Stop();
            _timer.Tick -= OnTimerTick;
        }
    }
}
