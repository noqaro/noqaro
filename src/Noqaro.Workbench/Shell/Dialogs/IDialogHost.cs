using Avalonia.Controls;
using Noqaro.Extensibility;
using Noqaro.Jewel.Controls;
using Noqaro.Workbench.Shell.Threading;
using Noqaro.Workbench.Shell.Windowing;

namespace Noqaro.Workbench.Shell.Dialogs;

public interface IDialogHost
{
    Window? OwnerWindow { get; }
    Task<DialogResult> ShowStandardAsync(Control view, object? viewModel = null, DialogOptions? options = null);
    Task<TResult?> ShowCustomAsync<TResult>(Control view, object? viewModel = null, DialogOptions? options = null);
    StandardDialogWindow ShowStandard(Control view, object? viewModel = null, DialogOptions? options = null);
    Task<MessageBoxResult> ShowMessageBoxAsync(
        string message,
        string? title = null,
        MessageBoxIcon icon = MessageBoxIcon.None,
        MessageBoxButton button = MessageBoxButton.OK,
        object? titleBarRightContent = null);
    Task<T?> ShowMessageBoxAsync<T>(
        string message,
        string? title,
        MessageBoxIcon icon,
        object? titleBarRightContent,
        params MessageBoxButton<T>[] buttons);
    Task<T?> ShowMessageBoxAsync<T>(
        string message,
        string? title,
        MessageBoxIcon icon,
        params MessageBoxButton<T>[] buttons) =>
        ShowMessageBoxAsync(message, title, icon, titleBarRightContent: null, buttons);
    Task<QuickPickItem<T>?> ShowQuickPickAsync<T>(
        IReadOnlyList<QuickPickItem<T>> items,
        QuickPickOptions<T>? options = null,
        CancellationToken cancellationToken = default);
}

internal sealed class JewelDialogHost(
    WorkbenchWindowHost windowHost,
    IUiDispatcher ui,
    ILocalization localization) : IDialogHost
{
    public Window? OwnerWindow => windowHost.Window;

    public Task<DialogResult> ShowStandardAsync(Control view, object? viewModel = null, DialogOptions? options = null)
    {
        options = WithLocalizedButtons(options);
        return ui.InvokeAsync(() => Dialog.ShowStandardAsync(view, viewModel, OwnerWindow, options));
    }

    public Task<TResult?> ShowCustomAsync<TResult>(Control view, object? viewModel = null, DialogOptions? options = null) =>
        ui.InvokeAsync(() => Dialog.ShowCustomAsync<TResult>(view, viewModel, OwnerWindow, options));

    public StandardDialogWindow ShowStandard(Control view, object? viewModel = null, DialogOptions? options = null) =>
        Dialog.ShowStandard(view, viewModel, OwnerWindow, WithLocalizedButtons(options));

    public Task<MessageBoxResult> ShowMessageBoxAsync(
        string message,
        string? title = null,
        MessageBoxIcon icon = MessageBoxIcon.None,
        MessageBoxButton button = MessageBoxButton.OK,
        object? titleBarRightContent = null) =>
        ui.InvokeAsync(() => MessageBox.ShowAsync(OwnerWindow, message, title, icon, button, titleBarRightContent: titleBarRightContent));

    public Task<T?> ShowMessageBoxAsync<T>(
        string message,
        string? title,
        MessageBoxIcon icon,
        object? titleBarRightContent,
        params MessageBoxButton<T>[] buttons) =>
        ui.InvokeAsync(() => MessageBox.ShowAsync(OwnerWindow, message, title, icon, titleBarRightContent, buttons));

    public Task<QuickPickItem<T>?> ShowQuickPickAsync<T>(
        IReadOnlyList<QuickPickItem<T>> items,
        QuickPickOptions<T>? options = null,
        CancellationToken cancellationToken = default) =>
        ui.InvokeAsync(() => QuickPick.ShowAsync(items, OwnerWindow, options, cancellationToken));

    private DialogOptions WithLocalizedButtons(DialogOptions? options)
    {
        options ??= new DialogOptions();
        options.OkButtonText ??= localization[L10n.CommonOk];
        options.CancelButtonText ??= localization[L10n.CommonCancel];
        options.ApplyButtonText ??= localization[L10n.CommonApply];
        options.YesButtonText ??= localization[L10n.CommonYes];
        options.NoButtonText ??= localization[L10n.CommonNo];
        return options;
    }
}
