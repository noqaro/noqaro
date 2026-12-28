using System.Collections.Specialized;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Noqaro.Jewel.Controls;

namespace Noqaro.Workbench.Shell.Pickers;

public partial class PathPickerDialog : UserControl
{
    private PathPickerViewModel? _observedViewModel;
    private bool _scrollBreadcrumbsToEnd = true;

    public PathPickerDialog()
    {
        InitializeComponent();
        ConfigureSortableColumns();
        AddHandler(KeyDownEvent, OnDialogKeyDown, RoutingStrategies.Tunnel);
        DataContextChanged += OnDialogDataContextChanged;
        DetachedFromVisualTree += OnDialogDetachedFromVisualTree;
    }

    private PathPickerViewModel? ViewModel => DataContext as PathPickerViewModel;

    private void OnDialogDataContextChanged(object? sender, EventArgs e)
    {
        if (_observedViewModel is not null)
            _observedViewModel.Breadcrumbs.CollectionChanged -= OnBreadcrumbsChanged;

        _observedViewModel = ViewModel;
        if (_observedViewModel is not null)
        {
            _observedViewModel.Breadcrumbs.CollectionChanged += OnBreadcrumbsChanged;
            ScheduleScrollBreadcrumbsToEnd();
        }
    }

    private void OnDialogDetachedFromVisualTree(object? sender, VisualTreeAttachmentEventArgs e)
    {
        if (_observedViewModel is not null)
        {
            _observedViewModel.Breadcrumbs.CollectionChanged -= OnBreadcrumbsChanged;
            _observedViewModel = null;
        }
    }

    private void OnBreadcrumbsChanged(object? sender, NotifyCollectionChangedEventArgs e) =>
        ScheduleScrollBreadcrumbsToEnd();

    private void ScheduleScrollBreadcrumbsToEnd()
    {
        _scrollBreadcrumbsToEnd = true;
        Dispatcher.UIThread.Post(ScrollBreadcrumbsToEnd, DispatcherPriority.Render);
    }

    private void ScrollBreadcrumbsToEnd()
    {
        var maxOffset = Math.Max(0, BreadcrumbScroll.Extent.Width - BreadcrumbScroll.Viewport.Width);
        BreadcrumbScroll.Offset = new Vector(maxOffset, 0);
        UpdateBreadcrumbFades();
    }

    private void OnBreadcrumbScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (_scrollBreadcrumbsToEnd && (e.ExtentDelta.X != 0 || e.ViewportDelta.X != 0))
        {
            var maxOffset = Math.Max(0, BreadcrumbScroll.Extent.Width - BreadcrumbScroll.Viewport.Width);
            if (Math.Abs(BreadcrumbScroll.Offset.X - maxOffset) > 0.5)
            {
                BreadcrumbScroll.Offset = new Vector(maxOffset, 0);
                return;
            }
        }

