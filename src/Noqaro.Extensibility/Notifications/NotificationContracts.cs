namespace Noqaro.Extensibility;

public readonly record struct NotificationProgress(double? Progress = null, string? Message = null);

/// <summary>Disposing an unfinished handle automatically finalizes it.</summary>
public interface ILiveNotification : IDisposable, IProgress<NotificationProgress>
{
    NotificationId Id { get; }

    CancellationToken CancellationToken { get; }

    /// <summary><paramref name="progress"/> is normalized in <c>0.0..1.0</c>, or <see langword="null"/> for indeterminate.</summary>
    void Report(string? message = null, double? progress = null);

    void Report(int completed, int total, string? message = null);

    void IProgress<NotificationProgress>.Report(NotificationProgress value) =>
        Report(value.Message, value.Progress);

    void Complete(string? message = null, params ReadOnlySpan<NotificationAction> actions);

    void Fail(string message, params ReadOnlySpan<NotificationAction> actions);

    void Fail(Exception exception, params ReadOnlySpan<NotificationAction> actions)
    {
        ArgumentNullException.ThrowIfNull(exception);
        Fail(exception.Message, actions);
    }
}

public sealed record NotificationChosen(string ChoiceId);
public sealed record NotificationChosen<T>(NotificationChoice<T> Choice) where T : notnull;

public sealed record NotificationDismissed
{
    private NotificationDismissed() { }
    public static NotificationDismissed Instance { get; } = new();
}

public sealed record NotificationCanceled
{
    private NotificationCanceled() { }
    public static NotificationCanceled Instance { get; } = new();
}

public union NotificationAskResult(NotificationChosen, NotificationDismissed, NotificationCanceled);
public union NotificationAskResult<T>(NotificationChosen<T>, NotificationDismissed, NotificationCanceled) where T : notnull;

public interface INotifications
{
    NotificationId Post(
        string title,
        string? message = null,
        NotificationSeverity severity = NotificationSeverity.Information);

    NotificationId Post(string title, NotificationOptions options);

    Task<NotificationAskResult> AskAsync(
        string title,
        ReadOnlySpan<NotificationChoice> choices,
        string? message = null,
        NotificationSeverity severity = NotificationSeverity.Information,
        CancellationToken cancellationToken = default);

    ILiveNotification Track(string title, LiveNotificationOptions? options = null);

    void Dismiss(NotificationId id);
}

public static class NotificationsExtensions
{
    extension(INotifications notifications)
    {
        public Task<NotificationAskResult<T>> AskAsync<T>(
            string title,
            ReadOnlySpan<NotificationChoice<T>> choices,
            string? message = null,
            NotificationSeverity severity = NotificationSeverity.Information,
            CancellationToken cancellationToken = default)
            where T : notnull
        {
            var rawChoices = new NotificationChoice[choices.Length];
            var copies = new NotificationChoice<T>[choices.Length];
            for (var i = 0; i < choices.Length; i++)
            {
                copies[i] = choices[i];
                rawChoices[i] = new NotificationChoice(i.ToString(System.Globalization.CultureInfo.InvariantCulture), choices[i].Label, choices[i].IsPrimary);
            }

            return AwaitSelectionAsync(notifications.AskAsync(title, rawChoices, message, severity, cancellationToken), copies);
        }
    }

    private static async Task<NotificationAskResult<T>> AwaitSelectionAsync<T>(
        Task<NotificationAskResult> pending,
        NotificationChoice<T>[] copies)
        where T : notnull
    {
        var result = await pending.ConfigureAwait(false);
        return result switch
        {
            NotificationChosen chosen
                when int.TryParse(chosen.ChoiceId, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var index)
                  && (uint)index < (uint)copies.Length
                => new NotificationChosen<T>(copies[index]),
            NotificationChosen chosen => throw new InvalidOperationException($"Host returned unknown notification choice id '{chosen.ChoiceId}'."),
            NotificationCanceled canceled => canceled,
            NotificationDismissed dismissed => dismissed
        };
    }
}
