using System.Collections.Immutable;
using System.Globalization;
using Generator.Equals;
using Microsoft.Extensions.Logging;
using Noqaro.Extensibility;
using R3;

namespace Noqaro.Kernel.Notifications;

public enum NotificationIndicatorKind
{
    None = 0,
    Normal = 1,
    Important = 2
}

public sealed record NotificationActionDescriptor(
    string Id,
    string Label,
    bool IsPrimary = false);

public sealed record ActiveLifecycle(
    DateTimeOffset StartedAt,
    double? Progress = null,
    bool IsCancellable = true,
    bool IsCanceling = false);

public sealed record SuggestionLifecycle(
    NotificationSeverity Severity,
    DateTimeOffset CreatedAt,
    bool IsPrompt = false);

public sealed record TimelineLifecycle(
    NotificationSeverity Severity,
    DateTimeOffset OccurredAt,
    DateTimeOffset? StartedAt = null)
{
    public TimeSpan? Duration =>
        StartedAt is { } started && OccurredAt >= started
            ? OccurredAt - started
            : null;
}

public sealed record TransientLifecycle(
    NotificationSeverity Severity,
    DateTimeOffset CreatedAt);

public union NotificationLifecycle(
    ActiveLifecycle,
    SuggestionLifecycle,
    TimelineLifecycle,
    TransientLifecycle);

[Equatable]
public sealed partial record NotificationRecord(
    NotificationId Id,
    string Title,
    NotificationLifecycle Lifecycle,
    string? Message = null,
    ImmutableArray<NotificationActionDescriptor> Actions = default,
    ExtensionId? Owner = null,
    bool IsFloating = true,
    bool IsRead = false)
{
    [OrderedEquality]
    public ImmutableArray<NotificationActionDescriptor> Actions { get; init; } = Actions.IsDefault ? [] : Actions;

    public bool IsActive => Lifecycle.Value is ActiveLifecycle;
    public bool IsSuggestion => Lifecycle.Value is SuggestionLifecycle;
    public bool IsTimeline => Lifecycle.Value is TimelineLifecycle;
    public bool IsTransient => Lifecycle.Value is TransientLifecycle;
    public bool IsPrompt => Lifecycle.Value is SuggestionLifecycle { IsPrompt: true };
}

[Equatable]
public sealed partial record NotificationSnapshot(
    [property: OrderedEquality] ImmutableArray<NotificationRecord> Active,
    [property: OrderedEquality] ImmutableArray<NotificationRecord> Suggestions,
    [property: OrderedEquality] ImmutableArray<NotificationRecord> Timeline,
    [property: OrderedEquality] ImmutableArray<NotificationRecord> Floating,
    NotificationIndicatorKind Indicator,
    bool IsDrawerOpen)
{
    public static NotificationSnapshot Empty { get; } = new(
        [],
        [],
        [],
        [],
        NotificationIndicatorKind.None,
        IsDrawerOpen: false);

    public int DrawerCount => Active.Length + Suggestions.Length + Timeline.Length;
    public bool HasDrawerItems => DrawerCount > 0;
    public bool HasActive => !Active.IsEmpty;
    public bool HasSuggestions => !Suggestions.IsEmpty;
    public bool HasTimeline => !Timeline.IsEmpty;
}

public closed record RelativeTimestampKind;

public sealed record TimestampJustNow : RelativeTimestampKind
{
    public static TimestampJustNow Instance { get; } = new();
}

public sealed record TimestampMinutesAgo(int Minutes) : RelativeTimestampKind;
public sealed record TimestampToday(string ClockHm) : RelativeTimestampKind;
public sealed record TimestampYesterday(string ClockHm) : RelativeTimestampKind;
public sealed record TimestampSameYear(string MonthDayHm) : RelativeTimestampKind;
public sealed record TimestampOlder(string FullDateHm) : RelativeTimestampKind;

public closed record TaskDurationKind;

public sealed record DurationHidden : TaskDurationKind
{
    public static DurationHidden Instance { get; } = new();
}

public sealed record DurationSeconds(int Seconds) : TaskDurationKind;
public sealed record DurationMinutes(int Minutes, int Seconds) : TaskDurationKind;
public sealed record DurationHours(int Hours, int Minutes) : TaskDurationKind;

public static class NotificationTimeRules
{
    public static readonly TimeSpan ActiveElapsedThreshold = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan CompletedDurationThreshold = TimeSpan.FromSeconds(2);

