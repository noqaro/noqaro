using System.Collections;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using Avalonia.Controls;
using Avalonia.Logging;
using Avalonia.Utilities;
using Noqaro.Jewel.Controls.Models;
using Noqaro.Jewel.Controls.Utils;

namespace Noqaro.Jewel.Controls;

internal interface IHierarchicalRowModel : ITreeDataGridRowModel, INotifyPropertyChanged
{
    int Indent { get; }

    bool IsExpanded { get; set; }

    bool ShowExpander { get; }

    void UpdateShowExpander(bool value);

    void InvalidateFilterExpander();

    void OnChildrenMaybeReplaced();

    void OnModelIsExpandedChanged(bool value);
}

internal sealed class HierarchicalRows<TModel> : TreeDataGridRows, IDisposable
{
    private static readonly NotifyCollectionChangedEventArgs s_reset = new(NotifyCollectionChangedAction.Reset);
    private readonly List<HierarchicalRow<TModel>> _flat = new();
    private HierarchicalRowList<TModel> _roots;
    private RowSortSpec? _sortSpec;
    private bool _flatIndexValid;
    private int _bulkDepth;
    private List<IndexPath>? _bulkCollapsed;
    private bool _disposed;
    private Func<TModel, bool>? _filter;
    private List<HierarchicalRow<TModel>>? _held;

    public HierarchicalRows(
        HierarchicalTreeDataGridSource<TModel> owner,
        TreeDataGridHierarchicalExpanderColumn column,
        TreeDataGridItemsSourceView<TModel> items,
        RowSortSpec? sortSpec,
        Func<TModel, bool>? filter = null)
    {
        Owner = owner;
        Column = column;
        _sortSpec = sortSpec;
        _filter = filter;
        _roots = new HierarchicalRowList<TModel>(this, null, items, items, ownsView: false);

        BeginBulk();

        try
        {
            _roots.CreateRows();
        }
        finally
        {
            EndBulk();
        }
    }

    public HierarchicalTreeDataGridSource<TModel> Owner { get; }

    public TreeDataGridHierarchicalExpanderColumn Column { get; }

    public RowSortSpec? SortSpec => _sortSpec;

    public bool IsFiltered => _filter is not null;

    public Func<IndexPath>? EditingRowProvider { get; set; }

    public int PathVersion { get; private set; }

    public bool IsBulk => _bulkDepth > 0;

    public HierarchicalRowList<TModel> Roots => _roots;

    public override int Count => _flat.Count;

    public override ITreeDataGridRowModel this[int index] => _flat[index];

    public HierarchicalRow<TModel> GetRow(int index) => _flat[index];

    internal override int ModelIndexToRowIndex(IndexPath modelIndex)
    {
        return TryGetRow(modelIndex) is { } row ? GetFlatIndex(row) : -1;
    }

    internal override IndexPath RowIndexToModelIndex(int rowIndex)
    {
        return rowIndex >= 0 && rowIndex < _flat.Count ? _flat[rowIndex].ModelIndexPath : default;
    }

    public HierarchicalRow<TModel>? TryGetRow(IndexPath path)
    {
        if (path.Count == 0)
            return null;

        HierarchicalRowList<TModel>? list = _roots;
        HierarchicalRow<TModel>? row = null;

        for (var i = 0; i < path.Count; ++i)
        {
            row = list?.GetRowByModelIndex(path[i]);

            if (row is null)
                return null;

            list = row.ChildList;
        }

        return row;
    }

    public int GetFlatIndex(HierarchicalRow<TModel> row)
    {
        if (!_flatIndexValid)
        {
            for (var i = 0; i < _flat.Count; ++i)
                _flat[i].FlatIndex = i;

            _flatIndexValid = true;
        }

        return row.FlatIndex;
    }

    public bool IsInFlat(HierarchicalRow<TModel> row) => !IsBulk && GetFlatIndex(row) >= 0;

    public void OnStructureChanged() => ++PathVersion;

