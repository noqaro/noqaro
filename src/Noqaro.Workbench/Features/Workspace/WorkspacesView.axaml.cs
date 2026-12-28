using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace Noqaro.Workbench.Features.Workspace;

internal sealed partial class WorkspacesView : UserControl
{
    public WorkspacesView()
    {
        InitializeComponent();
    }

    private void OnInlineTextBoxPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == IsVisibleProperty && sender is TextBox { IsVisible: true } tb)
        {
            Dispatcher.UIThread.Post(() =>
            {
                tb.Focus();
                tb.SelectAll();
            });
        }
    }

    private void OnWorkspaceNameDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (sender is Control { DataContext: WorkspaceGroupItemViewModel group })
        {
            e.Handled = true;
            group.BeginRename();
        }
    }

    private async void OnWorkspaceNameEditKeyDown(object? sender, KeyEventArgs e)
    {
        if (sender is not Control { DataContext: WorkspaceGroupItemViewModel group })
            return;

        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            await group.CommitRenameAsync();
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            group.CancelRename();
        }
    }

    private async void OnWorkspaceNameEditLostFocus(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: WorkspaceGroupItemViewModel group })
            await group.CommitRenameAsync();
    }

    private async void OnPathVarFlyoutEditKeyDown(object? sender, KeyEventArgs e)
    {
        if (sender is not Control { DataContext: PathVariableFlyoutRowViewModel row })
            return;

        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            await row.CommitIfChangedAsync();
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            row.CancelEdit();
        }
    }

    private async void OnPathVarFlyoutEditLostFocus(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: PathVariableFlyoutRowViewModel row })
            await row.CommitIfChangedAsync();
    }

    private void OnUndefinedVarClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { DataContext: WorkspaceMountItemViewModel mount } trigger)
            return;

        var groupContainer = FindAncestor<StackPanel>(trigger, static sp => sp.DataContext is WorkspaceGroupItemViewModel);
        if (groupContainer?.DataContext is WorkspaceGroupItemViewModel group && mount.VariableName is { } varName)
            group.PrefillLocalVariable(varName);

        var flyoutHost = FindDescendant<Button>(groupContainer, static b => b.Name == "WorkspaceVarsButton");
        flyoutHost?.Flyout?.ShowAt(flyoutHost);
    }

    private async void OnFlyoutRowBrowseClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { DataContext: PathVariableFlyoutRowViewModel row, Tag: Button hostBtn })
            return;

        await row.BrowseCommand.ExecuteAsync(null);
        ReopenFlyoutAfterPicker(hostBtn);
    }

    private async void OnNewGlobalBrowseClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { DataContext: WorkspacesViewModel vm, Tag: Button hostBtn })
            return;

        await vm.BrowseNewGlobalVarCommand.ExecuteAsync(null);
        ReopenFlyoutAfterPicker(hostBtn);
    }

    private async void OnNewLocalBrowseClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { DataContext: WorkspaceGroupItemViewModel group, Tag: Button hostBtn })
            return;

        await group.BrowseNewLocalVarCommand.ExecuteAsync(null);
        ReopenFlyoutAfterPicker(hostBtn);
    }

    private static void ReopenFlyoutAfterPicker(Button hostBtn)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (hostBtn.IsLoaded)
                hostBtn.Flyout?.ShowAt(hostBtn);
        });
    }

    private static T? FindAncestor<T>(Control? current, Func<T, bool>? predicate = null) where T : Control
    {
        while (current is not null)
        {
            if (current is T match && (predicate is null || predicate(match)))
                return match;
            current = current.Parent as Control;
        }
        return null;
    }

    private static T? FindDescendant<T>(Control? root, Func<T, bool> predicate) where T : Control
    {
        if (root is null)
            return null;

        if (root is T match && predicate(match))
            return match;

        if (root is Panel panel)
        {
            foreach (var child in panel.Children)
            {
                if (FindDescendant(child, predicate) is { } found)
                    return found;
            }
        }
        else if (root is Decorator { Child: Control decChild })
        {
            return FindDescendant(decChild, predicate);
        }
        else if (root is ContentControl { Content: Control contentChild })
        {
            return FindDescendant(contentChild, predicate);
        }

        return null;
    }
}
