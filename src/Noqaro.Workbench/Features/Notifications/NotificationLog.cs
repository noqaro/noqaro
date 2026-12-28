using Microsoft.Extensions.Logging;
using Noqaro.Extensibility;

namespace Noqaro.Workbench.Notifications;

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
