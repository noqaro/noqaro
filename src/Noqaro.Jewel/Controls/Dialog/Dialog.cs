using System.Collections.Concurrent;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Templates;

namespace Noqaro.Jewel.Controls;

public static class Dialog
{
    private sealed record SingleInstanceEntry(DialogWindow Window, Task<object?> CompletionTask);

    private static readonly ConcurrentDictionary<string, SingleInstanceEntry> OpenSingleInstances = new(StringComparer.Ordinal);

    public static DialogWindow ShowCustom<TView, TViewModel>(TViewModel? vm, Visual? owner = null, DialogOptions? options = null)
        where TView : Control, new() =>
        ShowCustom(new TView(), vm, owner, options);

    public static DialogWindow ShowCustom(Control view, object? vm, Visual? owner = null, DialogOptions? options = null)
    {
        options ??= DialogOptions.Default;
        if (TryActivateExisting(options.SingleInstanceKey) is { } existing)
        {
            return existing.Window;
        }

        var window = CreateCustom(view, vm, options);
        _ = TrackWindow(window, options.SingleInstanceKey);
        Show(window, owner);
        return window;
    }

    public static DialogWindow ShowCustom(object vm, Visual? owner = null, DialogOptions? options = null) =>
        ShowCustom(BuildView(vm, owner), vm, owner, options);

    public static Task<TResult?> ShowCustomAsync<TView, TViewModel, TResult>(TViewModel? vm, Visual? owner = null, DialogOptions? options = null)
        where TView : Control, new() =>
        ShowCustomAsync<TResult>(new TView(), vm, owner, options);

    public static async Task<TResult?> ShowCustomAsync<TResult>(Control view, object? vm, Visual? owner = null, DialogOptions? options = null)
    {
        options ??= DialogOptions.Default;
        if (TryActivateExisting(options.SingleInstanceKey) is { } existing)
        {
            var existingResult = await existing.CompletionTask;
            return existingResult is TResult typed ? typed : default;
        }

        var window = CreateCustom(view, vm, options);
        var completion = TrackWindow(window, options.SingleInstanceKey);
        return await ShowAsync<TResult>(window, owner, completion, default);
    }

    public static Task<TResult?> ShowCustomAsync<TResult>(object vm, Visual? owner = null, DialogOptions? options = null) =>
        ShowCustomAsync<TResult>(BuildView(vm, owner), vm, owner, options);

    public static StandardDialogWindow ShowStandard<TView, TViewModel>(TViewModel? vm, Visual? owner = null, DialogOptions? options = null)
        where TView : Control, new() =>
        ShowStandard(new TView(), vm, owner, options);

    public static StandardDialogWindow ShowStandard(Control view, object? vm, Visual? owner = null, DialogOptions? options = null)
    {
        options ??= DialogOptions.Default;
        if (TryActivateExisting(options.SingleInstanceKey) is { Window: StandardDialogWindow existing })
        {
            return existing;
        }

        var window = CreateStandard(view, vm, options);
        _ = TrackWindow(window, options.SingleInstanceKey);
        Show(window, owner);
        return window;
    }

    public static Task<DialogResult> ShowStandardAsync<TView, TViewModel>(TViewModel? vm, Visual? owner = null, DialogOptions? options = null)
        where TView : Control, new() =>
        ShowStandardAsync(new TView(), vm, owner, options);

    public static async Task<DialogResult> ShowStandardAsync(Control view, object? vm, Visual? owner = null, DialogOptions? options = null)
    {
        options ??= DialogOptions.Default;
        if (TryActivateExisting(options.SingleInstanceKey) is { } existing)
        {
            var existingResult = await existing.CompletionTask;
            return existingResult is DialogResult r ? r : DialogResult.None;
        }

        var window = CreateStandard(view, vm, options);
        var completion = TrackWindow(window, options.SingleInstanceKey);
        return await ShowAsync<DialogResult>(window, owner, completion, DialogResult.None);
    }

    public static Task<DialogResult> ShowStandardAsync(object vm, Visual? owner = null, DialogOptions? options = null) =>
        ShowStandardAsync(BuildView(vm, owner), vm, owner, options);

    private static DialogWindow CreateCustom(Control view, object? vm, DialogOptions options)
    {
        var window = new DialogWindow { Content = view, DataContext = vm };
        window.IsCloseButtonVisible = options.IsCloseButtonVisible ?? vm is IDialogContext;
        Configure(window, options);
        return window;
    }

    private static StandardDialogWindow CreateStandard(Control view, object? vm, DialogOptions options)
    {
        var window = new StandardDialogWindow
        {
            Content = view,
            DataContext = vm,
            Buttons = options.Buttons,
            Mode = options.Mode,
        };
        window.IsCloseButtonVisible = options.IsCloseButtonVisible
            ?? (vm is IDialogContext || DialogFooter.GetDefaultCloseButtonVisible(options.Buttons));
        window.AlwaysShowFooterBorder = options.AlwaysShowFooterBorder;
        window.Footer.HelpCommand = options.HelpCommand;
        window.Footer.LeftContent = options.LeftFooterContent;
        if (!string.IsNullOrEmpty(options.OkButtonText))
        {
            window.Footer.OkButtonText = options.OkButtonText;
        }
        if (!string.IsNullOrEmpty(options.CancelButtonText))
        {
            window.Footer.CancelButtonText = options.CancelButtonText;
        }
        if (!string.IsNullOrEmpty(options.ApplyButtonText))
        {
            window.Footer.ApplyButtonText = options.ApplyButtonText;
        }
        if (!string.IsNullOrEmpty(options.YesButtonText))
        {
            window.Footer.YesButtonText = options.YesButtonText;
        }
        if (!string.IsNullOrEmpty(options.NoButtonText))
        {
            window.Footer.NoButtonText = options.NoButtonText;
        }

        Configure(window, options);
        return window;
    }

