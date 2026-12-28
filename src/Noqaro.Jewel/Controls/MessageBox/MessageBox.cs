using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;

namespace Noqaro.Jewel.Controls;

public static class MessageBox
{
    public static Task<MessageBoxResult> ShowAsync(
        string message,
        string? title = null,
        MessageBoxIcon icon = MessageBoxIcon.None,
        MessageBoxButton button = MessageBoxButton.OK,
        string? styleClass = null) =>
        ShowAsync(null, message, title, icon, button, styleClass);

    public static async Task<MessageBoxResult> ShowAsync(
        Visual? owner,
        string message,
        string? title = null,
        MessageBoxIcon icon = MessageBoxIcon.None,
        MessageBoxButton button = MessageBoxButton.OK,
        string? styleClass = null,
        object? titleBarRightContent = null)
    {
        var choices = GetChoices(button);
        var result = await ShowCoreAsync(owner, message, title, icon, choices, styleClass, titleBarRightContent);
        return result is MessageBoxResult r ? r : MessageBoxResult.None;
    }

    public static Task<T?> ShowAsync<T>(
        string message,
        string? title,
        MessageBoxIcon icon,
        params MessageBoxButton<T>[] buttons) =>
        ShowAsync(null, message, title, icon, buttons);

    public static async Task<T?> ShowAsync<T>(
        Visual? owner,
        string message,
        string? title,
        MessageBoxIcon icon,
        object? titleBarRightContent,
        params MessageBoxButton<T>[] buttons)
    {
        if (buttons.Length == 0)
        {
            throw new ArgumentException("MessageBox requires at least one button.", nameof(buttons));
        }

        var choices = buttons
            .Select(static b => new MessageBoxChoice(b.Text, b.Value, b.IsDefault, b.IsCancel, b.IsDestructive, b.OnClick))
            .ToArray();
        var result = await ShowCoreAsync(owner, message, title, icon, choices, styleClass: null, titleBarRightContent);
        return result is T value ? value : default;
    }

    public static Task<T?> ShowAsync<T>(
        Visual? owner,
        string message,
        string? title,
        MessageBoxIcon icon,
        params MessageBoxButton<T>[] buttons) =>
        ShowAsync(owner, message, title, icon, titleBarRightContent: null, buttons);

    private static IReadOnlyList<MessageBoxChoice> GetChoices(MessageBoxButton button) => button switch
    {
        MessageBoxButton.OK =>
        [
            new MessageBoxChoice("OK", MessageBoxResult.OK, IsDefault: true, IsCancel: true, IsDestructive: false, OnClick: null),
        ],
        MessageBoxButton.OKCancel =>
        [
            new MessageBoxChoice("OK", MessageBoxResult.OK, IsDefault: true, IsCancel: false, IsDestructive: false, OnClick: null),
            new MessageBoxChoice("Cancel", MessageBoxResult.Cancel, IsDefault: false, IsCancel: true, IsDestructive: false, OnClick: null),
        ],
        MessageBoxButton.YesNo =>
        [
            new MessageBoxChoice("Yes", MessageBoxResult.Yes, IsDefault: true, IsCancel: false, IsDestructive: false, OnClick: null),
            new MessageBoxChoice("No", MessageBoxResult.No, IsDefault: false, IsCancel: false, IsDestructive: false, OnClick: null),
        ],
        MessageBoxButton.YesNoCancel =>
        [
            new MessageBoxChoice("Yes", MessageBoxResult.Yes, IsDefault: true, IsCancel: false, IsDestructive: false, OnClick: null),
            new MessageBoxChoice("No", MessageBoxResult.No, IsDefault: false, IsCancel: false, IsDestructive: false, OnClick: null),
            new MessageBoxChoice("Cancel", MessageBoxResult.Cancel, IsDefault: false, IsCancel: true, IsDestructive: false, OnClick: null),
        ],
        _ => throw new ArgumentOutOfRangeException(nameof(button)),
    };

    private static async Task<object?> ShowCoreAsync(
        Visual? owner,
        string message,
        string? title,
        MessageBoxIcon icon,
        IReadOnlyList<MessageBoxChoice> choices,
        string? styleClass,
        object? titleBarRightContent = null)
    {
        Dispatcher.UIThread.VerifyAccess();
        var window = new MessageBoxWindow(message, title, icon, choices);
        if (titleBarRightContent is not null)
        {
            window.TitleBarRightContent = titleBarRightContent;
        }
        if (!string.IsNullOrWhiteSpace(styleClass))
        {
            window.Classes.AddRange(styleClass.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        }

        if (Dialog.ResolveOwner(owner) is { IsVisible: true } ownerWindow)
        {
            Dialog.Prepare(window, ownerWindow);
            window.ShowInTaskbar = false;
            await window.ShowDialog(ownerWindow);
        }
        else
        {
            var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            window.Closed += (_, _) => closed.TrySetResult();
            window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            window.Show();
            await closed.Task;
        }

        window.Error?.Throw();
        return window.Result;
    }
}
