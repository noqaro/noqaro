using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Noqaro.Jewel.Controls.Primitives;
using Noqaro.Jewel.Controls.Selection;

namespace Noqaro.Jewel.Controls;

public partial class TreeDataGrid
{
    private bool _isFilterChanging;
    private int _filterFocusRow = -1;
    private int _filterFocusColumn = -1;
    private bool _filterFocusVisible;
    private bool _releaseHeldPending;

    private IndexPath GetEditingRowIndex()
    {
        return _editingCell is { IsEditing: true, RowIndex: >= 0 } cell && _source is not null ?
            _source.RowIndexToModelIndex(cell.RowIndex) :
            default;
    }

    private void ScheduleReleaseHeldRows()
    {
        if (_releaseHeldPending || _source is not { IsFiltered: true })
            return;

        _releaseHeldPending = true;
        Dispatcher.UIThread.Post(() =>
        {
            _releaseHeldPending = false;
            _source?.ReleaseHeldRows();
        });
    }

    private void OnRowsFilterChanging(object? sender, EventArgs e)
    {
        _isFilterChanging = true;
        _filterFocusRow = -1;
        _filterFocusColumn = -1;
        RowsPresenter?.CaptureFilterAnchor();

        if (!IsKeyboardFocusWithin || TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is not Visual focused)
            return;

        var row = focused as TreeDataGridRow ?? focused.FindAncestorOfType<TreeDataGridRow>();

        if (row is null || row.RowIndex < 0 || row.FindAncestorOfType<TreeDataGrid>() != this)
            return;

        _filterFocusRow = row.RowIndex;
        _filterFocusColumn = (focused as TreeDataGridCell ?? focused.FindAncestorOfType<TreeDataGridCell>())?.ColumnIndex ?? -1;
        _filterFocusVisible = focused is StyledElement element && element.Classes.Contains(":focus-visible");
    }

    private void OnRowsFilterChanged(object? sender, RowsFilterChange e)
    {
        _isFilterChanging = false;
        RowsPresenter?.RestoreFilterAnchor(e);

        var oldRow = _filterFocusRow;
        _filterFocusRow = -1;

        // 焦点所在的行被隐藏了（回收行时 Avalonia 把焦点清空）：焦点移到隐藏后占它位置的行，没有时为最后一行。
        if (oldRow < 0 || IsKeyboardFocusWithin || _source is not { } source || source.Rows.Count == 0)
            return;

        var rowIndex = e.MapRowIndex(oldRow);

        if (rowIndex < 0)
            rowIndex = source.Rows.Count - 1;

        FocusRowAfterFilter(rowIndex, _filterFocusColumn, _filterFocusVisible ? NavigationMethod.Tab : NavigationMethod.Pointer);
    }

    private void FocusRowAfterFilter(int rowIndex, int columnIndex, NavigationMethod method)
    {
        if (_source is not { } source || RowsPresenter is not { } presenter)
            return;

        if (source.Selection is not ITreeDataGridCellSelection && source.RowSelectionUntyped is { } rows)
            rows.AnchorIndex = source.RowIndexToModelIndex(rowIndex);

        if (presenter.BringIntoView(rowIndex) is not TreeDataGridRow { CellsPresenter: { } cells } row)
            return;

        Control? target = null;

        if (columnIndex >= 0 && source.Columns.Visible.ToVisibleIndex(columnIndex) is var visibleIndex and >= 0)
        {
            cells.BringIntoView(visibleIndex);
            target = row.TryGetCell(columnIndex) is { Focusable: true } cell ? cell : null;
        }

        if (target is null)
        {
            foreach (var cell in cells.GetRealizedElements())
            {
                if (cell.Focusable && cell.IsEffectivelyVisible)
                {
                    target = cell;
                    break;
                }
            }
        }

        target?.Focus(method);
    }

    private static void ApplyFilter(TreeDataGridSource<object> source, Func<object, bool>? filter)
    {
        if (filter is null)
            return;

        switch (source)
        {
            case FlatTreeDataGridSource<object> flat:
                flat.Filter(filter);
                break;
            case HierarchicalTreeDataGridSource<object> hierarchical:
                hierarchical.Filter(filter);
                break;
        }
    }
}
