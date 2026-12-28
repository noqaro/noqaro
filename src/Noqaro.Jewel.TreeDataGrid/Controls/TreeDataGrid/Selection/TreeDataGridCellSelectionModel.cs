using System.Collections;
using Avalonia.Controls.Selection;

namespace Noqaro.Jewel.Controls.Selection;

public partial class TreeDataGridCellSelectionModel<TModel> : TreeDataGridSelectionModel, ITreeDataGridCellSelection
{
    internal static readonly CellIndex Unselected = new(-1, IndexPath.Unselected);

    private readonly TreeDataGridSource<TModel> _owner;
    private readonly TreeDataGridRowSelectionModel<TModel> _rows;
    private readonly SelectionModel<TreeDataGridColumn> _columns;
    private int _extentColumn = -1;
    private int _batchCount;
    private int[]? _batchOldColumns;
    private TreeDataGridSelectionChangedEventArgs<TModel>? _rowChange;
    private IReadOnlyList<int>? _columnsSelected;
    private IReadOnlyList<int>? _columnsDeselected;
    private CellIndex _oldSelectedIndex = Unselected;
    private int _oldCount;
    private bool _enforcingInvariant;

    public TreeDataGridCellSelectionModel(TreeDataGridSource<TModel> source)
    {
        _owner = source ?? throw new ArgumentNullException(nameof(source));
        _rows = new TreeDataGridRowSelectionModel<TModel>(source);
        _columns = new SelectionModel<TreeDataGridColumn>(source.Columns) { SingleSelect = true };
        _rows.SelectionChanged += OnRowsSelectionChanged;
        _rows.IndexesChanged += OnRowsIndexesChanged;
        _rows.SourceReset += OnRowsSourceReset;
        _columns.SelectionChanged += OnColumnsSelectionChanged;
    }

    public override bool IsCellSelectionModel => true;

    public int Count => _columns.Count == 0 ? 0 : _columns.Count * _rows.Count;

    public override bool SingleSelect
    {
        get => _rows.SingleSelect;
        set
        {
            if (_rows.SingleSelect == value)
                return;

            using (BatchUpdate())
            {
                var current = SelectedIndex;
                _rows.SingleSelect = value;
                _columns.SingleSelect = value;

                if (value && current.ColumnIndex >= 0)
                    SelectSingleCore(current.ColumnIndex, current.RowIndex);
            }

            RaisePropertyChanged(nameof(SingleSelect));
        }
    }

    public CellIndex SelectedIndex
    {
        get
        {
            if (Count == 0)
                return Unselected;

            var column = _columns.AnchorIndex;
            var row = _rows.RangeAnchorIndex;

            if (column < 0 || !_columns.IsSelected(column))
                column = _columns.SelectedIndex;

            if (row == default || !_rows.IsSelected(row))
                row = _rows.SelectedIndex;

            return new CellIndex(column, row);
        }
        set
        {
            using (BatchUpdate())
            {
                if (value.ColumnIndex < 0 || value.ColumnIndex >= _owner.Columns.Count || value.RowIndex == default)
                    ClearCore();
                else
                    SelectSingleCore(value.ColumnIndex, value.RowIndex);
            }
        }
    }

    public IReadOnlyList<CellIndex> SelectedIndexes => new CellIndexProduct().Add(_columns.SelectedIndexes, _rows.SelectedIndexes);

    public override IEnumerable? Source
    {
        get => _rows.Source;
        set => _rows.Source = value;
    }

    public new event EventHandler<TreeDataGridSelectionChangedEventArgs<TModel>>? SelectionChanged;

    internal TreeDataGridRowSelectionModel<TModel> Rows => _rows;

    internal CellIndex Extent
    {
        get
        {
            if (Count == 0)
                return Unselected;

            var row = _rows.AnchorIndex;
            var column = _extentColumn >= 0 && _columns.IsSelected(_extentColumn) ? _extentColumn : SelectedIndex.ColumnIndex;
            return new CellIndex(column, row != default && _rows.IsSelected(row) ? row : SelectedIndex.RowIndex);
        }
    }

    public BatchUpdateOperation BatchUpdate() => new(this);

    public void BeginBatchUpdate()
    {
        if (_batchCount++ == 0)
        {
            _batchOldColumns = _columns.SelectedIndexes.ToArray();
            _oldSelectedIndex = SelectedIndex;
            _oldCount = Count;
            _rowChange = null;
            _columnsSelected = _columnsDeselected = null;
            _rows.BeginBatchUpdate();
            _columns.BeginBatchUpdate();
        }
    }