    public void InsertIntoFlat(int index, List<HierarchicalRow<TModel>> rows)
    {
        if (rows.Count == 0)
            return;

        _flat.InsertRange(index, rows);
        _flatIndexValid = false;
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Add, rows, index));
    }

    public List<HierarchicalRow<TModel>> RemoveFromFlat(int index, int count)
    {
        if (count <= 0)
            return new List<HierarchicalRow<TModel>>();

        var removed = _flat.GetRange(index, count);

        foreach (var row in removed)
            row.FlatIndex = -1;

        _flat.RemoveRange(index, count);
        _flatIndexValid = false;
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Remove, removed, index));
        return removed;
    }

    public int GetSubtreeEnd(int flatIndex)
    {
        var depth = _flat[flatIndex].Depth;
        var i = flatIndex + 1;

        while (i < _flat.Count && _flat[i].Depth > depth)
            ++i;

        return i;
    }

    public static void AppendVisibleSubtree(HierarchicalRow<TModel> row, List<HierarchicalRow<TModel>> into)
    {
        into.Add(row);

        if (row.IsExpanded && row.ChildList is { } children)
        {
            for (var i = 0; i < children.DisplayCount; ++i)
                AppendVisibleSubtree(children.GetDisplayRow(i), into);
        }
    }

    public void BeginBulk() => ++_bulkDepth;

    public void EndBulk()
    {
        if (--_bulkDepth > 0)
            return;

        ResetFlat();

        if (_bulkCollapsed is { Count: > 0 } collapsed)
        {
            _bulkCollapsed = null;
            Owner.OnRowsCollapsed(collapsed);
        }
    }

    public void ResetFlat()
    {
        foreach (var row in _flat)
            row.FlatIndex = -1;

        _flat.Clear();

        for (var i = 0; i < _roots.DisplayCount; ++i)
            AppendVisibleSubtree(_roots.GetDisplayRow(i), _flat);

        _flatIndexValid = false;
        OnCollectionChanged(s_reset);
    }

    public void OnRowCollapsed(HierarchicalRow<TModel> row)
    {
        if (IsBulk)
            (_bulkCollapsed ??= new List<IndexPath>()).Add(row.ModelIndexPath);
        else
            Owner.OnRowsCollapsed(new[] { row.ModelIndexPath });
    }

    public IndexPath GetNearestVisible(IndexPath path)
    {
        while (path.Count > 0)
        {
            if (TryGetRow(path) is { } row && GetFlatIndex(row) >= 0)
                return path;

            path = path[..^1];
        }

        return default;
    }

    public void Expand(IndexPath path)
    {
        HierarchicalRowList<TModel>? list = _roots;

        for (var i = 0; i < path.Count && list is not null; ++i)
        {
            var row = list.GetRowByModelIndex(path[i]);

            if (row is null || !row.Expand())
                return;

            list = row.ChildList;
        }
    }

    public void Collapse(IndexPath path) => TryGetRow(path)?.Collapse();

    public void ExpandCollapseRecursive(Func<TModel, bool> predicate, HierarchicalRow<TModel>? from = null)
    {
        BeginBulk();

        try
        {
            if (from is not null)
            {
                Apply(from, predicate);
            }
            else
            {
                foreach (var row in _roots.SnapshotRows())
                    Apply(row, predicate);
            }
        }
        finally
        {
            EndBulk();
        }
    }

    public void Sort(RowSortSpec? spec)
    {
        if (!ReferenceEquals(_sortSpec, spec))
            _sortSpec?.Dispose();

        _sortSpec = spec;
        BeginBulk();

        try
        {
            _roots.ApplySort();
        }
        finally
        {
            EndBulk();
        }
    }

    public void SetItems(TreeDataGridItemsSourceView<TModel> items)
    {
        BeginBulk();

        try
        {
            _roots.Dispose();
            _roots = new HierarchicalRowList<TModel>(this, null, items, items, ownsView: false);
            _roots.CreateRows();
        }
        finally
        {
            EndBulk();
        }
    }

    public RowsFilterChange? SetFilter(Func<TModel, bool>? filter)
    {
        var editingPath = EditingRowProvider?.Invoke() ?? default;
        var editingRow = editingPath != default ? TryGetRow(editingPath) : null;
        var all = CollectAllRows();
        var flags = new bool[all.Count];

        for (var i = 0; i < all.Count; ++i)
            flags[i] = filter is null || filter(all[i].Model);

        List<HierarchicalRow<TModel>>? held = null;

        if (filter is not null)
        {
            for (var r = editingRow; r is not null; r = r.Parent)
            {
                var i = all.IndexOf(r);

                if (i >= 0 && !flags[i])
                {
                    flags[i] = true;
                    (held ??= new List<HierarchicalRow<TModel>>()).Add(r);
                }
            }
        }

        _filter = filter;
        _held = held;

        for (var i = 0; i < all.Count; ++i)
            all[i].IsFilterVisible = flags[i];

        return ApplyVisibility(all, allowReset: editingRow is null);
    }

    public RowsFilterChange? ReleaseHeld()
    {
        if (_held is not { } held)
            return null;

        var editingPath = EditingRowProvider?.Invoke() ?? default;

        if (editingPath != default && TryGetRow(editingPath) is { } editing && held.Contains(editing))
            return null;

        _held = null;
        var changed = false;

        foreach (var row in held)
        {
            if (!row.IsDisposed && _filter is not null && !EvaluateSafe(row.Model))
            {
                row.IsFilterVisible = false;
                changed = true;
            }
        }

        return changed ? ApplyVisibility(CollectAllRows(), allowReset: false) : null;
    }

    public bool EvaluateSafe(TModel model)
    {
        try
        {
            return _filter is null || _filter(model);
        }
        catch (Exception ex)
        {
            Logger.TryGet(LogEventLevel.Error, LogArea.Control)?.Log(this, "TreeDataGrid filter threw an exception: {Exception}", ex);
            return true;
        }
    }

    internal override bool IsFilteredOut(IndexPath modelIndex)
    {
        if (_filter is null || modelIndex.Count == 0)
            return false;

        HierarchicalRowList<TModel>? list = _roots;
        IEnumerable? models = null;

        for (var i = 0; i < modelIndex.Count; ++i)
        {
            if (list is not null)
            {
                if (list.GetRowByModelIndex(modelIndex[i]) is not { } row)
                    return false;

                if (!row.IsFilterVisible)
                    return true;

                list = row.ChildList;

                if (list is null)
                    models = row.Model is null ? null : Column.GetChildModels(row.Model);
            }
            else
            {
                // 没有展开过的行的子项没有行：直接对数据求值。
                if (models is null || !TryGetAt(models, modelIndex[i], out var model))
                    return false;

                if (!EvaluateSafe(model))
                    return true;

                models = model is null ? null : Column.GetChildModels(model);
            }
        }

        return false;
    }

    public IndexPath FindModelIndex(object? item) => FindIn(_roots, item);

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _roots.Dispose();
        _sortSpec?.Dispose();
        _sortSpec = null;
    }

    private List<HierarchicalRow<TModel>> CollectAllRows()
    {
        var all = new List<HierarchicalRow<TModel>>();
        Collect(_roots);
        return all;

        void Collect(HierarchicalRowList<TModel> list)
        {
            for (var i = 0; i < list.Count; ++i)
            {
                var row = list.GetRowByModelIndex(i)!;
                all.Add(row);

                if (row.ChildList is { } children)
                    Collect(children);
            }
        }
    }

    private RowsFilterChange? ApplyVisibility(List<HierarchicalRow<TModel>> all, bool allowReset)
    {
        var oldFlat = _flat.ToArray();
        var wasShown = new HashSet<HierarchicalRow<TModel>>(oldFlat);

        _roots.RebuildDisplayRecursive();

        // 第一遍：数段数。按排序顺序（不考虑过滤）走一遍展开着的部分，原来显示 = 在原来的显示中，现在显示 = 自己与祖先都符合条件。
        var runs = 0;
        var state = 0;
        Walk(_roots, true, (row, was, now) =>
        {
            if (was == now)
            {
                if (was)
                    state = 0;
            }
            else if (state != (was ? 1 : 2))
            {
                ++runs;
                state = was ? 1 : 2;
            }
        });

        RowsFilterChange? change = null;

        if (runs > 0)
        {
            RaiseFilterChanging();

            int Map(int oldRow)
            {
                for (var k = oldRow; k < oldFlat.Length; ++k)
                {
                    var row = oldFlat[k];

                    if (!row.IsDisposed && GetFlatIndex(row) >= 0)
                        return row.FlatIndex;
                }

                return -1;
            }

            if (allowReset && runs > RowsFilterChange.MaxRuns)
            {
                ResetFlat();
                change = new RowsFilterChange(isReset: true, Map);
            }
            else
            {
                // 第二遍：逐段删除 / 插入。
                var pos = 0;
                var pending = new List<HierarchicalRow<TModel>>();
                var pendingKind = 0;

                void Flush()
                {
                    if (pending.Count > 0)
                    {
                        if (pendingKind == 1)
                        {
                            RemoveFromFlat(pos, pending.Count);
                        }
                        else
                        {
                            InsertIntoFlat(pos, new List<HierarchicalRow<TModel>>(pending));
                            pos += pending.Count;
                        }

                        pending.Clear();
                    }

                    pendingKind = 0;
                }

                Walk(_roots, true, (row, was, now) =>
                {
                    if (was && now)
                    {
                        Flush();
                        ++pos;
                    }
                    else if (was || now)
                    {
                        var kind = was ? 1 : 2;

                        if (pendingKind != kind)
                            Flush();

                        pendingKind = kind;
                        pending.Add(row);
                    }
                });

                Flush();
                change = new RowsFilterChange(isReset: false, Map);
            }
        }

        foreach (var row in all)
            row.InvalidateFilterExpander();

        return change;

        void Walk(HierarchicalRowList<TModel> list, bool parentShown, Action<HierarchicalRow<TModel>, bool, bool> visit)
        {
            for (var k = 0; k < list.Count; ++k)
            {
                var row = list.GetOrderRow(k);
                var now = parentShown && row.IsFilterVisible;
                visit(row, wasShown.Contains(row), now);

                if (row.IsExpanded && row.ChildList is { } children)
                    Walk(children, now, visit);
            }
        }
    }

    private static bool TryGetAt(IEnumerable items, int index, [MaybeNullWhen(false)] out TModel result)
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

    private static void Apply(HierarchicalRow<TModel> row, Func<TModel, bool> predicate)
    {
        if (row.IsDisposed)
            return;

        if (predicate(row.Model))
        {
            row.Expand();

            if (row.IsExpanded && row.ChildList is { } children)
            {
                foreach (var child in children.SnapshotRows())
                    Apply(child, predicate);
            }
        }
        else
        {
            if (row.ChildList is { } children)
            {
                foreach (var child in children.SnapshotRows())
                    Apply(child, predicate);
            }

            row.Collapse();
        }
    }

    private static IndexPath FindIn(HierarchicalRowList<TModel> list, object? item)
    {
        var comparer = EqualityComparer<object?>.Default;

        for (var i = 0; i < list.Count; ++i)
        {
            var row = list.GetRowByModelIndex(i)!;

            if (comparer.Equals(row.Model, item))
                return row.ModelIndexPath;
        }

        for (var i = 0; i < list.Count; ++i)
        {
            if (list.GetRowByModelIndex(i)!.ChildList is { } children && FindIn(children, item) is { Count: > 0 } found)
                return found;
        }

        return default;
    }
}

