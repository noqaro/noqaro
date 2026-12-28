using System.Collections;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using Noqaro.Jewel.Controls.Models;
using Noqaro.Jewel.Controls.Selection;
using Noqaro.Jewel.Controls.Utils;

namespace Noqaro.Jewel.Controls;

public sealed class HierarchicalTreeDataGridSource<TModel> : TreeDataGridSource<TModel>, IDisposable
{
    private readonly bool _isAuto;
    private IEnumerable _items;
    private TreeDataGridItemsSourceView<TModel> _itemsView;
    private HierarchicalRows<TModel>? _rows;
    private TreeDataGridSelectionModel? _selection;
    private bool _isSelectionSet;
    private TreeDataGridColumn? _sortColumn;
    private ListSortDirection _sortDirection;
    private Comparison<TModel>? _comparison;
    private TreeDataGridHierarchicalExpanderColumn? _expanderColumn;
    private Func<TModel, bool>? _filter;
    private bool _disposed;

    public HierarchicalTreeDataGridSource(TModel item)
        : this(new[] { item })
    {
    }

    public HierarchicalTreeDataGridSource(IEnumerable<TModel> items)
        : this(items, null, isAuto: false)
    {
    }

    internal HierarchicalTreeDataGridSource(IEnumerable items, TreeDataGridColumns? columns)
        : this(items, columns, isAuto: true)
    {
    }

    private HierarchicalTreeDataGridSource(IEnumerable items, TreeDataGridColumns? columns, bool isAuto)
        : base(columns)
    {
        _items = items ?? throw new ArgumentNullException(nameof(items));
        _itemsView = TreeDataGridItemsSourceView<TModel>.GetOrCreate(items);
        _isAuto = isAuto;
        Columns.CollectionChanged += OnColumnsCollectionChanged;
        UpdateExpanderColumn();
    }

    public override IEnumerable<TModel> Items
    {
        get => _items as IEnumerable<TModel> ?? _itemsView;
        set => SetItems(value ?? throw new ArgumentNullException(nameof(value)));
    }

    public override TreeDataGridRows Rows => GetOrCreateRows();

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

    public override bool IsSorted => _sortColumn is not null || _comparison is not null;

    public override bool IsHierarchical => true;

    public override bool IsFiltered => _filter is not null;

    internal override Func<TModel, bool>? CurrentFilter => _filter;

    internal override IEnumerable ItemsForSelection => _itemsView;

    public event EventHandler<TreeDataGridRowModelEventArgs>? RowExpanding;

    public event EventHandler<TreeDataGridRowModelEventArgs>? RowExpanded;

    public event EventHandler<TreeDataGridRowModelEventArgs>? RowCollapsing;

    public event EventHandler<TreeDataGridRowModelEventArgs>? RowCollapsed;

    public void Expand(IndexPath index) => GetOrCreateRows().Expand(index);

    public void Collapse(IndexPath index) => GetOrCreateRows().Collapse(index);

    public void ExpandAll() => GetOrCreateRows().ExpandCollapseRecursive(_ => true);

    public void CollapseAll() => GetOrCreateRows().ExpandCollapseRecursive(_ => false);