    public static string? FormatActiveElapsed(DateTimeOffset startedAt, DateTimeOffset now)
    {
        var elapsed = now - startedAt;
        if (elapsed < ActiveElapsedThreshold)
            return null;

        var totalSeconds = Math.Max(5, (long)elapsed.TotalSeconds);
        var hours = totalSeconds / 3600;
        var minutes = (totalSeconds % 3600) / 60;
        var seconds = totalSeconds % 60;

        return hours > 0
            ? string.Create(CultureInfo.InvariantCulture, $"{hours}:{minutes:00}:{seconds:00}")
            : string.Create(CultureInfo.InvariantCulture, $"{minutes:00}:{seconds:00}");
    }

    public static TaskDurationKind ClassifyDuration(TimeSpan? duration)
    {
        if (duration is not { } span || span < CompletedDurationThreshold)
            return DurationHidden.Instance;

        var totalSeconds = (int)Math.Round(span.TotalSeconds, MidpointRounding.AwayFromZero);
        if (totalSeconds < 60)
            return new DurationSeconds(Math.Max(2, totalSeconds));

        var totalMinutes = totalSeconds / 60;
        var remSeconds = totalSeconds % 60;
        if (totalMinutes < 60)
            return new DurationMinutes(totalMinutes, remSeconds);

        var hours = totalMinutes / 60;
        var remMinutes = totalMinutes % 60;
        return new DurationHours(hours, remMinutes);
    }

    public static RelativeTimestampKind ClassifyTimestamp(
        DateTimeOffset occurredAt,
        DateTimeOffset now,
        TimeZoneInfo timeZone,
        CultureInfo culture)
    {
        var localOccurred = TimeZoneInfo.ConvertTime(occurredAt, timeZone);
        var localNow = TimeZoneInfo.ConvertTime(now, timeZone);
        var delta = now - occurredAt;

        if (delta < TimeSpan.FromMinutes(1))
            return TimestampJustNow.Instance;

        if (delta < TimeSpan.FromHours(1))
            return new TimestampMinutesAgo(Math.Max(1, (int)delta.TotalMinutes));

        var clockHm = localOccurred.ToString("t", culture);
        var todayDate = localNow.Date;
        var occurredDate = localOccurred.Date;

        if (occurredDate == todayDate)
            return new TimestampToday(clockHm);

        if (occurredDate == todayDate.AddDays(-1))
            return new TimestampYesterday(clockHm);

        if (localOccurred.Year == localNow.Year)
            return new TimestampSameYear(string.Create(culture, $"{localOccurred:m} {clockHm}"));

        return new TimestampOlder(localOccurred.ToString("g", culture));
    }

    public static string FormatLocalClockHms(
        DateTimeOffset instant,
        DateTimeOffset now,
        TimeZoneInfo timeZone,
        CultureInfo culture)
    {
        var local = TimeZoneInfo.ConvertTime(instant, timeZone);
        var today = TimeZoneInfo.ConvertTime(now, timeZone).Date;
        return local.Date == today
            ? local.ToString("T", culture)
            : local.ToString("G", culture);
    }
}

internal static partial class NotificationLog
{
    [LoggerMessage(Level = LogLevel.Debug, Message = "Notification posted ({Severity}, {Display}, Suggestion={IsSuggestion}): {Title}")]
    public static partial void Posted(ILogger logger, NotificationSeverity severity, NotificationDisplay display, bool isSuggestion, string title);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Live activity started: {Title}")]
    public static partial void LiveStarted(ILogger logger, string title);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Live activity failed '{Title}': {Message}")]
    public static partial void LiveFailed(ILogger logger, string title, string message);

    [LoggerMessage(Level = LogLevel.Error, Message = "Notification action '{ActionId}' on '{NotificationId}' faulted")]
    public static partial void ActionFaulted(ILogger logger, Exception exception, string actionId, NotificationId notificationId);
}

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

public sealed class NotificationService : INotifications, IDisposable
{
    public const int DefaultMaxRetainedTimeline = 50;
    public const int DefaultMaxFloating = 3;
    public static readonly TimeSpan DefaultEntranceDebounce = TimeSpan.FromMilliseconds(350);
    public static readonly TimeSpan DefaultLiveCompleteCollapse = TimeSpan.FromSeconds(4.5);

    private readonly ILogger<NotificationService> _logger;
    private readonly TimeProvider _timeProvider;
    private readonly TimeSpan _entranceDebounce;
    private readonly TimeSpan _liveCompleteCollapse;
    private readonly int _maxRetainedTimeline;

