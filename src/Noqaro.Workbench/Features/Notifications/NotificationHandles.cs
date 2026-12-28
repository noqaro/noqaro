using Noqaro.Extensibility;

namespace Noqaro.Workbench.Notifications;

internal sealed class LiveNotificationHandle(
    NotificationService owner,
    NotificationId id,
    CancellationToken token) : ILiveNotification
{
    private int _finalized;

    public NotificationId Id => id;
    public CancellationToken CancellationToken => token;

    public void Report(string? message = null, double? progress = null)
    {
        if (Volatile.Read(ref _finalized) == 0)
            owner.ReportLive(id, message, progress);
    }

    public void Report(int completed, int total, string? message = null)
    {
        if (Volatile.Read(ref _finalized) != 0)
            return;

        double? ratio = total > 0 ? Math.Clamp((double)completed / total, 0.0, 1.0) : null;
        owner.ReportLive(id, message, ratio);
    }

    public void Complete(string? message = null, params ReadOnlySpan<NotificationAction> actions)
    {
        NotificationService.ValidateActionCount(actions.Length);
        if (Interlocked.Exchange(ref _finalized, 1) == 0)
            owner.CompleteLive(id, message, actions);
    }

    public void Fail(string message, params ReadOnlySpan<NotificationAction> actions)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        NotificationService.ValidateActionCount(actions.Length);
        if (Interlocked.Exchange(ref _finalized, 1) == 0)
            owner.FailLive(id, message, actions);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _finalized, 1) == 0)
            owner.FinalizeDisposedLive(id, token.IsCancellationRequested);
    }
}

internal sealed class ScopedNotifications(
    NotificationService inner,
    ExtensionId owner,
    long generation,
    CancellationToken lifetimeToken) : INotifications
{
    public NotificationId Post(string title, string? message = null, NotificationSeverity severity = NotificationSeverity.Information) =>
        inner.PostCore(title, new NotificationOptions { Message = message, Severity = severity }, owner, generation);

    public NotificationId Post(string title, NotificationOptions options) =>
        inner.PostCore(title, options, owner, generation);

    public Task<NotificationAskResult> AskAsync(
        string title,
        ReadOnlySpan<NotificationChoice> choices,
        string? message = null,
        NotificationSeverity severity = NotificationSeverity.Information,
        CancellationToken ct = default) =>
        inner.AskCoreAsync(title, choices, message, severity, owner, ct, lifetimeToken, generation);

    public ILiveNotification Track(string title, LiveNotificationOptions? options = null) =>
        inner.TrackCore(title, options, owner, lifetimeToken, generation);

    public void Dismiss(NotificationId id) =>
        inner.DismissCore(id, owner);
}