    private static void Configure(DialogWindow window, DialogOptions options)
    {
        if (options.Title is not null)
        {
            window.Title = options.Title;
        }

        window.ShowInTaskbar = options.ShowInTaskbar;
        window.CanResize = options.CanResize;
        window.CanDragMove = options.CanDragMove;
        window.InitialFocusTarget = options.InitialFocusTarget;
        if (options.TitleBarLeftContent is not null)
        {
            window.TitleBarLeftContent = options.TitleBarLeftContent;
        }
        if (options.TitleBarRightContent is not null)
        {
            window.TitleBarRightContent = options.TitleBarRightContent;
        }
        if (options.TitleBarGradientStartColor is { } gradientStart)
        {
            window.TitleBarGradientStartColor = gradientStart;
        }
        if (options.Padding is { } padding)
        {
            window.Padding = padding;
        }
        ScrollViewer.SetHorizontalScrollBarVisibility(window, options.HorizontalScrollBarVisibility);
        ScrollViewer.SetVerticalScrollBarVisibility(window, options.VerticalScrollBarVisibility);

        var (presetW, presetH) = options.SizePreset switch
        {
            DialogSizePreset.Small => (350.0, 250.0),
            DialogSizePreset.Medium => (500.0, 350.0),
            DialogSizePreset.Large => (750.0, 525.0),
            _ => (double.NaN, double.NaN),
        };

        var targetW = options.Width ?? presetW;
        var targetH = options.Height ?? presetH;
        if (!double.IsNaN(targetW) || !double.IsNaN(targetH))
        {
            window.SizeToContent = !double.IsNaN(targetW) && !double.IsNaN(targetH)
                ? SizeToContent.Manual
                : !double.IsNaN(targetW)
                    ? SizeToContent.Height
                    : SizeToContent.Width;
            if (!double.IsNaN(targetW))
            {
                window.Width = targetW;
            }
            if (!double.IsNaN(targetH))
            {
                window.Height = targetH;
            }
        }

        if (options.MinWidth is { } minW)
        {
            window.MinWidth = minW;
        }
        if (options.MinHeight is { } minH)
        {
            window.MinHeight = minH;
        }

        window.WindowStartupLocation = options.StartupLocation;
        if (options.StartupLocation == WindowStartupLocation.Manual)
        {
            if (options.Position is { } position)
            {
                window.Position = position;
            }
            else
            {
                window.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            }
        }

        if (!string.IsNullOrWhiteSpace(options.StyleClass))
        {
            window.Classes.AddRange(options.StyleClass.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        }
    }

    private static SingleInstanceEntry? TryActivateExisting(string? key)
    {
        if (string.IsNullOrEmpty(key))
        {
            return null;
        }

        if (OpenSingleInstances.TryGetValue(key, out var existing))
        {
            existing.Window.Activate();
            return existing;
        }

        return null;
    }

    private static Task<object?> TrackWindow(DialogWindow window, string? key)
    {
        var tcs = new TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously);
        SingleInstanceEntry? entry = null;
        if (!string.IsNullOrEmpty(key))
        {
            entry = new SingleInstanceEntry(window, tcs.Task);
            OpenSingleInstances[key] = entry;
        }

        window.Closed += (_, _) =>
        {
            if (entry is not null)
            {
                OpenSingleInstances.TryRemove(new KeyValuePair<string, SingleInstanceEntry>(key!, entry));
            }

            tcs.TrySetResult(window.CloseResult);
        };

        return tcs.Task;
    }

    private static void Show(DialogWindow window, Visual? owner)
    {
        if (ResolveOwner(owner) is { IsVisible: true } ownerWindow)
        {
            Prepare(window, ownerWindow);
            window.Show(ownerWindow);
        }
        else
        {
            window.Show();
        }
    }

    private static async Task<TResult?> ShowAsync<TResult>(
        DialogWindow window,
        Visual? owner,
        Task<object?> completion,
        TResult? fallback)
    {
        if (ResolveOwner(owner) is { IsVisible: true } ownerWindow)
        {
            Prepare(window, ownerWindow);
            var modalResult = await window.ShowDialog<object?>(ownerWindow);
            if (modalResult is TResult typedModal)
            {
                return typedModal;
            }

            return window.CloseResult is TResult typedClose ? typedClose : fallback;
        }

        window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        window.Show();
        var raw = await completion;
        return raw is TResult typed ? typed : fallback;
    }

    internal static void Prepare(DialogWindow window, Window owner)
    {
        window.Icon ??= owner.Icon;
        if (owner.Screens.ScreenFromWindow(owner) is { } screen)
        {
            var maxH = screen.WorkingArea.Height / screen.Scaling * 0.9;
            window.MaxHeight = Math.Min(window.MaxHeight, maxH);
        }
    }

    internal static Window? ResolveOwner(Visual? owner)
    {
        if (owner is not null && TopLevel.GetTopLevel(owner) is Window window)
        {
            return window;
        }

        var lifetime = Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime;
        return lifetime?.Windows.FirstOrDefault(w => w.IsActive) ?? lifetime?.MainWindow;
    }

    internal static Control BuildView(object vm, Visual? owner)
    {
        var anchor = owner as Control ?? ResolveOwner(owner);
        var template = anchor?.FindDataTemplate(vm)
            ?? Application.Current?.DataTemplates.FirstOrDefault(t => t.Match(vm));
        var view = template?.Build(vm) ?? new ContentControl { Content = vm };
        view.DataContext = vm;
        return view;
    }
}
