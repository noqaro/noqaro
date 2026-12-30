using Avalonia;
using Avalonia.Controls;
using Noqaro.Extensibility;
using Noqaro.Jewel.Controls;

namespace Noqaro.Workbench.Shell.Dialogs;

public enum UnsavedCloseChoice
{
    Cancel,
    Discard,
    Save
}

public enum SaveConflictChoice
{
    Cancel,
    SaveAs,
    Overwrite
}

public interface IWorkbenchPrompts : IDialogs
{
    Task<UnsavedCloseChoice> ConfirmUnsavedCloseAsync(string documentTitle);
    Task<SaveConflictChoice> ConfirmSaveConflictAsync(string documentTitle, DocumentExternalStatus externalStatus);
    IDialogs CreateScoped(ScopedLocalizationKey extensionDisplayName) => this;
}

internal sealed class JewelWorkbenchPrompts(IDialogHost dialogs, ILocalization localization) : IWorkbenchPrompts
{
    public IDialogs CreateScoped(ScopedLocalizationKey extensionDisplayName) =>
        new ScopedExtensionDialogs(dialogs, localization, extensionDisplayName);

    public async Task ShowContentAsync(string title, Control content, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _ = await dialogs.ShowStandardAsync(
            content,
            options: new DialogOptions { Title = title, Buttons = DialogButton.OK });
    }

    public async Task<QuickPickResult<T>> PickAsync<T>(
        IReadOnlyList<QuickPickItem<T>> items,
        QuickPickOptions<T>? options = null,
        CancellationToken cancellationToken = default)
    {
        var picked = await dialogs.ShowQuickPickAsync(items, options, cancellationToken);
        return picked is null ? PickCanceled.Instance : new QuickPickSelected<T>(picked);
    }

    public async Task ShowMessageAsync(
        string message,
        string? title = null,
        MessageKind kind = MessageKind.Information,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _ = await dialogs.ShowMessageBoxAsync(
            message,
            title,
            kind switch
            {
                MessageKind.Information => MessageBoxIcon.Information,
                MessageKind.Warning => MessageBoxIcon.Warning,
                MessageKind.Error => MessageBoxIcon.Error,
                _ => throw new ArgumentOutOfRangeException(nameof(kind))
            });
    }

    public async Task<bool> ConfirmAsync(
        string message,
        string title,
        string? confirmText = null,
        string? cancelText = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return await dialogs.ShowMessageBoxAsync(
            message,
            title,
            MessageBoxIcon.Warning,
            new MessageBoxButton<bool>(cancelText ?? localization[L10n.CommonCancel], false) { IsCancel = true },
            new MessageBoxButton<bool>(confirmText ?? localization[L10n.CommonOk], true) { IsDefault = true });
    }

    public Task<UnsavedCloseChoice> ConfirmUnsavedCloseAsync(string documentTitle) =>
        dialogs.ShowMessageBoxAsync(
            localization.Format(L10n.PromptUnsavedMessage, ("title", documentTitle)),
            localization[L10n.PromptUnsavedTitle],
            MessageBoxIcon.Warning,
            new MessageBoxButton<UnsavedCloseChoice>(localization[L10n.CommonCancel], UnsavedCloseChoice.Cancel) { IsCancel = true },
            new MessageBoxButton<UnsavedCloseChoice>(localization[L10n.PromptUnsavedDiscard], UnsavedCloseChoice.Discard),
            new MessageBoxButton<UnsavedCloseChoice>(localization[L10n.CommonSave], UnsavedCloseChoice.Save) { IsDefault = true });

    public Task<SaveConflictChoice> ConfirmSaveConflictAsync(string documentTitle, DocumentExternalStatus externalStatus)
    {
        var isDeleted = externalStatus == DocumentExternalStatus.DeletedExternally;
        var title = isDeleted
            ? localization[L10n.EditorExternalDeletedTitle]
            : localization[L10n.EditorExternalModifiedTitle];
        var message = isDeleted
            ? localization.Format(L10n.PromptSaveDeletedConflictMessage, ("title", documentTitle))
            : localization.Format(L10n.PromptSaveModifiedConflictMessage, ("title", documentTitle));
        var overwriteLabel = isDeleted
            ? localization[L10n.EditorExternalActionRecreate]
            : localization[L10n.EditorExternalActionOverwrite];

        return dialogs.ShowMessageBoxAsync(
            message,
            title,
            MessageBoxIcon.Warning,
            new MessageBoxButton<SaveConflictChoice>(localization[L10n.CommonCancel], SaveConflictChoice.Cancel) { IsCancel = true },
            new MessageBoxButton<SaveConflictChoice>(localization[L10n.CommandDocumentSaveAs], SaveConflictChoice.SaveAs),
            new MessageBoxButton<SaveConflictChoice>(overwriteLabel, SaveConflictChoice.Overwrite) { IsDefault = true });
    }

