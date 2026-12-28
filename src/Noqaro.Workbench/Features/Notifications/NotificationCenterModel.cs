using System.Collections.Immutable;
using System.Globalization;
using Generator.Equals;
using Noqaro.Extensibility;

namespace Noqaro.Workbench.Notifications;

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
        {
            return new TimestampSameYear(
                string.Create(culture, $"{localOccurred:m} {clockHm}"));
        }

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
