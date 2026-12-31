using System.Collections.Immutable;
using System.Collections.ObjectModel;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Noqaro.Extensibility;
using Noqaro.Jewel.Controls;
using Noqaro.Jewel.Icons;
using Noqaro.Workbench.Shell.Collections;
using R3;

namespace Noqaro.Workbench.Features.Notifications;

internal sealed class NotificationActionViewModel(
    string label,
    bool isPrimary,
    bool usePrimaryButton,
    ICommand command)
{
    public string Label { get; } = label;
    public bool IsPrimary { get; } = isPrimary;
    public bool IsSecondary => !IsPrimary;
    public bool UsePrimaryButton { get; } = usePrimaryButton;
    public bool UseInlineLink => !UsePrimaryButton;
    public ICommand Command { get; } = command;
}

internal sealed class NotificationItemViewModel : ObservableObject
{
    private readonly NotificationCenterViewModel _owner;
    private NotificationRecord _record;
    private DateTimeOffset _now;
    private TimeZoneInfo _timeZone;
    private ImmutableArray<NotificationActionViewModel> _actions = [];

    public NotificationItemViewModel(
        NotificationCenterViewModel owner,
        NotificationRecord record,
        DateTimeOffset now,
        TimeZoneInfo timeZone)
    {
        _owner = owner;
        _record = record;
        _now = now;
        _timeZone = timeZone;
        Id = record.Id;
        _actions = BuildActions(record);
    }

    public NotificationId Id { get; }
    public string Title => _record.Title;
    public string Message => _record.Message ?? string.Empty;
    public bool HasMessage => !string.IsNullOrWhiteSpace(_record.Message);
    public string? Source => _owner.ResolveOwnerDisplayName(_record.Owner);
    public bool HasSource => !string.IsNullOrEmpty(Source);
    public bool IsOngoing => _record.Lifecycle.Value is ActiveLifecycle;
    public bool IsUnread => _record.Lifecycle.Value is SuggestionLifecycle or TimelineLifecycle && !_record.IsRead;

    public double? ProgressPercent => _record.Lifecycle.Value is ActiveLifecycle { Progress: { } p }
        ? Math.Clamp(p * 100.0, 0.0, 100.0)
        : null;
    public double ProgressValue => ProgressPercent ?? 0.0;
    public bool HasDeterminateProgress => ProgressPercent is not null;
    public ICommand? CancelCommand => _record.Lifecycle.Value is ActiveLifecycle { IsCancellable: true, IsCanceling: false }
        ? _owner.CancelCommand
        : null;
    public bool ShowProgressRow => HasDeterminateProgress || CancelCommand is not null;
    public string CancelToolTip => _owner.LocalizeCancelTask();

    public ICommand? ToastDismissCommand => _record.Lifecycle.Value is ActiveLifecycle ? null : _owner.HideToastCommand;
    public ICommand? DrawerDismissCommand => _record.Lifecycle.Value is SuggestionLifecycle or TimelineLifecycle
        ? _owner.DismissCommand
        : null;

    public string? ActiveElapsedText => _record.Lifecycle.Value is ActiveLifecycle active
        ? NotificationTimeRules.FormatActiveElapsed(active.StartedAt, _now)
        : null;
    public bool HasActiveElapsedText => !string.IsNullOrEmpty(ActiveElapsedText);

    public string? ActivePercentText => _record.Lifecycle.Value is ActiveLifecycle { Progress: { } ratio }
        ? _owner.FormatPercent(ratio)
        : null;
    public bool HasActivePercentText => !string.IsNullOrEmpty(ActivePercentText);

    public string? ActiveStatusText => (ActiveElapsedText, ActivePercentText) switch
    {
        ({ } e, { } p) => $"{e}  {p}",
        ({ } e, null) => e,
        (null, { } p) => p,
        _ => null
    };
    public bool HasActiveStatusText => !string.IsNullOrEmpty(ActiveStatusText);

    public string? DurationText => _record.Lifecycle.Value is TimelineLifecycle timeline
        ? _owner.FormatDuration(timeline.Duration)
        : null;
    public bool HasDurationText => !string.IsNullOrEmpty(DurationText);