    public void EndBatchUpdate()
    {
        if (_batchCount == 0)
            throw new InvalidOperationException("No batch update in progress.");

        if (_batchCount > 1)
        {
            --_batchCount;
            return;
        }

        // 结束内部的批量时它们发出的事件仍在批量中（_batchCount 还是 1），先收集起来再合并成一次。
        _rows.EndBatchUpdate();

        // 列与行要么都有选中、要么都没有：行没有选中（位置不存在、被清除）时列也清除。
        if (_rows.Count == 0)
        {
            _columns.Clear();
            _extentColumn = -1;
        }

        _columns.EndBatchUpdate();
        _batchCount = 0;
        RaiseChange(_batchOldColumns!, _rowChange, _columnsSelected, _columnsDeselected);
        _batchOldColumns = null;
        _rowChange = null;
        _columnsSelected = _columnsDeselected = null;
    }

    public void Clear()
    {
        using (BatchUpdate())
            ClearCore();
    }

    public bool IsSelected(CellIndex index) => IsSelected(index.ColumnIndex, index.RowIndex);

    public bool IsSelected(int columnIndex, IndexPath rowIndex)
    {
        return columnIndex >= 0 && _columns.IsSelected(columnIndex) && _rows.IsSelected(rowIndex);
    }

    public void SelectAll()
    {
        if (SingleSelect || _owner.Columns.Count == 0 || _owner.Rows.Count == 0)
            return;

        using (BatchUpdate())
        {
            var anchor = SelectedIndex;
            _columns.SelectRange(0, _owner.Columns.Count - 1);
            _rows.SelectAll();

            // 锚点不变（没有选中时为第一格），移动的一角为最后一格。
            if (anchor.ColumnIndex < 0)
                anchor = new CellIndex(FirstVisibleColumn(), _owner.Rows.RowIndexToModelIndex(0));

            SetCorners(anchor, new CellIndex(LastVisibleColumn(), _owner.Rows.RowIndexToModelIndex(_owner.Rows.Count - 1)));
        }
    }

    public void SetSelectedRange(CellIndex start, int columnCount, int rowCount)
    {
        using (BatchUpdate())
        {
            var startRow = _owner.Rows.ModelIndexToRowIndex(start.RowIndex);

            if (columnCount == 0 || rowCount == 0 || startRow < 0 || start.ColumnIndex < 0 || start.ColumnIndex >= _owner.Columns.Count)
            {
                ClearCore();
                return;
            }

            var endColumn = Math.Clamp(start.ColumnIndex + columnCount - Math.Sign(columnCount), 0, _owner.Columns.Count - 1);
            var endRow = Math.Clamp(startRow + rowCount - Math.Sign(rowCount), 0, _owner.Rows.Count - 1);
            SelectRectCore(start.ColumnIndex, startRow, endColumn, endRow);
        }
    }

    internal void SelectRect(int fixedColumn, int fixedRow, int movingColumn, int movingRow)
    {
        using (BatchUpdate())
        {
            if (SingleSelect)
                SelectSingleCore(movingColumn, _owner.Rows.RowIndexToModelIndex(movingRow));
            else
                SelectRectCore(fixedColumn, fixedRow, movingColumn, movingRow);
        }
    }

    internal void SelectSingle(int columnIndex, IndexPath rowIndex)
    {
        using (BatchUpdate())
            SelectSingleCore(columnIndex, rowIndex);
    }

    private void SelectSingleCore(int columnIndex, IndexPath rowIndex)
    {
        if (columnIndex < 0 || columnIndex >= _owner.Columns.Count || rowIndex == default)
        {
            ClearCore();
            return;
        }

        // 位置不存在时行的模型忽略它；批量结束时发现没有行被选中，列也一并清除（EndBatchUpdate）。
        _rows.SelectedIndex = rowIndex;
        _columns.SelectedIndex = columnIndex;
        SetCorners(new CellIndex(columnIndex, rowIndex), new CellIndex(columnIndex, rowIndex));
    }

    private void SelectRectCore(int fixedColumn, int fixedRow, int movingColumn, int movingRow)
    {
        var rows = _owner.Rows;
        var fixedModel = rows.RowIndexToModelIndex(fixedRow);
        var movingModel = rows.RowIndexToModelIndex(movingRow);

        if (fixedModel == default || movingModel == default)
        {
            ClearCore();
            return;
        }

        _columns.Clear();
        _columns.SelectRange(Math.Min(fixedColumn, movingColumn), Math.Max(fixedColumn, movingColumn));

        if (fixedRow == movingRow)
            _rows.SelectedIndex = fixedModel;
        else
            _rows.SelectRange(fixedModel, movingModel);

        SetCorners(new CellIndex(fixedColumn, fixedModel), new CellIndex(movingColumn, movingModel));
    }

