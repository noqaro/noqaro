using System.Collections.Specialized;
using Avalonia.Input;
using Noqaro.Jewel.Controls.Primitives;
using Noqaro.Jewel.Controls.Selection;

namespace Noqaro.Jewel.Controls;

public partial class TreeDataGrid
{
    private TreeDataGridCell? _editingCell;

    public bool BeginEdit(int columnIndex, int rowIndex) => BeginEditCore(columnIndex, rowIndex, null);

    public bool CommitEdit() => _editingCell?.CommitEdit() ?? false;

    public bool CancelEdit() => _editingCell?.CancelEdit() ?? false;

    internal TreeDataGridCell? EditingCell => _editingCell;

    internal bool OnCellBeginningEdit(TreeDataGridCell cell)
    {
        if (_editingCell is { } editing && editing != cell && editing.IsEditing && !editing.CommitEdit())
            return false;

        _editingCell = cell;
        return true;
    }

    internal void OnCellEndedEdit(TreeDataGridCell cell)
    {
        if (_editingCell == cell)
        {
            _editingCell = null;
            ScheduleReleaseHeldRows();
        }
    }

    internal void CommitOrCancelEditing() => _editingCell?.CommitOrCancelEdit();

    internal bool TryBeginEditFromGesture(TreeDataGridCell cell, BeginEditGestures gesture, string? initialText)
    {
        var wasSelected = cell.IsEffectivelySelected;

        if (cell.CanBeginEditWithGesture(gesture, wasSelected))
            return cell.BeginEdit(initialText);

        if (_source is null || _source.Selection?.IsCellSelectionModel == true || cell.RowIndex < 0)
            return false;

        var visible = _source.Columns.Visible;

        for (var i = 0; i < visible.Count; ++i)
        {
            var columnIndex = visible.ToColumnIndex(i);
            var column = _source.Columns[columnIndex];

            if (columnIndex == cell.ColumnIndex || !column.CanEditCells)
                continue;

            var gestures = column.EditGesturesForCells;

            if (!gestures.HasFlag(gesture) || (gestures.HasFlag(BeginEditGestures.WhenSelected) && !wasSelected))
                continue;

            return BeginEditCore(columnIndex, cell.RowIndex, initialText);
        }

        return false;
    }

    private bool BeginEditCore(int columnIndex, int rowIndex, string? initialText)
    {
        if (_source is not { } source || RowsPresenter is not { } presenter || !IsEffectivelyEnabled)
            return false;

        var columns = source.Columns;

        if (columnIndex < 0 || columnIndex >= columns.Count || !columns[columnIndex].IsVisible ||
            rowIndex < 0 || rowIndex >= source.Rows.Count)
        {
            return false;
        }

        if (_editingCell is { IsEditing: true } editing)
        {
            if (editing.ColumnIndex == columnIndex && editing.RowIndex == rowIndex)
                return true;

            if (!editing.CommitEdit())
                return false;
        }

        SelectForEdit(columnIndex, rowIndex);

        if (presenter.BringIntoView(rowIndex) is not TreeDataGridRow row)
            return false;

        if (row.CellsPresenter is { } cells && columns.Visible.ToVisibleIndex(columnIndex) is var visibleIndex and >= 0)
            cells.BringIntoView(visibleIndex);

        if (row.TryGetCell(columnIndex) is not TreeDataGridCell cell)
            return false;

        cell.Focus(NavigationMethod.Pointer);
        return cell.BeginEdit(initialText);
    }

    private void SelectForEdit(int columnIndex, int rowIndex)
    {
        if (_source is not { } source)
            return;

        var modelIndex = source.RowIndexToModelIndex(rowIndex);

        if (modelIndex == default)
            return;

        if (source.Selection is ITreeDataGridCellSelection cells)
        {
            var index = new CellIndex(columnIndex, modelIndex);

            if (!cells.IsSelected(index))
                cells.SelectedIndex = index;
        }
        else if (source.RowSelectionUntyped is { } rows && !rows.IsSelected(modelIndex))
        {
            rows.SelectedIndex = modelIndex;
        }
    }

    private void CommitEditBeforeRowsChange(NotifyCollectionChangedEventArgs e)
    {
        if (_editingCell is not { IsEditing: true } editing)
            return;

        if (e.Action == NotifyCollectionChangedAction.Reset)
        {
            editing.CommitOrCancelEdit();
        }
        else if (e.Action == NotifyCollectionChangedAction.Remove &&
                 _source?.IsHierarchical == true &&
                 editing.RowIndex >= e.OldStartingIndex &&
                 editing.RowIndex < e.OldStartingIndex + (e.OldItems?.Count ?? 0))
        {
            editing.CommitOrCancelEdit();
        }
    }
}