    private readonly Lock _gate = new();
    private readonly Dictionary<NotificationId, NotificationEntry> _entries = [];
    private readonly List<NotificationId> _order = [];
    private readonly SynchronizedReactiveProperty<NotificationSnapshot> _snapshot = new(NotificationSnapshot.Empty);
    private readonly FifoPublisher<NotificationSnapshot> _publisher;
    private NotificationSnapshot _currentSnapshot = NotificationSnapshot.Empty;
    private bool _isDrawerOpen;
    private bool _autoCollapsePaused;
    private int _disposed;

    public NotificationService(
        ILogger<NotificationService> logger,
        TimeProvider? timeProvider = null,
        TimeSpan? entranceDebounce = null,
        TimeSpan? liveCompleteCollapse = null,
        int maxRetainedTimeline = DefaultMaxRetainedTimeline)
    {
        _logger = logger;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _entranceDebounce = entranceDebounce ?? DefaultEntranceDebounce;
        _liveCompleteCollapse = liveCompleteCollapse ?? DefaultLiveCompleteCollapse;
        _maxRetainedTimeline = maxRetainedTimeline;
        _publisher = new FifoPublisher<NotificationSnapshot>(_gate, next => _snapshot.Value = next);
    }

    public TimeProvider TimeProvider => _timeProvider;
    public NotificationSnapshot Current => Volatile.Read(ref _currentSnapshot);
    public ReadOnlyReactiveProperty<NotificationSnapshot> Snapshot => _snapshot;

    public INotifications CreateScoped(ExtensionId owner, CancellationToken lifetimeToken) =>
        CreateScoped(owner, generation: 0, lifetimeToken);

    public INotifications CreateScoped(ExtensionId owner, long generation = 0, CancellationToken lifetimeToken = default) =>
        new ScopedNotifications(this, owner, generation, lifetimeToken);

    public void DeactivateOwnerGeneration(ExtensionId owner, long generation)
    {
        if (Volatile.Read(ref _disposed) != 0)
            return;

        List<NotificationId>? activeLiveIds = null;
        List<NotificationId>? promptIds = null;
        var changed = false;
        var shouldDrain = false;

        lock (_gate)
        {
            foreach (var (id, entry) in _entries)
            {
                if (entry.Owner != owner || entry.OwnerGeneration != generation)
                    continue;

                if (entry.LiveCancellation is not null)
                    (activeLiveIds ??= []).Add(id);

                if (entry.PromptCompletion is not null)
                    (promptIds ??= []).Add(id);

                if (!entry.Actions.IsDefaultOrEmpty || !entry.Record.Actions.IsEmpty)
                {
                    entry.Actions = [];
                    entry.Record = entry.Record with { Actions = [] };
                    changed = true;
                }
            }

            if (changed)
                shouldDrain = EnqueueSnapshotLocked();
        }

        if (shouldDrain)
            _publisher.Drain();

        if (activeLiveIds is not null)
        {
            foreach (var id in activeLiveIds)
            {
                Cancel(id);
                FinalizeDisposedLive(id, cancellationRequested: true);
            }
        }

        if (promptIds is not null)
        {
            foreach (var id in promptIds)
            {
                TryCancelPrompt(id);
                Dismiss(id);
            }
        }
    }

    public void SetDrawerOpen(bool isOpen)
    {
        List<IDisposable>? toDispose = null;
        bool shouldDrain;

        lock (_gate)
        {
            if (Volatile.Read(ref _disposed) != 0 || _isDrawerOpen == isOpen)
                return;

            _isDrawerOpen = isOpen;
            if (isOpen)
            {
                for (var i = _order.Count - 1; i >= 0; i--)
                {
                    var id = _order[i];
                    if (!_entries.TryGetValue(id, out var entry))
                        continue;

                    if (entry.Record.IsTransient)
                    {
                        RemoveEntryLocked(id, ref toDispose);
                        continue;
                    }

                    var record = entry.Record;
                    if (record.IsFloating)
                    {
                        record = record with { IsFloating = false };
                        entry.DetachTimers(ref toDispose);
                    }

                    if (!record.IsRead && !record.IsPrompt && (record.IsSuggestion || record.IsTimeline))
                        record = record with { IsRead = true };

                    entry.Record = record;
                }
            }

            shouldDrain = EnqueueSnapshotLocked();
        }

        DisposeAll(toDispose);
        if (shouldDrain)
            _publisher.Drain();
    }