internal sealed class HierarchicalRowList<TModel> : IDisposable
{
    private readonly HierarchicalRows<TModel> _rows;
    private readonly HierarchicalRow<TModel>? _parent;
    private readonly TreeDataGridItemsSourceView<TModel> _items;
    private readonly bool _ownsView;
    private readonly List<HierarchicalRow<TModel>> _byModel = new();
    private readonly Comparison<int> _compare;
    private RowSorter? _sorter;
    private List<int>? _sorted;
    private List<int>? _display;
    private bool _subscribed;
    private bool _disposed;

    public HierarchicalRowList(
        HierarchicalRows<TModel> rows,
        HierarchicalRow<TModel>? parent,
        IEnumerable source,
        TreeDataGridItemsSourceView<TModel> items,
        bool ownsView)
    {
        _rows = rows;
        _parent = parent;
        _items = items;
        _ownsView = ownsView;
        _compare = CompareByModelIndex;
        Source = source;

        if (!ReferenceEquals(items, TreeDataGridItemsSourceView<TModel>.Empty))
        {
            _items.CollectionChanged += OnItemsCollectionChanged;
            _subscribed = true;
        }
    }

    public IEnumerable Source { get; }

    public int Count => _byModel.Count;

    public HierarchicalRow<TModel>? GetRowByModelIndex(int modelIndex)
    {
        return modelIndex >= 0 && modelIndex < _byModel.Count ? _byModel[modelIndex] : null;
    }

