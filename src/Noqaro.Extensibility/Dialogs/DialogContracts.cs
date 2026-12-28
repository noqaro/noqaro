using Avalonia.Controls;
using Noqaro.Jewel.Controls;

namespace Noqaro.Extensibility;

public enum MessageKind
{
    Information,
    Warning,
    Error
}

public sealed record QuickPickSelected<T>(QuickPickItem<T> Item);

public union QuickPickResult<T>(QuickPickSelected<T>, PickCanceled);

public interface IDialogs
{
    Task ShowMessageAsync(
        string message,
        string? title = null,
        MessageKind kind = MessageKind.Information,
        CancellationToken cancellationToken = default);

    Task<bool> ConfirmAsync(
        string message,
        string title,
        string? confirmText = null,
        string? cancelText = null,
        CancellationToken cancellationToken = default);

    Task<string?> PromptAsync(
        string title,
        string? placeholder = null,
        string? initialValue = null,
        CancellationToken cancellationToken = default);

    Task ShowContentAsync(
        string title,
        Control content,
        CancellationToken cancellationToken = default);

    Task<QuickPickResult<T>> PickAsync<T>(
        IReadOnlyList<QuickPickItem<T>> items,
        QuickPickOptions<T>? options = null,
        CancellationToken cancellationToken = default);
}