    public void ExpandCollapseRecursive(Func<TModel, bool> predicate)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        GetOrCreateRows().ExpandCollapseRecursive(predicate);
    }

    public void ExpandCollapseRecursive(ITreeDataGridRowModel row, Func<TModel, bool> predicate)
    {
        ArgumentNullException.ThrowIfNull(predicate);

        var rows = GetOrCreateRows();

        if (row is not HierarchicalRow<TModel> hierarchicalRow || hierarchicalRow.IsDisposed)
            throw new ArgumentException("The row does not belong to this source.", nameof(row));

        rows.ExpandCollapseRecursive(predicate, hierarchicalRow);
    }

    public bool TryGetModelAt(IndexPath index, [MaybeNullWhen(false)] out TModel result)
    {
        var column = _expanderColumn ?? throw new InvalidOperationException("No expander column defined.");
        IEnumerable? items = _itemsView;

        for (var depth = 0; depth < index.Count && items is not null; ++depth)
        {
            if (!TryGetElementAt(items, index[depth], out var item))
                break;

            if (depth == index.Count - 1)
            {
                result = item;
                return true;
            }

            items = item is null ? null : column.GetChildModels(item);
        }

        result = default;
        return false;
    }

    public void Sort(Comparison<TModel>? comparison)
    {
        _comparison = comparison;
        _sortColumn = null;

        foreach (var c in Columns)
            c.SortDirection = null;

        _rows?.Sort(CreateSortSpec());
        RaisePropertyChanged(nameof(IsSorted));
    }

    public override bool SortBy(TreeDataGridColumn column, ListSortDirection direction)
    {
        ArgumentNullException.ThrowIfNull(column);

        if (!Columns.Contains(column) || RowSortSpec.Create(column, direction) is not { } spec)
            return false;

        _sortColumn = column;
        _sortDirection = direction;
        _comparison = null;

        if (_rows is not null)
            _rows.Sort(spec);
        else
            spec.Dispose();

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

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        Columns.CollectionChanged -= OnColumnsCollectionChanged;
        SetExpanderColumn(null);
        _rows?.Dispose();
        _rows = null;
    }

    internal override IEnumerable? GetModelChildren(TModel model)
    {
        return model is null ? null : _expanderColumn?.GetChildModels(model);
    }

    internal override object? GetModelAt(IndexPath index)
    {
        return _expanderColumn is not null && index != default && TryGetModelAt(index, out var model) ? model : null;
    }

    internal override IndexPath FindModelIndex(object? item)
    {
        return _expanderColumn is null ? default : GetOrCreateRows().FindModelIndex(item);
    }

    internal HierarchicalRows<TModel>? HierarchicalRows => _expanderColumn is null ? null : GetOrCreateRows();

    internal override void ReleaseHeldRows()
    {
        if (_rows is { } rows)
            OnFilterApplied(rows, rows.ReleaseHeld());
    }

    internal override void ExpandAncestors(IndexPath index)
    {
        if (index.Count > 1)
            GetOrCreateRows().Expand(index[..^1]);
    }

    internal void OnRowExpanding(HierarchicalRow<TModel> row)
    {
        RowExpanding?.Invoke(this, new TreeDataGridRowModelEventArgs(row));
    }

    internal void OnRowExpanded(HierarchicalRow<TModel> row)
    {
        RowExpanded?.Invoke(this, new TreeDataGridRowModelEventArgs(row));
    }

    internal void OnRowCollapsing(HierarchicalRow<TModel> row)
    {
        RowCollapsing?.Invoke(this, new TreeDataGridRowModelEventArgs(row));
    }

    internal void OnRowCollapsed(HierarchicalRow<TModel> row)
    {
        RowCollapsed?.Invoke(this, new TreeDataGridRowModelEventArgs(row));
    }

    internal void OnRowsCollapsed(IReadOnlyList<IndexPath> paths)
    {
        if (_rows is { } rows)
            SelectedRowsModel?.MoveSelectionOutOfCollapsed(paths, rows.GetNearestVisible);
    }

    internal void OnChildrenReplaced(HierarchicalRow<TModel> row)
    {
        SelectedRowsModel?.OnChildrenReplaced(row.ModelIndexPath, row.Model);
    }

    private HierarchicalRows<TModel> GetOrCreateRows()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (_rows is null)
        {
            if (Columns.Count == 0)
                throw new InvalidOperationException("No columns defined.");

            var column = _expanderColumn ?? throw new InvalidOperationException("No expander column defined.");
            _rows = new HierarchicalRows<TModel>(this, column, _itemsView, CreateSortSpec(), _filter)
            {
                EditingRowProvider = GetEditingRow,
            };
        }

        return _rows;
    }

    private void ApplyFilter(Func<TModel, bool>? filter)
    {
        var wasFiltered = _filter is not null;
        var rows = GetOrCreateRows();
        var change = rows.SetFilter(filter);
        _filter = filter;
        OnFilterApplied(rows, change);

        if (wasFiltered != (filter is not null))
            RaisePropertyChanged(nameof(IsFiltered));
    }

    private RowSortSpec? CreateSortSpec()
    {
        if (_comparison is { } comparison)
            return RowSortSpec.FromComparison((x, y) => comparison((TModel)x!, (TModel)y!));

        return _sortColumn is not null ? RowSortSpec.Create(_sortColumn, _sortDirection) : null;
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

    private protected override IEnumerable<object> GetUntypedItems()
    {
        return _items as IEnumerable<object> ?? _itemsView.Inner.Cast<object>();
    }

    private protected override void SetUntypedItems(IEnumerable<object> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        SetItems(items);
    }

    private void OnColumnsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_disposed)
            return;

        var old = _expanderColumn;
        if (old is not null && !Columns.Contains(old) && !_isAuto)
            throw new InvalidOperationException("The expander column cannot be removed.");

        UpdateExpanderColumn();

        // 展开列换了（ItemsSource 的自动数据源中先删后加）：重建行。
        if (!ReferenceEquals(old, _expanderColumn) && _rows is not null)
            ResetRows();
    }

    private void UpdateExpanderColumn()
    {
        TreeDataGridHierarchicalExpanderColumn? found = null;

        foreach (var c in Columns)
        {
            if (c is TreeDataGridHierarchicalExpanderColumn expander)
            {
                if (found is not null)
                    throw new InvalidOperationException("Only one expander column is allowed.");

                found = expander;
            }
        }

        SetExpanderColumn(found);
    }

    private void SetExpanderColumn(TreeDataGridHierarchicalExpanderColumn? column)
    {
        if (ReferenceEquals(_expanderColumn, column))
            return;

        if (_expanderColumn is not null)
            _expanderColumn.HierarchyBindingChanged -= OnHierarchyBindingChanged;

        _expanderColumn = column;

        if (_expanderColumn is not null)
            _expanderColumn.HierarchyBindingChanged += OnHierarchyBindingChanged;
    }

    private void OnHierarchyBindingChanged(object? sender, EventArgs e)
    {
        // 子项 / 有无子项 / 展开状态的绑定换了：行全部重建。
        if (_rows is not null)
            ResetRows();
    }

    private void ResetRows()
    {
        _rows?.Dispose();
        _rows = null;

        // TreeDataGrid 收到 Items 变化时重新读取 Rows。
        if (_expanderColumn is not null)
            RaisePropertyChanged(nameof(Items));
    }

    private static bool TryGetElementAt(IEnumerable items, int index, [MaybeNullWhen(false)] out TModel result)
    {
        if (index >= 0)
        {
            if (items is IList list)
            {
                if (index < list.Count)
                {
                    result = (TModel)list[index]!;
                    return true;
                }
            }
            else
            {
                foreach (var item in items)
                {
                    if (index-- == 0)
                    {
                        result = (TModel)item!;
                        return true;
                    }
                }
            }
        }

        result = default;
        return false;
    }
}