    public string? MetaText => (Source, DurationText) switch
    {
        ({ Length: > 0 } s, { Length: > 0 } d) => $"{s}  {d}",
        ({ Length: > 0 } s, _) => s,
        (_, { Length: > 0 } d) => d,
        _ => null
    };
    public bool HasMetaText => !string.IsNullOrEmpty(MetaText);

    public string RelativeTimeText => _record.Lifecycle switch
    {
        SuggestionLifecycle s => _owner.FormatRelativeTimestamp(s.CreatedAt, _now, _timeZone),
        TimelineLifecycle t => _owner.FormatRelativeTimestamp(t.OccurredAt, _now, _timeZone),
        ActiveLifecycle or TransientLifecycle => string.Empty
    };

    public string TimeTooltipText => _record.Lifecycle switch
    {
        ActiveLifecycle a => _owner.FormatStartedTooltip(a.StartedAt, _now, _timeZone),
        SuggestionLifecycle s => _owner.FormatSentTooltip(s.CreatedAt, _now, _timeZone),
        TimelineLifecycle t => t.StartedAt is { } started
            ? _owner.FormatCompletedTooltip(started, t.OccurredAt, DurationText, _now, _timeZone)
            : _owner.FormatSentTooltip(t.OccurredAt, _now, _timeZone),
        TransientLifecycle => string.Empty
    };

    private NotificationSeverity RawSeverity => _record.Lifecycle switch
    {
        SuggestionLifecycle s => s.Severity,
        TimelineLifecycle t => t.Severity,
        TransientLifecycle tr => tr.Severity,
        ActiveLifecycle => NotificationSeverity.Information
    };

    public BannerSeverity Severity => RawSeverity switch
    {
        NotificationSeverity.Success => BannerSeverity.Success,
        NotificationSeverity.Warning => BannerSeverity.Warning,
        NotificationSeverity.Error => BannerSeverity.Error,
        _ => BannerSeverity.Information
    };

    public IconKey SeverityIconKey => RawSeverity switch
    {
        NotificationSeverity.Success => AllIconsKeys.Status.Success,
        NotificationSeverity.Warning => AllIconsKeys.Status.Warning,
        NotificationSeverity.Error => AllIconsKeys.Status.Error,
        _ => AllIconsKeys.Status.Info
    };

    public ImmutableArray<NotificationActionViewModel> Actions => _actions;
    public bool HasActions => !_actions.IsEmpty;

    internal void Update(NotificationRecord record, DateTimeOffset now, TimeZoneInfo timeZone)
    {
        var actionsChanged = !_record.Actions.SequenceEqual(record.Actions) || _record.IsSuggestion != record.IsSuggestion;
        _record = record;
        _now = now;
        _timeZone = timeZone;
        if (actionsChanged)
            _actions = BuildActions(record);
        OnPropertyChanged(string.Empty);
    }

    internal void RefreshTimeAndMeta(DateTimeOffset now, TimeZoneInfo timeZone)
    {
        _now = now;
        _timeZone = timeZone;
        OnPropertyChanged(string.Empty);
    }

    private ImmutableArray<NotificationActionViewModel> BuildActions(NotificationRecord record)
    {
        if (record.Actions.IsEmpty)
            return [];

        var allowFilledButton = record.IsSuggestion;
        var builder = ImmutableArray.CreateBuilder<NotificationActionViewModel>(record.Actions.Length);
        foreach (var act in record.Actions)
        {
            var actionId = act.Id;
            builder.Add(new NotificationActionViewModel(
                act.Label,
                isPrimary: act.IsPrimary,
                usePrimaryButton: allowFilledButton && act.IsPrimary,
                new RelayCommand(() => _owner.InvokeAction(Id, actionId))));
        }

        return builder.ToImmutable();
    }
}

internal sealed partial class NotificationCenterViewModel : ViewModelBase, IDisposable
{
    private readonly NotificationService _notifications;
    private readonly ILocalization _localization;
    private readonly IUiDispatcher _ui;
    private readonly ExtensionRegistry? _extensions;
    private readonly LifetimeDefinition _lifetime = new();
    private readonly IDisposable _snapshotSubscription;
    private readonly IDisposable? _extensionsSubscription;
    private readonly Dictionary<NotificationId, NotificationItemViewModel> _itemCache = [];

    private NotificationSnapshot _latestSnapshot = NotificationSnapshot.Empty;
    private ITimer? _clockTimer;
    private TimeSpan _clockPeriod = Timeout.InfiniteTimeSpan;
    private int _pauseHoldCount;
    private bool _disposed;