    public int DisplayCount => _display?.Count ?? _sorted?.Count ?? _byModel.Count;

    public HierarchicalRow<TModel> GetDisplayRow(int index)
    {
        if (_display is not null)
            return _byModel[_display[index]];

        return _byModel[_sorted is null ? index : _sorted[index]];
    }

    public HierarchicalRow<TModel> GetOrderRow(int index) => _byModel[_sorted is null ? index : _sorted[index]];

    public void RebuildDisplayRecursive()
    {
        RebuildDisplay();

        foreach (var row in _byModel)
            row.ChildList?.RebuildDisplayRecursive();
    }

    public HierarchicalRow<TModel>[] SnapshotRows() => _byModel.ToArray();

    public void CreateRows()
    {
        for (var i = 0; i < _items.Count; ++i)
        {
            var row = new HierarchicalRow<TModel>(_rows, _parent, i, _items[i]);

            if (_rows.IsFiltered)
                row.IsFilterVisible = _rows.EvaluateSafe(row.Model);

            _byModel.Add(row);
        }

        ApplySorterCore();
        RebuildDisplay();

        foreach (var row in SnapshotRows())
            row.InitializeExpandedState();
    }

    public void ApplySort()
    {
        ApplySorterCore();
        RebuildDisplay();

        foreach (var row in _byModel)
            row.ChildList?.ApplySort();
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;

        if (_subscribed)
            _items.CollectionChanged -= OnItemsCollectionChanged;

        if (_ownsView)
            _items.Dispose();

        foreach (var row in _byModel)
            row.Dispose();

        _byModel.Clear();
        _sorter?.Dispose();
        _sorter = null;
    }

    private bool IsShownInFlat => _parent is null ? !_rows.IsBulk : _parent.IsExpanded && _rows.IsInFlat(_parent);

    private int GetEndOfBlock()
    {
        return _parent is null ? _rows.Count : _rows.GetSubtreeEnd(_rows.GetFlatIndex(_parent));
    }

    private int GetStartOfBlock() => _parent is null ? 0 : _rows.GetFlatIndex(_parent) + 1;

    private int GetFlatInsertIndex(int displayIndex)
    {
        return displayIndex < DisplayCount ? _rows.GetFlatIndex(GetDisplayRow(displayIndex)) : GetEndOfBlock();
    }

    private void RebuildDisplay()
    {
        if (!_rows.IsFiltered)
        {
            _display = null;
            return;
        }

        var display = new List<int>();

        for (var k = 0; k < _byModel.Count; ++k)
        {
            var m = _sorted is null ? k : _sorted[k];

            if (_byModel[m].IsFilterVisible)
                display.Add(m);
        }

        _display = display;
    }

    private void ApplySorterCore()
    {
        _sorter?.Dispose();
        _sorter = null;
        _sorted = null;

        if (_rows.SortSpec is { } spec)
        {
            _sorter = new RowSorter(spec);
            _sorter.Reset(_items);
            _sorted = StableSort.SortedMap(_items.Count, _compare);
        }
    }