    private void SetCorners(CellIndex fixedCorner, CellIndex moving)
    {
        _columns.AnchorIndex = fixedCorner.ColumnIndex;
        _rows.RangeAnchorIndex = fixedCorner.RowIndex;
        _rows.AnchorIndex = moving.RowIndex;
        _extentColumn = moving.ColumnIndex;
    }

    private void ClearCore()
    {
        _rows.Clear();
        _columns.Clear();
        _extentColumn = -1;
    }

    private int FirstVisibleColumn()
    {
        var visible = _owner.Columns.Visible;
        return visible.Count > 0 ? visible.ToColumnIndex(0) : 0;
    }

    private int LastVisibleColumn()
    {
        var visible = _owner.Columns.Visible;
        return visible.Count > 0 ? visible.ToColumnIndex(visible.Count - 1) : _owner.Columns.Count - 1;
    }

    private void OnRowsSelectionChanged(object? sender, TreeDataGridSelectionChangedEventArgs<TModel> e)
    {
        if (_batchCount > 0)
        {
            // 批量修改中只有一次（行的批量在我们的批量里），结束时一起发出。
            _rowChange = Merge(_rowChange, e);
            return;
        }

        // 批量修改之外的变化：数据删除、收起时选中移到父行、子集合替换。列与行要么都有选中、要么都没有。
        if (_rows.Count == 0 && _columns.Count > 0 && !_enforcingInvariant)
        {
            _enforcingInvariant = true;

            try
            {
                using (BatchUpdate())
                {
                    _rowChange = e;
                    _columns.Clear();
                }
            }
            finally
            {
                _enforcingInvariant = false;
            }

            return;
        }

        RaiseChange(_columns.SelectedIndexes.ToArray(), e, null, null);
    }

    private void OnColumnsSelectionChanged(object? sender, SelectionModelSelectionChangedEventArgs<TreeDataGridColumn> e)
    {
        if (_batchCount > 0)
        {
            _columnsSelected = Concat(_columnsSelected, e.SelectedIndexes);
            _columnsDeselected = Concat(_columnsDeselected, e.DeselectedIndexes);
            return;
        }

        // 列被删除：选中的列少了。所有选中的列都没了时，行的选择一并清除。
        if (_columns.Count == 0 && _rows.Count > 0 && !_enforcingInvariant)
        {
            _enforcingInvariant = true;

            try
            {
                var old = _columns.SelectedIndexes.Concat(e.DeselectedIndexes).ToArray();

                using (BatchUpdate())
                {
                    _batchOldColumns = old;
                    _columnsDeselected = e.DeselectedIndexes;
                    _rows.Clear();
                }
            }
            finally
            {
                _enforcingInvariant = false;
            }

            return;
        }

        var current = _columns.SelectedIndexes.ToArray();
        var oldColumns = current.Except(e.SelectedIndexes).Concat(e.DeselectedIndexes).ToArray();
        RaiseChange(oldColumns, null, e.SelectedIndexes, e.DeselectedIndexes);
    }

    private void OnRowsIndexesChanged(object? sender, TreeDataGridIndexesChangedEventArgs e) => RaiseIndexesChanged(e);

    private void OnRowsSourceReset(object? sender, TreeDataGridItemsResetEventArgs e)
    {
        RaiseSourceReset(e);

        if (_rows.Count == 0 && _columns.Count > 0 && _batchCount == 0)
            Clear();
        else
            RaiseViewSelectionChanged();
    }

