using System.Collections;
using System.ComponentModel;
using Noqaro.Jewel.Controls.Selection;
using Noqaro.Jewel.Controls.Utils;

namespace Noqaro.Jewel.Controls;

public sealed class FlatTreeDataGridSource<TModel> : TreeDataGridSource<TModel>, IDisposable
{
    private IEnumerable _items;
    private TreeDataGridItemsSourceView<TModel> _itemsView;
    private FlatTreeDataGridRows<TModel>? _rows;
    private TreeDataGridSelectionModel? _selection;
    private bool _isSelectionSet;
    private TreeDataGridColumn? _sortColumn;
    private ListSortDirection _sortDirection;
    private Func<TModel, bool>? _filter;

    public FlatTreeDataGridSource(IEnumerable<TModel> items)
        : this(items, null)
    {
        // TreeDataGrid.ItemsSource 自动建的数据源不检查：XAML 中先设 ItemsSource、后加入展开列时，TreeDataGrid 随即换成树形数据源。
        Columns.CollectionChanged += OnColumnsCollectionChanged;
    }

    internal FlatTreeDataGridSource(IEnumerable items, TreeDataGridColumns? columns)
        : base(columns)
    {
        _items = items ?? throw new ArgumentNullException(nameof(items));
        _itemsView = TreeDataGridItemsSourceView<TModel>.GetOrCreate(items);
    }

    public override IEnumerable<TModel> Items
    {
        get => _items as IEnumerable<TModel> ?? _itemsView;
        set => SetItems(value ?? throw new ArgumentNullException(nameof(value)));
    }

    public override TreeDataGridRows Rows => _rows ??= CreateRows();

    public override TreeDataGridSelectionModel? Selection
    {
        get
        {
            if (_selection is null && !_isSelectionSet)
                _selection = new TreeDataGridRowSelectionModel<TModel>(this);

            return _selection;
        }
        set
        {
            if (_selection != value || !_isSelectionSet)
            {
                if (value is not null && !ReferenceEquals(value.Source, ItemsForSelection))
                    throw new InvalidOperationException("Selection source must be set to the source's Items.");

                _selection = value;
                _isSelectionSet = true;
                RaisePropertyChanged();
            }
        }
    }

    public override bool IsSorted => _sortColumn is not null;

    public override bool IsHierarchical => false;

    public override bool IsFiltered => _filter is not null;

    internal override Func<TModel, bool>? CurrentFilter => _filter;

    internal override IEnumerable ItemsForSelection => _itemsView;

    internal override object? GetModelAt(IndexPath index)
    {
        return index.Count == 1 && index[0] >= 0 && index[0] < _itemsView.Count ? _itemsView[index[0]] : null;
    }

    internal override IndexPath FindModelIndex(object? item)
    {
        var index = _itemsView.IndexOf(item);
        return index >= 0 ? new IndexPath(index) : IndexPath.Unselected;
    }

    public override bool SortBy(TreeDataGridColumn column, ListSortDirection direction)
    {
        ArgumentNullException.ThrowIfNull(column);

        if (!Columns.Contains(column) || RowSorter.Create(column, direction) is not { } sorter)
            return false;

        _sortColumn = column;
        _sortDirection = direction;

        if (_rows is not null)
            _rows.Sort(sorter);
        else
            sorter.Dispose();

        foreach (var c in Columns)
            c.SortDirection = c == column ? direction : null;

        RaisePropertyChanged(nameof(IsSorted));
        return true;
    }

    public override void ClearSort(TreeDataGridColumn column)
    {
        ArgumentNullException.ThrowIfNull(column);

        if (_sortColumn == column)
        {
            _sortColumn = null;
            _rows?.Sort(null);
            RaisePropertyChanged(nameof(IsSorted));
        }

        column.SortDirection = null;
    }

    public void Filter(Func<TModel, bool>? filter) => ApplyFilter(filter);

    public void RefreshFilter()
    {
        if (_filter is not null)
            ApplyFilter(_filter);
    }

    internal override void ReleaseHeldRows()
    {
        if (_rows is { } rows)
            OnFilterApplied(rows, rows.ReleaseHeld());
    }

    public void Dispose()
    {
        Columns.CollectionChanged -= OnColumnsCollectionChanged;
        _rows?.Dispose();
        _rows = null;
    }

    private protected override IEnumerable<object> GetUntypedItems()
    {
        return _items as IEnumerable<object> ?? _itemsView.Inner.Cast<object>();
    }

    private protected override void SetUntypedItems(IEnumerable<object> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        SetItems(items);
    }

    private void SetItems(IEnumerable value)
    {
        if (ReferenceEquals(_items, value))
            return;

        _items = value;
        _itemsView = TreeDataGridItemsSourceView<TModel>.GetOrCreate(value);
        _rows?.SetItems(_itemsView);

        if (_selection is not null)
            _selection.Source = _itemsView;

        RaisePropertyChanged(nameof(Items));
    }

    private void OnColumnsCollectionChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        if (e.NewItems is null)
            return;

        foreach (var item in e.NewItems)
        {
            if (item is TreeDataGridHierarchicalExpanderColumn)
                throw new InvalidOperationException("TreeDataGridHierarchicalExpanderColumn can only be used with HierarchicalTreeDataGridSource.");
        }
    }

    private void ApplyFilter(Func<TModel, bool>? filter)
    {
        var wasFiltered = _filter is not null;
        var rows = _rows ??= CreateRows();
        var change = rows.SetFilter(filter);
        _filter = filter;
        OnFilterApplied(rows, change);

        if (wasFiltered != (filter is not null))
            RaisePropertyChanged(nameof(IsFiltered));
    }

    private FlatTreeDataGridRows<TModel> CreateRows()
    {
        var sorter = _sortColumn is not null ? RowSorter.Create(_sortColumn, _sortDirection) : null;
        return new FlatTreeDataGridRows<TModel>(_itemsView, sorter, _filter) { EditingIndexProvider = GetEditingIndex };
    }

    private int GetEditingIndex()
    {
        var index = GetEditingRow();
        return index.Count == 1 ? index[0] : -1;
    }
}