    private void OnItemsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_disposed)
            return;

        _rows.OnStructureChanged();

        switch (e.Action)
        {
            case NotifyCollectionChangedAction.Add:
                if (e.NewStartingIndex < 0)
                    goto case NotifyCollectionChangedAction.Reset;
                Insert(e.NewStartingIndex, e.NewItems!);
                break;
            case NotifyCollectionChangedAction.Remove:
                if (e.OldStartingIndex < 0)
                    goto case NotifyCollectionChangedAction.Reset;
                Remove(e.OldStartingIndex, e.OldItems!.Count);
                break;
            case NotifyCollectionChangedAction.Replace:
                if (e.OldStartingIndex < 0)
                    goto case NotifyCollectionChangedAction.Reset;
                Remove(e.OldStartingIndex, e.OldItems!.Count);
                Insert(e.NewStartingIndex, e.NewItems!);
                break;
            case NotifyCollectionChangedAction.Move:
                if (e.OldStartingIndex < 0 || e.NewStartingIndex < 0)
                    goto case NotifyCollectionChangedAction.Reset;
                Move(e.OldStartingIndex, e.NewStartingIndex, e.OldItems!.Count);
                break;
            case NotifyCollectionChangedAction.Reset:
                Reset();
                break;
            default:
                throw new NotSupportedException();
        }

        _rows.OnStructureChanged();
        _parent?.OnChildCountChanged(Count);
        _parent?.InvalidateFilterExpander();
    }

    private void Insert(int start, IList items)
    {
        var count = items.Count;

        if (count == 0)
            return;

        for (var i = start; i < _byModel.Count; ++i)
            _byModel[i].ModelIndex += count;

        var newRows = new HierarchicalRow<TModel>[count];

        for (var i = 0; i < count; ++i)
        {
            newRows[i] = new HierarchicalRow<TModel>(_rows, _parent, start + i, (TModel)items[i]!);

            if (_rows.IsFiltered)
                newRows[i].IsFilterVisible = _rows.EvaluateSafe(newRows[i].Model);
        }

        _byModel.InsertRange(start, newRows);

        // 新行还不在显示中：读取初始展开状态不会改动显示中的行，它们的子孙随下面的插入一起加入。
        foreach (var row in newRows)
            row.InitializeExpandedState();

        if (_disposed)
            return;

        var shown = IsShownInFlat;

        if (_display is not null)
        {
            InsertFiltered(start, items, newRows, shown);
            return;
        }

        if (_sorter is null)
        {
            if (shown)
            {
                var index = GetFlatInsertIndex(start + count);
                var block = new List<HierarchicalRow<TModel>>();

                foreach (var row in newRows)
                    HierarchicalRows<TModel>.AppendVisibleSubtree(row, block);

                _rows.InsertIntoFlat(index, block);
            }

            return;
        }

        var sorted = _sorted!;
        _sorter.Inserted(start, items);

        for (var i = 0; i < sorted.Count; ++i)
        {
            if (sorted[i] >= start)
                sorted[i] += count;
        }

        for (var i = 0; i < count; ++i)
        {
            var modelIndex = start + i;
            var displayIndex = SortHelper<int>.BinarySearch(sorted, modelIndex, _compare);

            if (displayIndex < 0)
                displayIndex = ~displayIndex;

            sorted.Insert(displayIndex, modelIndex);

            if (shown)
            {
                var block = new List<HierarchicalRow<TModel>>();
                HierarchicalRows<TModel>.AppendVisibleSubtree(newRows[i], block);
                _rows.InsertIntoFlat(GetFlatInsertIndex(displayIndex + 1), block);
            }
        }
    }

    private void InsertFiltered(int start, IList items, HierarchicalRow<TModel>[] newRows, bool shown)
    {
        var count = newRows.Length;

        if (_sorter is { } sorter)
        {
            var sorted = _sorted!;
            sorter.Inserted(start, items);

            for (var i = 0; i < sorted.Count; ++i)
            {
                if (sorted[i] >= start)
                    sorted[i] += count;
            }

            for (var i = 0; i < count; ++i)
            {
                var index = SortHelper<int>.BinarySearch(sorted, start + i, _compare);
                sorted.Insert(index < 0 ? ~index : index, start + i);
            }
        }

        var display = _display!;

        for (var i = 0; i < display.Count; ++i)
        {
            if (display[i] >= start)
                display[i] += count;
        }

        for (var i = 0; i < count; ++i)
        {
            if (!newRows[i].IsFilterVisible)
                continue;

            var modelIndex = start + i;
            var displayIndex = _sorter is not null ?
                SortHelper<int>.BinarySearch(display, modelIndex, _compare) :
                display.BinarySearch(modelIndex);

            if (displayIndex < 0)
                displayIndex = ~displayIndex;

            display.Insert(displayIndex, modelIndex);

            if (shown)
            {
                var block = new List<HierarchicalRow<TModel>>();
                HierarchicalRows<TModel>.AppendVisibleSubtree(newRows[i], block);
                _rows.InsertIntoFlat(GetFlatInsertIndex(displayIndex + 1), block);
            }
        }
    }

    private void Remove(int start, int count)
    {
        if (count == 0)
            return;

        var removed = _byModel.GetRange(start, count);

        if (IsShownInFlat)
        {
            if (_sorter is null && _display is null)
            {
                var first = _rows.GetFlatIndex(removed[0]);
                var end = _rows.GetSubtreeEnd(_rows.GetFlatIndex(removed[^1]));
                _rows.RemoveFromFlat(first, end - first);
            }
            else
            {
                foreach (var row in removed)
                {
                    var index = _rows.GetFlatIndex(row);

                    if (index >= 0)
                        _rows.RemoveFromFlat(index, _rows.GetSubtreeEnd(index) - index);
                }
            }
        }

        _byModel.RemoveRange(start, count);

        for (var i = start; i < _byModel.Count; ++i)
            _byModel[i].ModelIndex -= count;

        if (_sorter is not null)
        {
            _sorter.Removed(start, count);
            var sorted = _sorted!;

            for (var i = sorted.Count - 1; i >= 0; --i)
            {
                var ix = sorted[i];

                if (ix >= start && ix < start + count)
                    sorted.RemoveAt(i);
                else if (ix >= start + count)
                    sorted[i] = ix - count;
            }
        }

        if (_display is { } display)
        {
            for (var i = display.Count - 1; i >= 0; --i)
            {
                var ix = display[i];

                if (ix >= start && ix < start + count)
                    display.RemoveAt(i);
                else if (ix >= start + count)
                    display[i] = ix - count;
            }
        }

        foreach (var row in removed)
            row.Dispose();
    }

    private void Move(int oldIndex, int newIndex, int count)
    {
        var shown = IsShownInFlat;
        var moved = _byModel.GetRange(oldIndex, count);

        if (_sorter is null && _display is null)
        {
            List<HierarchicalRow<TModel>>? block = null;

            if (shown)
            {
                var first = _rows.GetFlatIndex(moved[0]);
                var end = _rows.GetSubtreeEnd(_rows.GetFlatIndex(moved[^1]));
                block = _rows.RemoveFromFlat(first, end - first);
            }

            Reorder(oldIndex, newIndex, moved);

            if (block is not null)
                _rows.InsertIntoFlat(GetFlatInsertIndex(newIndex + count), block);

            return;
        }

        // 排序或过滤时：键随项移动，值相同的行之间可能换序，整级重新排列；移动的项保持原来的过滤结果。
        var blockStart = 0;

        if (shown)
        {
            blockStart = GetStartOfBlock();
            _rows.RemoveFromFlat(blockStart, GetEndOfBlock() - blockStart);
        }

        Reorder(oldIndex, newIndex, moved);

        if (_sorter is not null)
        {
            _sorter.Moved(oldIndex, newIndex, count);
            _sorted = StableSort.SortedMap(_byModel.Count, _compare);
        }

        RebuildDisplay();

        if (shown)
            _rows.InsertIntoFlat(blockStart, CollectVisibleBlock());
    }

    private void Reorder(int oldIndex, int newIndex, List<HierarchicalRow<TModel>> moved)
    {
        _byModel.RemoveRange(oldIndex, moved.Count);
        _byModel.InsertRange(newIndex, moved);

        for (var i = 0; i < _byModel.Count; ++i)
            _byModel[i].ModelIndex = i;
    }

    private void Reset()
    {
        var shown = IsShownInFlat;
        var blockStart = 0;

        if (shown && _parent is not null)
        {
            blockStart = GetStartOfBlock();
            _rows.RemoveFromFlat(blockStart, GetEndOfBlock() - blockStart);
        }

        foreach (var row in _byModel)
            row.Dispose();

        _byModel.Clear();
        CreateRows();

        if (_disposed || !shown)
            return;

        if (_parent is null)
            _rows.ResetFlat();
        else
            _rows.InsertIntoFlat(blockStart, CollectVisibleBlock());
    }

    private List<HierarchicalRow<TModel>> CollectVisibleBlock()
    {
        var block = new List<HierarchicalRow<TModel>>();

        for (var i = 0; i < DisplayCount; ++i)
            HierarchicalRows<TModel>.AppendVisibleSubtree(GetDisplayRow(i), block);

        return block;
    }

    private int CompareByModelIndex(int x, int y)
    {
        var c = _sorter!.Compare(_items, x, y);

        if (c == 0)
            return x - y; // 值相同时按数据顺序，保证排序稳定

        return c > 0 ? 1 : -1;
    }
}

