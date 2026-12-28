using System.Collections.Immutable;
using Noqaro.Extensibility;

namespace Noqaro.Workbench.Notifications;

internal sealed class NotificationEntry
{
    private static readonly TimeSpan MinimumResumedDelay = TimeSpan.FromMilliseconds(500);

    private ITimer? _revealTimer;
    private ITimer? _autoCollapseTimer;
    private TimeSpan _autoCollapseRemaining;
    private DateTimeOffset _autoCollapseStartedAt;

    public ExtensionId? Owner { get; init; }
    public long OwnerGeneration { get; init; }
    public ImmutableArray<NotificationAction> Actions { get; set; } = [];
    public CancellationTokenSource? LiveCancellation { get; set; }
    public TaskCompletionSource<NotificationAskResult>? PromptCompletion { get; init; }
    public required NotificationRecord Record { get; set; }
    public bool IsRevealed { get; set; }

    public void ArmReveal(TimeProvider timeProvider, TimeSpan delay, Action onReveal)
    {
        _revealTimer = timeProvider.CreateTimer(
            static state => ((Action)state!)(),
            onReveal,
            delay,
            Timeout.InfiniteTimeSpan);
    }

    public void ArmAutoCollapse(
        TimeProvider timeProvider,
        TimeSpan delay,
        bool isPaused,
        Action onCollapse,
        ref List<IDisposable>? toDispose)
    {
        if (_autoCollapseTimer is { } previous)
            (toDispose ??= []).Add(previous);

        _autoCollapseRemaining = delay;
        _autoCollapseStartedAt = timeProvider.GetUtcNow();
        var due = isPaused ? Timeout.InfiniteTimeSpan : delay;
        _autoCollapseTimer = timeProvider.CreateTimer(
            static state => ((Action)state!)(),
            onCollapse,
            due,
            Timeout.InfiniteTimeSpan);
    }

    public void SetAutoCollapsePaused(bool paused, DateTimeOffset now)
    {
        if (_autoCollapseTimer is null)
            return;

        if (paused)
        {
            _autoCollapseTimer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            var remaining = _autoCollapseRemaining - (now - _autoCollapseStartedAt);
            _autoCollapseRemaining = remaining > MinimumResumedDelay ? remaining : MinimumResumedDelay;
        }
        else
        {
            _autoCollapseStartedAt = now;
            _autoCollapseTimer.Change(_autoCollapseRemaining, Timeout.InfiniteTimeSpan);
        }
    }

    public void DetachTimers(ref List<IDisposable>? toDispose)
    {
        if (_revealTimer is { } reveal)
        {
            (toDispose ??= []).Add(reveal);
            _revealTimer = null;
        }

        if (_autoCollapseTimer is { } collapse)
        {
            (toDispose ??= []).Add(collapse);
            _autoCollapseTimer = null;
        }
    }

    public void DetachLiveCancellation(ref List<IDisposable>? toDispose)
    {
        if (LiveCancellation is { } cts)
        {
            (toDispose ??= []).Add(cts);
            LiveCancellation = null;
        }
    }

    public void DetachAllResources(ref List<IDisposable>? toDispose)
    {
        DetachTimers(ref toDispose);
        DetachLiveCancellation(ref toDispose);
    }

    public void DisposeOnShutdown()
    {
        PromptCompletion?.TrySetResult(NotificationDismissed.Instance);
        _revealTimer?.Dispose();
        _revealTimer = null;
        _autoCollapseTimer?.Dispose();
        _autoCollapseTimer = null;

        if (LiveCancellation is { } cts)
        {
            LiveCancellation = null;
            try { cts.Cancel(); }
            catch (ObjectDisposedException) { }
            cts.Dispose();
        }
    }
}