    public Task<string?> PromptAsync(
        string title,
        string? placeholder = null,
        string? initialValue = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ShowPromptCoreAsync(dialogs, title, placeholder, initialValue, titleBarRightContent: null);
    }

    internal static async Task<string?> ShowPromptCoreAsync(
        IDialogHost dialogs,
        string title,
        string? placeholder,
        string? initialValue,
        Control? titleBarRightContent)
    {
        var input = new TextBox
        {
            Text = initialValue ?? string.Empty,
            PlaceholderText = placeholder ?? string.Empty,
            MinWidth = 320
        };
        var panel = new StackPanel
        {
            Spacing = 8,
            Margin = new Thickness(4),
            Children = { input }
        };

        input.AttachedToVisualTree += (_, _) =>
        {
            input.Focus();
            input.SelectAll();
        };

        var result = await dialogs.ShowStandardAsync(
            panel,
            options: new DialogOptions
            {
                Title = title,
                Buttons = DialogButton.OKCancel,
                TitleBarRightContent = titleBarRightContent
            });

        return result == DialogResult.OK && !string.IsNullOrWhiteSpace(input.Text)
            ? input.Text.Trim()
            : null;
    }
}

internal sealed class ScopedExtensionDialogs(
    IDialogHost dialogs,
    ILocalization localization,
    ScopedLocalizationKey extensionDisplayName) : IDialogs
{
    public async Task ShowContentAsync(string title, Control content, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _ = await dialogs.ShowStandardAsync(
            content,
            options: new DialogOptions
            {
                Title = title,
                Buttons = DialogButton.OK,
                TitleBarRightContent = CreateAttributionBadge()
            });
    }

    public async Task<QuickPickResult<T>> PickAsync<T>(
        IReadOnlyList<QuickPickItem<T>> items,
        QuickPickOptions<T>? options = null,
        CancellationToken cancellationToken = default)
    {
        var picked = await dialogs.ShowQuickPickAsync(items, options, cancellationToken);
        return picked is null ? PickCanceled.Instance : new QuickPickSelected<T>(picked);
    }

    public async Task ShowMessageAsync(
        string message,
        string? title = null,
        MessageKind kind = MessageKind.Information,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _ = await dialogs.ShowMessageBoxAsync(
            message,
            title,
            kind switch
            {
                MessageKind.Information => MessageBoxIcon.Information,
                MessageKind.Warning => MessageBoxIcon.Warning,
                MessageKind.Error => MessageBoxIcon.Error,
                _ => throw new ArgumentOutOfRangeException(nameof(kind))
            },
            MessageBoxButton.OK,
            titleBarRightContent: CreateAttributionBadge());
    }

    public async Task<bool> ConfirmAsync(
        string message,
        string title,
        string? confirmText = null,
        string? cancelText = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return await dialogs.ShowMessageBoxAsync(
            message,
            title,
            MessageBoxIcon.Warning,
            titleBarRightContent: CreateAttributionBadge(),
            new MessageBoxButton<bool>(cancelText ?? localization[L10n.CommonCancel], false) { IsCancel = true },
            new MessageBoxButton<bool>(confirmText ?? localization[L10n.CommonOk], true) { IsDefault = true });
    }

    public Task<string?> PromptAsync(
        string title,
        string? placeholder = null,
        string? initialValue = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return JewelWorkbenchPrompts.ShowPromptCoreAsync(
            dialogs,
            title,
            placeholder,
            initialValue,
            CreateAttributionBadge());
    }

    private Control CreateAttributionBadge()
    {
        var prefix = new TextBlock
        {
            Text = localization[L10n.DialogExtensionSourcePrefix],
            Classes = { "small", "info" },
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center
        };

        var name = new TextBlock
        {
            Text = localization[extensionDisplayName],
            Classes = { "small", "medium" },
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center
        };

        var stack = new StackPanel
        {
            Orientation = Avalonia.Layout.Orientation.Horizontal,
            Spacing = 5,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            Children = { prefix, name }
        };

        var border = new Border
        {
            CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(7, 2),
            Margin = new Thickness(0, 0, 4, 0),
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            Child = stack
        };

        border.Bind(Border.BackgroundProperty, border.GetResourceObservable("JewelLayer2BackgroundBrush"));
        border.Bind(Border.BorderBrushProperty, border.GetResourceObservable("JewelSubtleSeparatorBrush"));
        return border;
    }
}