    public void HideFloatingToast(NotificationId id)
    {
        List<IDisposable>? toDispose = null;
        bool shouldDrain;

        lock (_gate)
        {
            if (Volatile.Read(ref _disposed) != 0 || !_entries.TryGetValue(id, out var entry) || !entry.Record.IsFloating)
                return;

            if (entry.Record.IsTransient)
            {
                RemoveEntryLocked(id, ref toDispose);
                shouldDrain = EnqueueSnapshotLocked();
            }
            else
            {
                entry.Record = entry.Record with { IsFloating = false };
                entry.DetachTimers(ref toDispose);
                shouldDrain = EnqueueSnapshotLocked();
            }
        }

        DisposeAll(toDispose);
        if (shouldDrain)
            _publisher.Drain();
    }

    public void ClearTimeline()
    {
        List<IDisposable>? toDispose = null;
        bool shouldDrain = false;

        lock (_gate)
        {
            if (Volatile.Read(ref _disposed) != 0)
                return;

            var removed = false;
            for (var i = _order.Count - 1; i >= 0; i--)
            {
                var id = _order[i];
                if (_entries.TryGetValue(id, out var entry) && entry.Record.IsTimeline)
                {
                    RemoveEntryLocked(id, ref toDispose);
                    removed = true;
                }
            }

            if (removed)
                shouldDrain = EnqueueSnapshotLocked();
        }

        DisposeAll(toDispose);
        if (shouldDrain)
            _publisher.Drain();
    }

    public bool Cancel(NotificationId id)
    {
        CancellationTokenSource? cts;
        bool shouldDrain;

        lock (_gate)
        {
            if (Volatile.Read(ref _disposed) != 0 ||
                !_entries.TryGetValue(id, out var entry) ||
                entry.Record.Lifecycle.Value is not ActiveLifecycle { IsCancellable: true, IsCanceling: false } active)
            {
                return false;
            }

            entry.Record = entry.Record with { Lifecycle = active with { IsCanceling = true } };
            cts = entry.LiveCancellation;
            shouldDrain = EnqueueSnapshotLocked();
        }

        if (shouldDrain)
            _publisher.Drain();

        try { cts?.Cancel(); }
        catch (ObjectDisposedException) { }

        return true;
    }

    public void SetAutoDismissPaused(bool paused)
    {
        lock (_gate)
        {
            if (Volatile.Read(ref _disposed) != 0 || _autoCollapsePaused == paused)
                return;

            _autoCollapsePaused = paused;
            var now = _timeProvider.GetUtcNow();
            foreach (var entry in _entries.Values)
                entry.SetAutoCollapsePaused(paused, now);
        }
    }

    public NotificationId Post(
        string title,
        string? message = null,
        NotificationSeverity severity = NotificationSeverity.Information) =>
        PostCore(title, new NotificationOptions { Message = message, Severity = severity }, owner: null);

    public NotificationId Post(string title, NotificationOptions options) =>
        PostCore(title, options, owner: null);

    internal NotificationId PostCore(string title, NotificationOptions options, ExtensionId? owner, long ownerGeneration = 0)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        ArgumentNullException.ThrowIfNull(options);
        ValidateActionCount(options.Actions.Length, nameof(options));

        var id = NotificationId.New();
        var now = _timeProvider.GetUtcNow();
        var descriptors = ToDescriptors(options.Actions.AsSpan());
        var effectiveDisplay = options.IsSuggestion && options.Display == NotificationDisplay.Transient
            ? NotificationDisplay.Sticky
            : options.Display;

        List<IDisposable>? toDispose = null;
        bool shouldDrain;

        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

            if (effectiveDisplay == NotificationDisplay.Transient && _isDrawerOpen)
                return id;

            NotificationLifecycle lifecycle = effectiveDisplay == NotificationDisplay.Transient
                ? new TransientLifecycle(options.Severity, now)
                : options.IsSuggestion
                    ? new SuggestionLifecycle(options.Severity, now, IsPrompt: false)
                    : new TimelineLifecycle(options.Severity, now, StartedAt: null);

            var isFloating = effectiveDisplay != NotificationDisplay.Silent && !_isDrawerOpen;
            var record = new NotificationRecord(
                id,
                title,
                lifecycle,
                options.Message,
                descriptors,
                owner,
                IsFloating: isFloating,
                IsRead: _isDrawerOpen);

            var entry = new NotificationEntry
            {
                Owner = owner,
                OwnerGeneration = ownerGeneration,
                Actions = options.Actions,
                Record = record,
                IsRevealed = true
            };

            _entries[id] = entry;
            _order.Insert(0, id);