    private void RaiseChange(
        int[] oldColumns,
        TreeDataGridSelectionChangedEventArgs<TModel>? rowChange,
        IReadOnlyList<int>? columnsSelected,
        IReadOnlyList<int>? columnsDeselected)
    {
        var newColumns = _columns.SelectedIndexes;
        var keptColumns = oldColumns.Intersect(newColumns).ToArray();
        var rowsSelected = rowChange?.SelectedIndexes ?? Array.Empty<IndexPath>();
        var rowsDeselected = rowChange?.DeselectedIndexes ?? Array.Empty<IndexPath>();
        var hasColumnChange = columnsSelected?.Count > 0 || columnsDeselected?.Count > 0;
        var hasRowChange = rowsSelected.Count > 0 || rowsDeselected.Count > 0 || rowChange?.DeselectedItems.Count > 0;

        if (hasColumnChange || hasRowChange)
        {
            var selectedCells = new CellIndexProduct();
            var deselectedCells = new CellIndexProduct();

            if (columnsSelected?.Count > 0 || columnsDeselected?.Count > 0)
            {
                // 列变了：要用到现在 / 原来选中的全部行（快照）。
                IndexPath[] currentRows = _rows.SelectedIndexes.ToArray();

                if (columnsSelected?.Count > 0)
                    selectedCells.Add(columnsSelected, currentRows);

                if (columnsDeselected?.Count > 0)
                {
                    var added = new HashSet<IndexPath>(rowsSelected);
                    var oldRows = currentRows.Where(r => !added.Contains(r)).Concat(rowsDeselected).ToArray();
                    deselectedCells.Add(columnsDeselected, oldRows);
                }
            }

            if (keptColumns.Length > 0)
            {
                selectedCells.Add(keptColumns, rowsSelected);
                deselectedCells.Add(keptColumns, rowsDeselected);
            }

            var e = new TreeDataGridSelectionChangedEventArgs<TModel>(
                rowsSelected,
                rowsDeselected,
                rowChange?.SelectedItems,
                rowChange?.DeselectedItems,
                selectedCells,
                deselectedCells);

            SelectionChanged?.Invoke(this, e);
            RaiseSelectionChanged(e);
        }

        RaiseViewSelectionChanged();

        var selectedIndex = SelectedIndex;

        if (selectedIndex != _oldSelectedIndex)
        {
            _oldSelectedIndex = selectedIndex;
            RaisePropertyChanged(nameof(SelectedIndex));
        }

        if (Count != _oldCount)
        {
            _oldCount = Count;
            RaisePropertyChanged(nameof(Count));
        }

        if (hasColumnChange || hasRowChange)
            RaisePropertyChanged(nameof(SelectedIndexes));
    }

    private static TreeDataGridSelectionChangedEventArgs<TModel> Merge(
        TreeDataGridSelectionChangedEventArgs<TModel>? a,
        TreeDataGridSelectionChangedEventArgs<TModel> b)
    {
        if (a is null)
            return b;

        return new TreeDataGridSelectionChangedEventArgs<TModel>(
            a.SelectedIndexes.Concat(b.SelectedIndexes).ToArray(),
            a.DeselectedIndexes.Concat(b.DeselectedIndexes).ToArray(),
            a.SelectedItems.Concat(b.SelectedItems).ToArray(),
            a.DeselectedItems.Concat(b.DeselectedItems).ToArray());
    }

    private static IReadOnlyList<int>? Concat(IReadOnlyList<int>? a, IReadOnlyList<int> b)
    {
        if (b.Count == 0)
            return a;

        return a is null ? b.ToArray() : a.Concat(b).ToArray();
    }

    public struct BatchUpdateOperation : IDisposable
    {
        private readonly TreeDataGridCellSelectionModel<TModel> _owner;
        private bool _isDisposed;

        public BatchUpdateOperation(TreeDataGridCellSelectionModel<TModel> owner)
        {
            _owner = owner;
            _isDisposed = false;
            owner.BeginBatchUpdate();
        }

        public void Dispose()
        {
            if (!_isDisposed)
            {
                _owner.EndBatchUpdate();
                _isDisposed = true;
            }
        }
    }
}

internal sealed class CellIndexProduct : IReadOnlyList<CellIndex>
{
    private readonly List<(IReadOnlyList<int> Columns, IReadOnlyList<IndexPath> Rows)> _segments = new();
    private int _count;

    public int Count => _count;

    public CellIndex this[int index]
    {
        get
        {
            if (index < 0 || index >= _count)
                throw new ArgumentOutOfRangeException(nameof(index));

            foreach (var (columns, rows) in _segments)
            {
                var n = columns.Count * rows.Count;

                if (index < n)
                    return new CellIndex(columns[index % columns.Count], rows[index / columns.Count]);

                index -= n;
            }

            throw new ArgumentOutOfRangeException(nameof(index));
        }
    }

    public CellIndexProduct Add(IReadOnlyList<int> columns, IReadOnlyList<IndexPath> rows)
    {
        if (columns.Count > 0 && rows.Count > 0)
        {
            _segments.Add((columns, rows));
            _count += columns.Count * rows.Count;
        }

        return this;
    }

    public IEnumerator<CellIndex> GetEnumerator()
    {
        foreach (var (columns, rows) in _segments)
        {
            foreach (var row in rows)
            {
                foreach (var column in columns)
                    yield return new CellIndex(column, row);
            }
        }
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
