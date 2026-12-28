using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Noqaro.Workbench.Runtime;
using Noqaro.Workbench.Editors;
using R3;

namespace Noqaro.Workbench.Features.Workspace;

public partial class FileExplorer : UserControl
{
    private IDisposable? _focusSearchSubscription;

    public FileExplorer() => InitializeComponent();

    private FileExplorerViewModel? ViewModel => DataContext as FileExplorerViewModel;

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        _focusSearchSubscription?.Dispose();
        _focusSearchSubscription = ViewModel?.FocusSearchRequested.Subscribe(_ => FocusSearchBox());
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _focusSearchSubscription?.Dispose();
        _focusSearchSubscription = null;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || ViewModel is not { } vm)
            return;

        if (e.Key == Key.F && e.KeyModifiers == KeyModifiers.Control && vm.HasWorkspace)
        {
            vm.OpenSearchBar();
            e.Handled = true;
        }
        else if (e.Key == Key.F1 && e.KeyModifiers == KeyModifiers.Alt && vm.HasWorkspace)
        {
            vm.LocateActiveFileAsync().ObserveBackground();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && vm.IsSearchOpen)
        {
            vm.CloseSearchBar();
            ExplorerGrid.Focus();
            e.Handled = true;
        }
    }

    private void FocusSearchBox() =>
        Dispatcher.UIThread.Post(() =>
        {
            ExplorerSearchBox.Focus();
            ExplorerSearchBox.SelectAll();
        }, DispatcherPriority.Input);

    private void OnSearchKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && ViewModel is { } vm)
        {
            vm.CloseSearchBar();
            ExplorerGrid.Focus();
            e.Handled = true;
        }
    }

    private void OnCloseSearchClicked(object? sender, RoutedEventArgs e)
    {
        ViewModel?.CloseSearchBar();
        ExplorerGrid.Focus();
    }

    private void OnOpenDocumentSelected(object? sender, SelectionChangedEventArgs e)
    {
        if (ViewModel is { } vm && e.AddedItems.Count > 0 && e.AddedItems[0] is DocumentTab tab)
            vm.SelectOpenDocument(tab);
    }

    private void OnTreeDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (ViewModel is not { SelectedNode: { } node } vm)
            return;

        if (node.IsDirectory)
        {
            if (node.CanConnectMount)
                vm.ConnectMountCommand.ExecuteAsync(node).ObserveBackground();
            else if (!node.IsDegraded)
                node.IsExpanded = !node.IsExpanded;
        }
        else
        {
            vm.OpenFileAsync(node).ObserveBackground();
        }
    }

    private void OnTreeKeyDown(object? sender, KeyEventArgs e)
    {
        if (ViewModel is not { SelectedNode: { } node } vm)
            return;

        switch (e.Key)
        {
            case Key.Enter when node.CanConnectMount:
                vm.ConnectMountCommand.ExecuteAsync(node).ObserveBackground();
                e.Handled = true;
                break;

            case Key.Enter when !node.IsDirectory:
                vm.OpenFileAsync(node).ObserveBackground();
                e.Handled = true;
                break;

            case Key.Delete when node.CanMutateNode:
                vm.DeleteSelectedCommand.Execute(null);
                e.Handled = true;
                break;
        }
    }
}