    public NotificationCenterViewModel(
        NotificationService notifications,
        ILocalization localization,
        IUiDispatcher ui,
        ExtensionRegistry? extensions = null)
        : base(localization, ui)
    {
        _notifications = notifications;
        _localization = localization;
        _ui = ui;
        _extensions = extensions;

        HideToastCommand = new RelayCommand<NotificationId>(id => _notifications.HideFloatingToast(id));
        DismissCommand = new RelayCommand<NotificationId>(id => _notifications.Dismiss(id));
        CancelCommand = new RelayCommand<NotificationId>(id => _notifications.Cancel(id));
        TogglePopoverCommand = new RelayCommand(() => IsPopoverOpen = !IsPopoverOpen);
        ClearTimelineCommand = new RelayCommand(() => _notifications.ClearTimeline());

        _snapshotSubscription = _notifications.Snapshot.Subscribe(ui.OnUi<NotificationSnapshot>(ApplySnapshot));
        _extensionsSubscription = _extensions?.State.Skip(1).Subscribe(
            ui.OnUi<ExtensionSystemState>(_ => ApplySnapshot(_latestSnapshot)));
    }

    protected override void OnLocaleChanged()
    {
        OnPropertyChanged(nameof(DrawerTitle));
        ApplySnapshot(_latestSnapshot);
    }

    public ObservableCollection<NotificationItemViewModel> ActiveItems { get; } = [];
    public ObservableCollection<NotificationItemViewModel> SuggestionItems { get; } = [];
    public ObservableCollection<NotificationItemViewModel> TimelineItems { get; } = [];
    public ObservableCollection<NotificationItemViewModel> FloatingItems { get; } = [];

    public IRelayCommand<NotificationId> HideToastCommand { get; }
    public IRelayCommand<NotificationId> DismissCommand { get; }
    public IRelayCommand<NotificationId> CancelCommand { get; }
    public IRelayCommand TogglePopoverCommand { get; }
    public IRelayCommand ClearTimelineCommand { get; }

    [ObservableProperty]
    public partial bool IsPopoverOpen { get; set; }

    public bool ShowFloatingToasts => !IsPopoverOpen && FloatingItems.Count > 0;

    partial void OnIsPopoverOpenChanged(bool value)
    {
        _notifications.SetDrawerOpen(value);
        OnPropertyChanged(nameof(ShowFloatingToasts));
        if (value)
            RefreshAllTimePresentations();
        UpdateClockSchedule();
    }

    public string DrawerTitle => _localization[L10n.ToolNotifications];
    public bool HasDrawerItems => _latestSnapshot.DrawerCount > 0;
    public string DrawerCountText => _latestSnapshot.DrawerCount > 0 ? $"({_latestSnapshot.DrawerCount})" : string.Empty;
    public bool HasActiveItems => ActiveItems.Count > 0;
    public string ActiveSectionHeader => HasActiveItems
        ? _localization.Format(L10n.NotificationsSectionActive, ("count", ActiveItems.Count))
        : string.Empty;
    public bool HasSuggestionItems => SuggestionItems.Count > 0;
    public bool HasTimelineItems => TimelineItems.Count > 0;
    public bool HasOngoingActivity => ActiveItems.Count > 0;
    public string PillTitleText => ActiveItems.Count > 0 ? ActiveItems[0].Title : string.Empty;
    public bool HasPillExtraCount => ActiveItems.Count > 1;
    public string? PillExtraCountText => ActiveItems.Count > 1 ? $"+{ActiveItems.Count - 1}" : null;
    public string PillStatusText => ActiveItems.Count > 0 ? ActiveItems[0].ActiveStatusText ?? string.Empty : string.Empty;
    public bool HasPillStatusText => ActiveItems.Count > 0 && ActiveItems[0].HasActiveStatusText;
    public bool HasPillDeterminateProgress => ActiveItems.Count > 0 && ActiveItems[0].HasDeterminateProgress;
    public double PillProgressPercent => ActiveItems.Count > 0 ? ActiveItems[0].ProgressValue : 0.0;
    public NotificationIndicatorKind Indicator => _latestSnapshot.Indicator;
    public bool HasNormalIndicator => _latestSnapshot.Indicator == NotificationIndicatorKind.Normal;
    public bool HasImportantIndicator => _latestSnapshot.Indicator == NotificationIndicatorKind.Important;

