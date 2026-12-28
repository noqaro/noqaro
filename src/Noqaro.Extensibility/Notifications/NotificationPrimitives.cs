using System.Collections.Immutable;

namespace Noqaro.Extensibility;

public enum NotificationSeverity
{
    Information,
    Success,
    Warning,
    Error
}

public enum NotificationDisplay
{
    Default = 0,

    Sticky = 1,

    Silent = 2,

    Transient = 3
}

public static class NotificationLimits
{
    public const int MaxActions = 2;
}

public sealed record NotificationAction
{
    public NotificationAction(
        string id,
        string label,
        Func<CancellationToken, Task>? callback = null,
        bool isPrimary = false,
        bool dismissOnInvoke = true)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentException.ThrowIfNullOrWhiteSpace(label);
        Id = id;
        Label = label;
        Callback = callback;
        IsPrimary = isPrimary;
        DismissOnInvoke = dismissOnInvoke;
    }

    public string Id { get; }
    public string Label { get; }
    public Func<CancellationToken, Task>? Callback { get; }
    public bool IsPrimary { get; }
    public bool DismissOnInvoke { get; }
}

public sealed record NotificationChoice
{
    public NotificationChoice(
        string id,
        string label,
        bool isPrimary = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentException.ThrowIfNullOrWhiteSpace(label);
        Id = id;
        Label = label;
        IsPrimary = isPrimary;
    }

    public string Id { get; }
    public string Label { get; }
    public bool IsPrimary { get; }
}

public sealed record NotificationChoice<T>
    where T : notnull
{
    public NotificationChoice(T value, string label, bool isPrimary = false)
    {
        ArgumentNullException.ThrowIfNull(value);
        ArgumentException.ThrowIfNullOrWhiteSpace(label);
        Value = value;
        Label = label;
        IsPrimary = isPrimary;
    }

    public T Value { get; }
    public string Label { get; }
    public bool IsPrimary { get; }
}

public sealed record NotificationOptions
{
    public static NotificationOptions Default { get; } = new();

    public string? Message { get; init; }
    public NotificationSeverity Severity { get; init; } = NotificationSeverity.Information;
    public NotificationDisplay Display { get; init; } = NotificationDisplay.Default;

    public bool IsSuggestion { get; init; }

    public ImmutableArray<NotificationAction> Actions
    {
        get;
        init => field = value.IsDefault ? [] : value;
    } = [];
}

public sealed record LiveNotificationOptions
{
    public static LiveNotificationOptions Default { get; } = new();

    public string? Message { get; init; }
    public double? InitialProgress { get; init; }
    public bool IsCancellable { get; init; } = true;
}