internal sealed class HierarchicalRow<TModel> : IHierarchicalRowModel, IWeakEventSubscriber<PropertyChangedEventArgs>, IDisposable
{
    private readonly HierarchicalRows<TModel> _rows;
    private bool _isExpanded;
    private bool? _showExpander;
    private bool? _noShownChildren;
    private bool? _reportedShowExpander;
    private IndexPath _path;
    private int _pathVersion = -1;
    private bool _subscribed;

    public HierarchicalRow(HierarchicalRows<TModel> rows, HierarchicalRow<TModel>? parent, int modelIndex, TModel model)
    {
        _rows = rows;
        Parent = parent;
        ModelIndex = modelIndex;
        Model = model;
        Depth = parent is null ? 0 : parent.Depth + 1;
    }

    public HierarchicalRow<TModel>? Parent { get; }

    public TModel Model { get; }

    object? ITreeDataGridRowModel.Model => Model;

    public int ModelIndex { get; set; }

    public int Depth { get; }

    public int Indent => Depth;

    public int FlatIndex { get; set; } = -1;

    public bool IsFilterVisible { get; set; } = true;

    public HierarchicalRowList<TModel>? ChildList { get; private set; }

    public bool IsDisposed { get; private set; }

    public IndexPath ModelIndexPath
    {
        get
        {
            var version = _rows.PathVersion;

            if (_pathVersion != version)
            {
                _path = Parent is null ? new IndexPath(ModelIndex) : Parent.ModelIndexPath.Append(ModelIndex);
                _pathVersion = version;
            }

            return _path;
        }
    }