        UpdateBreadcrumbFades();
    }

    private void OnBreadcrumbWheelChanged(object? sender, PointerWheelEventArgs e)
    {
        var maxOffset = Math.Max(0, BreadcrumbScroll.Extent.Width - BreadcrumbScroll.Viewport.Width);
        if (maxOffset <= 0.5)
            return;

        _scrollBreadcrumbsToEnd = false;
        var delta = Math.Abs(e.Delta.X) > Math.Abs(e.Delta.Y) ? -e.Delta.X : -e.Delta.Y;
        var nextX = Math.Clamp(BreadcrumbScroll.Offset.X + delta * 48, 0, maxOffset);
        BreadcrumbScroll.Offset = new Vector(nextX, 0);
        UpdateBreadcrumbFades();
        e.Handled = true;
    }

    private void UpdateBreadcrumbFades()
    {
        var maxOffset = Math.Max(0, BreadcrumbScroll.Extent.Width - BreadcrumbScroll.Viewport.Width);
        BreadcrumbLeftFade.IsVisible = BreadcrumbScroll.Offset.X > 1;
        BreadcrumbRightFade.IsVisible = maxOffset - BreadcrumbScroll.Offset.X > 1;
    }

    private void ConfigureSortableColumns()
    {
        if (EntriesGrid.Columns.ElementAtOrDefault(0) is TreeDataGridTemplateColumn nameCol)
        {
            nameCol.CompareAscending = static (l, r) => CompareEntries(l as PathPickerEntryItem, r as PathPickerEntryItem, ascending: true, static (a, b) =>
                StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name));
            nameCol.CompareDescending = static (l, r) => CompareEntries(l as PathPickerEntryItem, r as PathPickerEntryItem, ascending: false, static (a, b) =>
                StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name));
        }

        if (EntriesGrid.Columns.ElementAtOrDefault(1) is TreeDataGridTemplateColumn modifiedCol)
        {
            modifiedCol.CompareAscending = static (l, r) => CompareEntries(l as PathPickerEntryItem, r as PathPickerEntryItem, ascending: true, static (a, b) =>
                Nullable.Compare(a.ModifiedAt, b.ModifiedAt));
            modifiedCol.CompareDescending = static (l, r) => CompareEntries(l as PathPickerEntryItem, r as PathPickerEntryItem, ascending: false, static (a, b) =>
                Nullable.Compare(a.ModifiedAt, b.ModifiedAt));
        }

        if (EntriesGrid.Columns.ElementAtOrDefault(2) is TreeDataGridTemplateColumn sizeCol)
        {
            sizeCol.CompareAscending = static (l, r) => CompareEntries(l as PathPickerEntryItem, r as PathPickerEntryItem, ascending: true, static (a, b) =>
                Nullable.Compare(a.Size, b.Size));
            sizeCol.CompareDescending = static (l, r) => CompareEntries(l as PathPickerEntryItem, r as PathPickerEntryItem, ascending: false, static (a, b) =>
                Nullable.Compare(a.Size, b.Size));
        }
    }

    private static int CompareEntries(
        PathPickerEntryItem? left,
        PathPickerEntryItem? right,
        bool ascending,
        Func<PathPickerEntryItem, PathPickerEntryItem, int> compare)
    {
        if (left is null && right is null) return 0;
        if (left is null) return -1;
        if (right is null) return 1;

        var dirCmp = right.IsDirectory.CompareTo(left.IsDirectory);
        if (dirCmp != 0)
            return dirCmp;

        var cmp = compare(left, right);
        if (cmp == 0)
            cmp = StringComparer.OrdinalIgnoreCase.Compare(left.Name, right.Name);

        return ascending ? cmp : -cmp;
    }

    private void OnDialogKeyDown(object? sender, KeyEventArgs e)
    {
        if (ViewModel is not { } vm)
            return;

        if (e.Key == Key.L && e.KeyModifiers == KeyModifiers.Control)
        {
            vm.BeginEditAddressCommand.Execute(null);
            FocusAddressTextBox();
            e.Handled = true;
            return;
        }

        if (e.Key == Key.N && e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift) && vm.CanCreateFolder)
        {
            vm.BeginNewFolderCommand.Execute(null);
            FocusNewFolderTextBox();
            e.Handled = true;
            return;
        }

        if (e.Key == Key.F5 && e.KeyModifiers == KeyModifiers.None)
        {
            vm.RefreshCommand.Execute(null);
            e.Handled = true;
            return;
        }

        if (e.KeyModifiers == KeyModifiers.Alt)
        {
            switch (e.Key)
            {
                case Key.Left when vm.CanGoBack:
                    vm.GoBackCommand.Execute(null);
                    e.Handled = true;
                    break;
                case Key.Right when vm.CanGoForward:
                    vm.GoForwardCommand.Execute(null);
                    e.Handled = true;
                    break;
                case Key.Up when vm.CanGoUp:
                    vm.GoUpCommand.Execute(null);
                    e.Handled = true;
                    break;
                case Key.I:
                    vm.ToggleDetailsCommand.Execute(null);
                    e.Handled = true;
                    break;
            }
        }
    }

    private void OnAddressBarPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.Source is Button || (e.Source is Control c && FindAncestorButton(c) is not null))
            return;

        if (ViewModel is { } vm)
        {
            vm.BeginEditAddressCommand.Execute(null);
            FocusAddressTextBox();
            e.Handled = true;
        }
    }

    private static Button? FindAncestorButton(Control control)
    {
        var current = control.Parent;
        while (current is not null)
        {
            if (current is Button button)
                return button;
            current = current.Parent;
        }
        return null;
    }

    private void FocusAddressTextBox() =>
        Dispatcher.UIThread.Post(() =>
        {
            AddressTextBox.Focus();
            AddressTextBox.SelectAll();
        }, DispatcherPriority.Input);

    private void FocusNewFolderTextBox() =>
        Dispatcher.UIThread.Post(() =>
        {
            NewFolderTextBox.Focus();
            NewFolderTextBox.SelectAll();
        }, DispatcherPriority.Input);

    private void OnAddressKeyDown(object? sender, KeyEventArgs e)
    {
        if (ViewModel is not { } vm)
            return;

        if (e.Key == Key.Enter)
        {
            vm.CommitAddressCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            vm.CancelEditAddressCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void OnAddressLostFocus(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is { IsEditingAddress: true } vm)
            vm.CancelEditAddressCommand.Execute(null);
    }

    private void OnNewFolderKeyDown(object? sender, KeyEventArgs e)
    {
        if (ViewModel is not { } vm)
            return;

        if (e.Key == Key.Enter)
        {
            vm.CommitNewFolderCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            vm.CancelNewFolderCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void OnFileNameKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && ViewModel is { CanOpen: true } vm)
        {
            vm.OpenCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void OnEntriesDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (ViewModel is not { } vm)
            return;

        // Hit-test the double-tapped row so headers and empty grid space don't activate stale selection.
        if (FindEntryFromSource(e.Source) is { } item)
        {
            vm.ActivateItem(item);
            e.Handled = true;
        }
    }

    private static PathPickerEntryItem? FindEntryFromSource(object? source)
    {
        var visual = source as Visual;
        while (visual is not null)
        {
            if (visual is StyledElement { DataContext: PathPickerEntryItem item })
                return item;

            if (visual is TreeDataGrid)
                return null;

            visual = visual.GetVisualParent();
        }

        return null;
    }

    private void OnEntriesKeyDown(object? sender, KeyEventArgs e)
    {
        if (ViewModel is not { } vm)
            return;

        if (e.Key == Key.Enter && vm.SelectedEntry is { } item)
        {
            vm.ActivateItem(item);
            e.Handled = true;
        }
        else if (e.Key == Key.Back && vm.CanGoUp)
        {
            vm.GoUpCommand.Execute(null);
            e.Handled = true;
        }
    }
}