    internal void InvokeAction(NotificationId id, string actionId) =>
        _lifetime.Lifetime.RunBackground(ct => _notifications.InvokeActionAsync(id, actionId, ct));

    internal void AcquirePauseHold()
    {
        if (++_pauseHoldCount == 1)
            _notifications.SetAutoDismissPaused(true);
    }

    internal void ReleasePauseHold()
    {
        if (_pauseHoldCount > 0 && --_pauseHoldCount == 0)
            _notifications.SetAutoDismissPaused(false);
    }

    internal string? ResolveOwnerDisplayName(ExtensionId? owner)
    {
        if (owner is not { } id || id == HostContract.WorkbenchOwner)
            return null;

        if (_extensions is not null && _extensions.Current.Records.TryGetValue(id, out var extRecord))
            return _localization[extRecord.Manifest.DisplayName];

        return id.Value;
    }

    internal string LocalizeCancelTask() => _localization[L10n.NotificationsCancelTask];

    internal string FormatPercent(double ratio) => ratio.ToString("P0", _localization.Culture.CurrentValue);

    internal string FormatRelativeTimestamp(DateTimeOffset occurredAt, DateTimeOffset now, TimeZoneInfo timeZone) =>
        NotificationTimeRules.ClassifyTimestamp(occurredAt, now, timeZone, _localization.Culture.CurrentValue) switch
        {
            TimestampJustNow => _localization[L10n.NotificationsTimeJustNow],
            TimestampMinutesAgo m => _localization.Format(L10n.NotificationsTimeMinutesAgo, ("minutes", m.Minutes)),
            TimestampToday t => _localization.Format(L10n.NotificationsTimeToday, ("time", t.ClockHm)),
            TimestampYesterday y => _localization.Format(L10n.NotificationsTimeYesterday, ("time", y.ClockHm)),
            TimestampSameYear sy => sy.MonthDayHm,
            TimestampOlder o => o.FullDateHm,
            _ => string.Empty
        };

    internal string? FormatDuration(TimeSpan? duration) =>
        NotificationTimeRules.ClassifyDuration(duration) switch
        {
            DurationSeconds s => _localization.Format(L10n.NotificationsDurationSeconds, ("seconds", s.Seconds)),
            DurationMinutes { Seconds: 0 } m => _localization.Format(L10n.NotificationsDurationMinutes, ("minutes", m.Minutes)),
            DurationMinutes m => _localization.Format(L10n.NotificationsDurationMinutesSeconds, ("minutes", m.Minutes), ("seconds", m.Seconds)),
            DurationHours h => _localization.Format(L10n.NotificationsDurationHoursMinutes, ("hours", h.Hours), ("minutes", h.Minutes)),
            _ => null
        };

    internal string FormatStartedTooltip(DateTimeOffset startedAt, DateTimeOffset now, TimeZoneInfo timeZone) =>
        _localization.Format(
            L10n.NotificationsTooltipActive,
            ("time", NotificationTimeRules.FormatLocalClockHms(startedAt, now, timeZone, _localization.Culture.CurrentValue)));

    internal string FormatSentTooltip(DateTimeOffset createdAt, DateTimeOffset now, TimeZoneInfo timeZone) =>
        _localization.Format(
            L10n.NotificationsTooltipSent,
            ("time", NotificationTimeRules.FormatLocalClockHms(createdAt, now, timeZone, _localization.Culture.CurrentValue)));

    internal string FormatCompletedTooltip(
        DateTimeOffset startedAt,
        DateTimeOffset completedAt,
        string? durationLabel,
        DateTimeOffset now,
        TimeZoneInfo timeZone)
    {
        var culture = _localization.Culture.CurrentValue;
        var finishedClock = NotificationTimeRules.FormatLocalClockHms(completedAt, now, timeZone, culture);
        if (string.IsNullOrEmpty(durationLabel))
            return _localization.Format(L10n.NotificationsTooltipInstant, ("time", finishedClock));

        var startedClock = NotificationTimeRules.FormatLocalClockHms(startedAt, now, timeZone, culture);
        return _localization.Format(
            L10n.NotificationsTooltipCompleted,
            ("started", startedClock),
            ("completed", finishedClock),
            ("duration", durationLabel));
    }