            if (isFloating && ResolveAutoCollapseDelay(options.Severity, effectiveDisplay, options.IsSuggestion) is { } delay && delay > TimeSpan.Zero)
                entry.ArmAutoCollapse(_timeProvider, delay, _autoCollapsePaused, () => HideFloatingToast(id), ref toDispose);

            if (record.IsTimeline)
                TrimTimelineLocked(id, ref toDispose);

            shouldDrain = EnqueueSnapshotLocked();
        }

        DisposeAll(toDispose);
        if (shouldDrain)
            _publisher.Drain();

        NotificationLog.Posted(_logger, options.Severity, options.Display, options.IsSuggestion, title);
        return id;
    }

    public Task<NotificationAskResult> AskAsync(
        string title,
        ReadOnlySpan<NotificationChoice> choices,
        string? message = null,
        NotificationSeverity severity = NotificationSeverity.Information,
        CancellationToken ct = default) =>
        AskCoreAsync(title, choices, message, severity, owner: null, ct);

    internal Task<NotificationAskResult> AskCoreAsync(
        string title,
        ReadOnlySpan<NotificationChoice> choices,
        string? message,
        NotificationSeverity severity,
        ExtensionId? owner,
        CancellationToken ct,
        CancellationToken lifetimeToken = default,
        long ownerGeneration = 0)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        if (choices.IsEmpty)
            throw new ArgumentException("At least one notification choice is required.", nameof(choices));
        ValidateActionCount(choices.Length, nameof(choices));
        if (ct.IsCancellationRequested || lifetimeToken.IsCancellationRequested)
            return Task.FromResult<NotificationAskResult>(NotificationCanceled.Instance);

        var id = NotificationId.New();
        var actions = ImmutableArray.CreateBuilder<NotificationAction>(choices.Length);
        var descriptors = ImmutableArray.CreateBuilder<NotificationActionDescriptor>(choices.Length);
        foreach (var choice in choices)
        {
            actions.Add(new NotificationAction(choice.Id, choice.Label, callback: null, isPrimary: choice.IsPrimary, dismissOnInvoke: true));
            descriptors.Add(new NotificationActionDescriptor(choice.Id, choice.Label, choice.IsPrimary));
        }

        var tcs = new TaskCompletionSource<NotificationAskResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        bool shouldDrain;

        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

            var record = new NotificationRecord(
                id,
                title,
                new SuggestionLifecycle(severity, _timeProvider.GetUtcNow(), IsPrompt: true),
                message,
                descriptors.ToImmutable(),
                owner,
                IsFloating: !_isDrawerOpen,
                IsRead: false);

            _entries[id] = new NotificationEntry
            {
                Owner = owner,
                OwnerGeneration = ownerGeneration,
                Actions = actions.ToImmutable(),
                PromptCompletion = tcs,
                Record = record,
                IsRevealed = true
            };
            _order.Insert(0, id);
            shouldDrain = EnqueueSnapshotLocked();
        }

        if (shouldDrain)
            _publisher.Drain();

        return AwaitPromptAsync(id, tcs, ct, lifetimeToken);
    }

    public ILiveNotification Track(string title, LiveNotificationOptions? options = null) =>
        TrackCore(title, options, owner: null);

    internal ILiveNotification TrackCore(
        string title,
        LiveNotificationOptions? options,
        ExtensionId? owner,
        CancellationToken lifetimeToken = default,
        long ownerGeneration = 0)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        options ??= LiveNotificationOptions.Default;

        var id = NotificationId.New();
        var cts = lifetimeToken.CanBeCanceled
            ? CancellationTokenSource.CreateLinkedTokenSource(lifetimeToken)
            : new CancellationTokenSource();
        var clamped = options.InitialProgress is { } p ? Math.Clamp(p, 0.0, 1.0) : (double?)null;
        var immediate = _entranceDebounce <= TimeSpan.Zero;
        bool shouldDrain = false;

        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

            var record = new NotificationRecord(
                id,
                title,
                new ActiveLifecycle(_timeProvider.GetUtcNow(), clamped, options.IsCancellable, IsCanceling: false),
                options.Message,
                Actions: [],
                Owner: owner,
                IsFloating: !_isDrawerOpen,
                IsRead: false);

            var entry = new NotificationEntry
            {
                Owner = owner,
                OwnerGeneration = ownerGeneration,
                LiveCancellation = cts,
                Record = record,
                IsRevealed = immediate
            };

            _entries[id] = entry;
            if (immediate)
            {
                _order.Insert(0, id);
                shouldDrain = EnqueueSnapshotLocked();
            }
            else
            {
                entry.ArmReveal(_timeProvider, _entranceDebounce, () => RevealLive(id));
            }
        }

        if (shouldDrain)
            _publisher.Drain();

        NotificationLog.LiveStarted(_logger, title);
        return new LiveNotificationHandle(this, id, cts.Token);
    }

    public void Dismiss(NotificationId id) =>
        DismissCore(id, requesterOwner: null);

    internal void DismissCore(NotificationId id, ExtensionId? requesterOwner)
    {
        List<IDisposable>? toDispose = null;
        TaskCompletionSource<NotificationAskResult>? prompt;
        bool shouldDrain;

        lock (_gate)
        {
            if (Volatile.Read(ref _disposed) != 0 || !_entries.TryGetValue(id, out var entry))
                return;

            if (requesterOwner is { } requester && entry.Owner != requester)
                return;

            prompt = entry.PromptCompletion;
            RemoveEntryLocked(id, ref toDispose);
            shouldDrain = EnqueueSnapshotLocked();
        }

        prompt?.TrySetResult(NotificationDismissed.Instance);
        DisposeAll(toDispose);
        if (shouldDrain)
            _publisher.Drain();
    }

    public async Task<bool> InvokeActionAsync(NotificationId id, string actionId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(actionId);

        NotificationAction? matched = null;
        TaskCompletionSource<NotificationAskResult>? prompt = null;

        lock (_gate)
        {
            if (_entries.TryGetValue(id, out var entry))
            {
                foreach (var candidate in entry.Actions)
                {
                    if (string.Equals(candidate.Id, actionId, StringComparison.Ordinal))
                    {
                        matched = candidate;
                        prompt = entry.PromptCompletion;
                        break;
                    }
                }
            }
        }

        if (matched is null)
            return false;

        prompt?.TrySetResult(new NotificationChosen(matched.Id));

        if (matched.DismissOnInvoke)
            Dismiss(id);

        if (matched.Callback is { } callback)
        {
            try
            {
                await callback(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                NotificationLog.ActionFaulted(_logger, ex, actionId, id);
            }
        }

        return true;
    }

    internal void ReportLive(NotificationId id, string? message, double? progress)
    {
        bool shouldDrain = false;
        lock (_gate)
        {
            if (Volatile.Read(ref _disposed) != 0 ||
                !_entries.TryGetValue(id, out var entry) ||
                entry.Record.Lifecycle.Value is not ActiveLifecycle active)
            {
                return;
            }

            var nextProgress = progress is { } p ? Math.Clamp(p, 0.0, 1.0) : active.Progress;
            var nextMessage = message ?? entry.Record.Message;
            if (nextProgress == active.Progress && string.Equals(nextMessage, entry.Record.Message, StringComparison.Ordinal))
                return;

            entry.Record = entry.Record with
            {
                Message = nextMessage,
                Lifecycle = active with { Progress = nextProgress }
            };

            if (entry.IsRevealed)
                shouldDrain = EnqueueSnapshotLocked();
        }

        if (shouldDrain)
            _publisher.Drain();
    }

    internal void CompleteLive(NotificationId id, string? message, ReadOnlySpan<NotificationAction> actions)
    {
        ValidateActionCount(actions.Length);
        FinalizeLiveCore(id, NotificationSeverity.Success, message, actions.ToImmutableArray(), ToDescriptors(actions), _liveCompleteCollapse, isFailure: false);
    }

    internal void FailLive(NotificationId id, string message, ReadOnlySpan<NotificationAction> actions)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        ValidateActionCount(actions.Length);
        var failedTitle = FinalizeLiveCore(id, NotificationSeverity.Error, message, actions.ToImmutableArray(), ToDescriptors(actions), collapseAfter: null, isFailure: true);
        if (failedTitle is not null)
            NotificationLog.LiveFailed(_logger, failedTitle, message);
    }

    internal void FinalizeDisposedLive(NotificationId id, bool cancellationRequested)
    {
        var severity = cancellationRequested ? NotificationSeverity.Warning : NotificationSeverity.Success;
        FinalizeLiveCore(id, severity, message: null, [], [], _liveCompleteCollapse, isFailure: false);
    }

    internal static void ValidateActionCount(int count, string paramName = "actions")
    {
        if (count > NotificationLimits.MaxActions)
            throw new ArgumentOutOfRangeException(paramName, count, $"At most {NotificationLimits.MaxActions} actions are allowed per notification.");
    }

    private void RevealLive(NotificationId id)
    {
        bool shouldDrain;
        lock (_gate)
        {
            if (Volatile.Read(ref _disposed) != 0 ||
                !_entries.TryGetValue(id, out var entry) ||
                entry.IsRevealed ||
                !entry.Record.IsActive)
            {
                return;
            }

            entry.IsRevealed = true;
            entry.Record = entry.Record with { IsFloating = !_isDrawerOpen };
            _order.Remove(id);
            _order.Insert(0, id);
            shouldDrain = EnqueueSnapshotLocked();
        }

        if (shouldDrain)
            _publisher.Drain();
    }

    private string? FinalizeLiveCore(
        NotificationId id,
        NotificationSeverity severity,
        string? message,
        ImmutableArray<NotificationAction> actions,
        ImmutableArray<NotificationActionDescriptor> descriptors,
        TimeSpan? collapseAfter,
        bool isFailure)
    {
        List<IDisposable>? toDispose = null;
        bool shouldDrain;
        string? title;

        lock (_gate)
        {
            if (Volatile.Read(ref _disposed) != 0 ||
                !_entries.TryGetValue(id, out var entry) ||
                entry.Record.Lifecycle.Value is not ActiveLifecycle active)
            {
                return null;
            }

            title = entry.Record.Title;
            entry.DetachAllResources(ref toDispose);

            if (!entry.IsRevealed && !isFailure)
            {
                RemoveEntryLocked(id, ref toDispose);
                shouldDrain = EnqueueSnapshotLocked();
            }
            else
            {
                entry.IsRevealed = true;
                entry.Actions = actions;
                var isFloating = !_isDrawerOpen;
                entry.Record = entry.Record with
                {
                    Message = message ?? entry.Record.Message,
                    Actions = descriptors,
                    Lifecycle = new TimelineLifecycle(severity, _timeProvider.GetUtcNow(), active.StartedAt),
                    IsFloating = isFloating,
                    IsRead = _isDrawerOpen
                };

                _order.Remove(id);
                _order.Insert(0, id);

                if (isFloating && collapseAfter is { } delay && delay > TimeSpan.Zero)
                    entry.ArmAutoCollapse(_timeProvider, delay, _autoCollapsePaused, () => HideFloatingToast(id), ref toDispose);

                TrimTimelineLocked(id, ref toDispose);
                shouldDrain = EnqueueSnapshotLocked();
            }
        }

        DisposeAll(toDispose);
        if (shouldDrain)
            _publisher.Drain();

        return title;
    }

    private async Task<NotificationAskResult> AwaitPromptAsync(
        NotificationId id,
        TaskCompletionSource<NotificationAskResult> tcs,
        CancellationToken ct,
        CancellationToken lifetimeToken)
    {
        using var linked = lifetimeToken.CanBeCanceled && ct.CanBeCanceled
            ? CancellationTokenSource.CreateLinkedTokenSource(lifetimeToken, ct)
            : null;
        var effectiveCt = linked?.Token ?? (ct.CanBeCanceled ? ct : lifetimeToken);

        await using var reg = effectiveCt.Register(
            static state =>
            {
                var (svc, targetId) = ((NotificationService, NotificationId))state!;
                if (svc.TryCancelPrompt(targetId))
                    svc.Dismiss(targetId);
            },
            (this, id));

        return await tcs.Task.ConfigureAwait(false);
    }

    private bool TryCancelPrompt(NotificationId id)
    {
        TaskCompletionSource<NotificationAskResult>? prompt;
        lock (_gate)
            prompt = _entries.GetValueOrDefault(id)?.PromptCompletion;

        return prompt?.TrySetResult(NotificationCanceled.Instance) == true;
    }

    private void TrimTimelineLocked(NotificationId protectedId, ref List<IDisposable>? toDispose)
    {
        if (_maxRetainedTimeline <= 0)
            return;

        var timelineCount = 0;
        for (var i = 0; i < _order.Count; i++)
        {
            if (_entries.TryGetValue(_order[i], out var e) && e.Record.IsTimeline)
                timelineCount++;
        }

        if (timelineCount <= _maxRetainedTimeline)
            return;

        var toEvict = timelineCount - _maxRetainedTimeline;
        for (var i = _order.Count - 1; i >= 0 && toEvict > 0; i--)
        {
            var candidateId = _order[i];
            if (candidateId == protectedId || !_entries.TryGetValue(candidateId, out var e) || !e.Record.IsTimeline)
                continue;

            RemoveEntryLocked(candidateId, ref toDispose);
            toEvict--;
        }
    }

    private void RemoveEntryLocked(NotificationId id, ref List<IDisposable>? toDispose)
    {
        if (_entries.Remove(id, out var entry))
            entry.DetachAllResources(ref toDispose);

        _order.Remove(id);
    }

    private bool EnqueueSnapshotLocked()
    {
        var next = BuildSnapshotLocked();
        if (next.Equals(_currentSnapshot))
            return false;

        _currentSnapshot = next;
        return _publisher.EnqueueUnderLock(next);
    }

    private NotificationSnapshot BuildSnapshotLocked()
    {
        if (_order.Count == 0)
            return _isDrawerOpen ? NotificationSnapshot.Empty with { IsDrawerOpen = true } : NotificationSnapshot.Empty;

        var active = ImmutableArray.CreateBuilder<NotificationRecord>();
        var suggestions = ImmutableArray.CreateBuilder<NotificationRecord>();
        var timeline = ImmutableArray.CreateBuilder<NotificationRecord>();
        var floating = ImmutableArray.CreateBuilder<NotificationRecord>(DefaultMaxFloating);
        var indicator = NotificationIndicatorKind.None;

        foreach (var id in _order)
        {
            if (!_entries.TryGetValue(id, out var entry) || !entry.IsRevealed)
                continue;

            var record = entry.Record;
            if (!_isDrawerOpen && record.IsFloating && floating.Count < DefaultMaxFloating)
                floating.Add(record);

            switch (record.Lifecycle)
            {
                case ActiveLifecycle:
                    active.Add(record);
                    break;
                case SuggestionLifecycle:
                    suggestions.Add(record);
                    if (!record.IsRead)
                        indicator = NotificationIndicatorKind.Important;
                    break;
                case TimelineLifecycle tl:
                    timeline.Add(record);
                    if (!record.IsRead)
                    {
                        if (tl.Severity is NotificationSeverity.Error or NotificationSeverity.Warning)
                            indicator = NotificationIndicatorKind.Important;
                        else if (indicator == NotificationIndicatorKind.None)
                            indicator = NotificationIndicatorKind.Normal;
                    }
                    break;
            }
        }

        return new NotificationSnapshot(
            active.ToImmutable(),
            suggestions.ToImmutable(),
            timeline.ToImmutable(),
            floating.ToImmutable(),
            indicator,
            _isDrawerOpen);
    }

    private static TimeSpan? ResolveAutoCollapseDelay(
        NotificationSeverity severity,
        NotificationDisplay display,
        bool isSuggestion)
    {
        if (isSuggestion || display is NotificationDisplay.Sticky or NotificationDisplay.Silent)
            return null;

        if (display == NotificationDisplay.Transient)
        {
            return severity is NotificationSeverity.Warning or NotificationSeverity.Error
                ? TimeSpan.FromSeconds(8)
                : TimeSpan.FromSeconds(4.5);
        }

        return severity switch
        {
            NotificationSeverity.Error => null,
            NotificationSeverity.Warning => TimeSpan.FromSeconds(10),
            _ => TimeSpan.FromSeconds(6)
        };
    }

    private static ImmutableArray<NotificationActionDescriptor> ToDescriptors(ReadOnlySpan<NotificationAction> actions)
    {
        if (actions.IsEmpty)
            return [];

        var builder = ImmutableArray.CreateBuilder<NotificationActionDescriptor>(actions.Length);
        foreach (var action in actions)
            builder.Add(new NotificationActionDescriptor(action.Id, action.Label, action.IsPrimary));
        return builder.ToImmutable();
    }

    private static void DisposeAll(List<IDisposable>? disposables)
    {
        if (disposables is null)
            return;

        foreach (var d in disposables)
            d.Dispose();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        NotificationEntry[] allEntries;
        lock (_gate)
        {
            allEntries = [.. _entries.Values];
            _entries.Clear();
            _order.Clear();
            _publisher.ClearUnderLock();
        }

        _publisher.Dispose();

        foreach (var entry in allEntries)
            entry.DisposeOnShutdown();

        _snapshot.Dispose();
    }

    private sealed class LiveNotificationHandle(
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
            ValidateActionCount(actions.Length);
            if (Interlocked.Exchange(ref _finalized, 1) == 0)
                owner.CompleteLive(id, message, actions);
        }

        public void Fail(string message, params ReadOnlySpan<NotificationAction> actions)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(message);
            ValidateActionCount(actions.Length);
            if (Interlocked.Exchange(ref _finalized, 1) == 0)
                owner.FailLive(id, message, actions);
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _finalized, 1) == 0)
                owner.FinalizeDisposedLive(id, token.IsCancellationRequested);
        }
    }

    private sealed class ScopedNotifications(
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
}