    public object? Header => ModelIndexPath;

    public GridLength Height
    {
        get => GridLength.Auto;
        set { }
    }

    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (value)
                Expand();
            else
                Collapse();
        }
    }

    public bool ShowExpander
    {
        get
        {
            var value = BaseShowExpander && !(_rows.IsFiltered && NoShownChildren);
            _reportedShowExpander = value;
            return value;
        }
    }

    private bool BaseShowExpander => _showExpander ??= Model is not null && _rows.Column.HasChildren(Model);

    private bool NoShownChildren => _noShownChildren ??= ComputeNoShownChildren();

    public event PropertyChangedEventHandler? PropertyChanged;

    public void UpdateShowExpander(bool value)
    {
        if (_showExpander != value)
        {
            _showExpander = value;
            _noShownChildren = null;
            RaisePropertyChanged(nameof(ShowExpander));
        }
    }

    public void InvalidateFilterExpander()
    {
        _noShownChildren = null;

        if (_reportedShowExpander is not { } old)
            return;

        if (IsDisposed || !_rows.IsInFlat(this))
        {
            _reportedShowExpander = null;
            return;
        }

        if (ShowExpander != old)
            RaisePropertyChanged(nameof(ShowExpander));
    }

    public void InitializeExpandedState()
    {
        UpdateSubscription();

        if (_rows.Column.IsExpandedBinding is not null && Model is not null && _rows.Column.GetModelIsExpanded(Model))
            Expand();
    }

    public bool Expand()
    {
        if (_isExpanded)
            return true;

        if (IsDisposed || Model is null)
            return false;

        var column = _rows.Column;

        if (!column.HasChildren(Model))
        {
            RefuseExpand();
            return false;
        }

        _rows.Owner.OnRowExpanding(this);

        // 事件处理中可能删除了这一行、或者已经展开了它。
        if (IsDisposed || _isExpanded)
            return _isExpanded;

        var children = column.GetChildModels(Model);

        if (ChildList is null || !ReferenceEquals(ChildList.Source, children))
        {
            var replaced = ChildList is not null;
            ChildList?.Dispose();
            ChildList = null;

            if (children is not null)
                CreateChildList(children);

            if (replaced)
                _rows.Owner.OnChildrenReplaced(this);
        }

        // 子集合为空：能通知变化时保持展开，等待异步加载的子项加入；否则不展开。
        if (!(ChildList is { Count: > 0 } || children is INotifyCollectionChanged))
        {
            RefuseExpand();
            return false;
        }

        _isExpanded = true;
        UpdateSubscription();

        if (column.HasChildrenBinding is null)
            UpdateShowExpander(ChildList!.Count > 0);

        if (ChildList is not null && _rows.IsInFlat(this))
            _rows.InsertIntoFlat(_rows.GetFlatIndex(this) + 1, CollectChildBlock());

        RaisePropertyChanged(nameof(IsExpanded));
        InvalidateFilterExpander();
        column.SetModelIsExpanded(Model, true);
        _rows.Owner.OnRowExpanded(this);
        return true;
    }

    public void Collapse()
    {
        if (!_isExpanded || IsDisposed)
            return;

        _rows.Owner.OnRowCollapsing(this);

        if (!_isExpanded || IsDisposed)
            return;

        var index = _rows.IsInFlat(this) ? _rows.GetFlatIndex(this) : -1;
        _isExpanded = false;
        UpdateSubscription();

        if (index >= 0)
            _rows.RemoveFromFlat(index + 1, _rows.GetSubtreeEnd(index) - index - 1);

        RaisePropertyChanged(nameof(IsExpanded));

        if (Model is not null)
            _rows.Column.SetModelIsExpanded(Model, false);

        _rows.OnRowCollapsed(this);
        _rows.Owner.OnRowCollapsed(this);
    }

    public void OnModelIsExpandedChanged(bool value)
    {
        if (value != _isExpanded && !IsDisposed)
            IsExpanded = value;
    }

    public void OnChildrenMaybeReplaced()
    {
        if (IsDisposed || ChildList is null || Model is null)
            return;

        var column = _rows.Column;
        var children = column.GetChildModels(Model);

        if (ReferenceEquals(children, ChildList.Source))
            return;

        if (!_isExpanded)
        {
            // 收起着：下次展开时重新建立。
            ChildList.Dispose();
            ChildList = null;
            _rows.Owner.OnChildrenReplaced(this);

            if (column.HasChildrenBinding is null)
                UpdateShowExpander(TreeDataGridHierarchicalExpanderColumn.HasAny(children));

            InvalidateFilterExpander();
            return;
        }

        var index = _rows.IsInFlat(this) ? _rows.GetFlatIndex(this) : -1;

        if (index >= 0)
            _rows.RemoveFromFlat(index + 1, _rows.GetSubtreeEnd(index) - index - 1);

        ChildList.Dispose();
        ChildList = null;

        if (children is not null)
            CreateChildList(children);

        _rows.Owner.OnChildrenReplaced(this);

        if (ChildList is { Count: > 0 } || children is INotifyCollectionChanged)
        {
            if (ChildList is not null && index >= 0)
                _rows.InsertIntoFlat(_rows.GetFlatIndex(this) + 1, CollectChildBlock());

            if (column.HasChildrenBinding is null)
                UpdateShowExpander(ChildList?.Count > 0);
        }
        else
        {
            // 新的子集合为空、且不能通知变化：收起。
            _isExpanded = false;
            UpdateSubscription();

            if (column.HasChildrenBinding is null)
                UpdateShowExpander(false);

            RaisePropertyChanged(nameof(IsExpanded));
            column.SetModelIsExpanded(Model, false);
        }

        InvalidateFilterExpander();
    }

    public void OnChildCountChanged(int count)
    {
        if (_rows.Column.HasChildrenBinding is null)
            UpdateShowExpander(count > 0);
    }

    public void Dispose()
    {
        if (IsDisposed)
            return;

        if (_subscribed && Model is INotifyPropertyChanged inpc)
            WeakEvents.ThreadSafePropertyChanged.Unsubscribe(inpc, this);

        _subscribed = false;
        IsDisposed = true;
        ChildList?.Dispose();
        ChildList = null;
        PropertyChanged = null;
    }

    void IWeakEventSubscriber<PropertyChangedEventArgs>.OnEvent(object? sender, WeakEvent ev, PropertyChangedEventArgs e)
    {
        if (IsDisposed || Model is null)
            return;

        var column = _rows.Column;
        var name = e.PropertyName;
        var all = string.IsNullOrEmpty(name);

        if (column.IsExpandedBinding is not null && (all || name == column.IsExpandedPropertyName))
            OnModelIsExpandedChanged(column.GetModelIsExpanded(Model));

        if (_isExpanded && (all || name == column.ChildrenPropertyName))
            OnChildrenMaybeReplaced();
    }

    private bool ComputeNoShownChildren()
    {
        if (ChildList is { } list)
            return list.DisplayCount == 0;

        var column = _rows.Column;

        if (column.HasChildrenBinding is not null || Model is null)
            return false;

        if (column.GetChildModels(Model) is not { } children)
            return true;

        foreach (var child in children)
        {
            if (_rows.EvaluateSafe((TModel)child!))
                return false;
        }

        return true;
    }

    private void CreateChildList(IEnumerable children)
    {
        ChildList = new HierarchicalRowList<TModel>(
            _rows,
            this,
            children,
            TreeDataGridItemsSourceView<TModel>.GetOrCreate(children),
            ownsView: children is not TreeDataGridItemsSourceView);
        ChildList.CreateRows();
    }

    private List<HierarchicalRow<TModel>> CollectChildBlock()
    {
        var block = new List<HierarchicalRow<TModel>>();

        if (ChildList is { } children)
        {
            for (var i = 0; i < children.DisplayCount; ++i)
                HierarchicalRows<TModel>.AppendVisibleSubtree(children.GetDisplayRow(i), block);
        }

        return block;
    }

    private void RefuseExpand()
    {
        if (_rows.Column.HasChildrenBinding is null)
            UpdateShowExpander(false);
        else if (ChildList is { Count: 0 })
            UpdateShowExpander(false);

        if (Model is not null)
            _rows.Column.SetModelIsExpanded(Model, false);

        RaisePropertyChanged(nameof(IsExpanded));
    }

    private void UpdateSubscription()
    {
        var column = _rows.Column;
        var need = !IsDisposed &&
                   Model is INotifyPropertyChanged &&
                   (column.IsExpandedPropertyName is not null || (_isExpanded && column.ChildrenPropertyName is not null));

        if (need == _subscribed)
            return;

        _subscribed = need;
        var inpc = (INotifyPropertyChanged)Model!;

        if (need)
            WeakEvents.ThreadSafePropertyChanged.Subscribe(inpc, this);
        else
            WeakEvents.ThreadSafePropertyChanged.Unsubscribe(inpc, this);
    }

    private void RaisePropertyChanged(string propertyName)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