    private void ApplySnapshot(NotificationSnapshot snapshot)
    {
        if (_disposed)
            return;

        _latestSnapshot = snapshot;
        var (now, timeZone) = GetCurrentTime();

        var liveIds = new HashSet<NotificationId>(snapshot.DrawerCount + snapshot.Floating.Length);
        CollectIds(snapshot.Active, liveIds);
        CollectIds(snapshot.Suggestions, liveIds);
        CollectIds(snapshot.Timeline, liveIds);
        CollectIds(snapshot.Floating, liveIds);

        if (_itemCache.Count > 0)
        {
            List<NotificationId>? stale = null;
            foreach (var cachedId in _itemCache.Keys)
            {
                if (!liveIds.Contains(cachedId))
                {
                    stale ??= [];
                    stale.Add(cachedId);
                }
            }

            if (stale is not null)
            {
                foreach (var id in stale)
                    _itemCache.Remove(id);
            }
        }

        var touched = new HashSet<NotificationId>(liveIds.Count);
        SyncSection(ActiveItems, snapshot.Active, touched, now, timeZone);
        SyncSection(SuggestionItems, snapshot.Suggestions, touched, now, timeZone);
        SyncSection(TimelineItems, snapshot.Timeline, touched, now, timeZone);
        SyncSection(FloatingItems, snapshot.Floating, touched, now, timeZone);

        OnPropertyChanged(string.Empty);
        UpdateClockSchedule();
    }

    private static void CollectIds(ImmutableArray<NotificationRecord> records, HashSet<NotificationId> target)
    {
        foreach (var record in records)
            target.Add(record.Id);
    }

    private void SyncSection(
        ObservableCollection<NotificationItemViewModel> target,
        ImmutableArray<NotificationRecord> records,
        HashSet<NotificationId> touched,
        DateTimeOffset now,
        TimeZoneInfo timeZone)
    {
        if (records.IsEmpty)
        {
            if (target.Count > 0)
                target.Clear();
            return;
        }

        var desired = new List<NotificationItemViewModel>(records.Length);
        for (var i = 0; i < records.Length; i++)
        {
            var record = records[i];
            if (!_itemCache.TryGetValue(record.Id, out var vm))
            {
                vm = new NotificationItemViewModel(this, record, now, timeZone);
                _itemCache[record.Id] = vm;
                touched.Add(record.Id);
            }
            else if (touched.Add(record.Id))
            {
                vm.Update(record, now, timeZone);
            }

            desired.Add(vm);
        }

        CollectionSync.Reconcile(target, desired);
    }

    private void RefreshAllTimePresentations()
    {
        if (_disposed || _itemCache.Count == 0)
            return;

        var (now, timeZone) = GetCurrentTime();
        foreach (var vm in _itemCache.Values)
            vm.RefreshTimeAndMeta(now, timeZone);

        OnPropertyChanged(string.Empty);
    }

    private void UpdateClockSchedule()
    {
        if (_disposed)
            return;

        var desired = HasOngoingActivity
            ? TimeSpan.FromSeconds(1)
            : IsPopoverOpen && (HasSuggestionItems || HasTimelineItems)
                ? TimeSpan.FromSeconds(30)
                : Timeout.InfiniteTimeSpan;

        if (desired == _clockPeriod)
            return;

        _clockPeriod = desired;
        if (desired == Timeout.InfiniteTimeSpan)
        {
            _clockTimer?.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            return;
        }

        if (_clockTimer is null)
        {
            _clockTimer = _notifications.TimeProvider.CreateTimer(
                static state =>
                {
                    var self = (NotificationCenterViewModel)state!;
                    if (!self._disposed)
                        self._ui.Post(self.RefreshAllTimePresentations);
                },
                this,
                desired,
                desired);
        }
        else
        {
            _clockTimer.Change(desired, desired);
        }
    }

    private (DateTimeOffset Now, TimeZoneInfo TimeZone) GetCurrentTime()
    {
        var now = _notifications.TimeProvider.GetUtcNow();
        return (now, _notifications.TimeProvider.LocalTimeZone);
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _lifetime.Dispose();
        _clockTimer?.Dispose();
        _clockTimer = null;
        _extensionsSubscription?.Dispose();
        _snapshotSubscription.Dispose();
        _itemCache.Clear();
    }
}
