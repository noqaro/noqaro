using System.Collections;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;

using Avalonia.Controls;
using Avalonia.Logging;
using Noqaro.Jewel.Controls.Models;
using Noqaro.Jewel.Controls.Utils;

namespace Noqaro.Jewel.Controls;

internal sealed class FlatTreeDataGridRows<TModel> : TreeDataGridRows, IDisposable
{
    private static readonly NotifyCollectionChangedEventArgs s_reset = new(NotifyCollectionChangedAction.Reset);
    private readonly FlatRowModel<TModel> _row = new();
    private readonly Comparison<int> _compareItemsByIndex;
    private TreeDataGridItemsSourceView<TModel> _items;
    private RowSorter? _sorter;
    private List<int>? _sortedIndexes;
    private int[]? _rowIndexOfModel;
    private Func<TModel, bool>? _filter;
    private List<bool>? _visible;
    private List<int>? _display;
    private int _heldIndex = -1;

    public FlatTreeDataGridRows(TreeDataGridItemsSourceView<TModel> items, RowSorter? sorter, Func<TModel, bool>? filter = null)
    {
        _items = items;
        _items.CollectionChanged += OnItemsCollectionChanged;
        _compareItemsByIndex = CompareItemsByIndex;

        if (filter is not null)
        {
            _filter = filter;
            _visible = EvaluateAllSafe();
        }

        if (sorter is not null)
            Sort(sorter, raise: false);
        else
            RebuildDisplay();
    }

    public Func<int>? EditingIndexProvider { get; set; }

    public bool IsFiltered => _filter is not null;

    public override int Count => _display?.Count ?? _sortedIndexes?.Count ?? _items.Count;

    public override ITreeDataGridRowModel this[int index]
    {
        get
        {
            var modelIndex = ModelIndexAt(index);
            return _row.Update(modelIndex, _items[modelIndex]);
        }
    }

    public bool IsShown(int modelIndex) => _visible is null || _visible[modelIndex];

    public void Dispose()
    {
        SetItems(TreeDataGridItemsSourceView<TModel>.Empty);
        _sorter?.Dispose();
        _sorter = null;
    }

    public void SetItems(TreeDataGridItemsSourceView<TModel> items)
    {
        _items.CollectionChanged -= OnItemsCollectionChanged;
        _items = items;

        if (!ReferenceEquals(items, TreeDataGridItemsSourceView<TModel>.Empty))
            _items.CollectionChanged += OnItemsCollectionChanged;

        OnItemsCollectionChanged(null, s_reset);
    }

    public void Sort(RowSorter? sorter) => Sort(sorter, raise: true);

    public RowsFilterChange? SetFilter(Func<TModel, bool>? filter)
    {
        var editing = EditingIndexProvider?.Invoke() ?? -1;
        var held = -1;
        List<bool>? visible = null;

        if (filter is not null)
        {
            var count = _items.Count;
            visible = new List<bool>(count);

            for (var i = 0; i < count; ++i)
            {
                var shown = filter(_items[i]);

                if (!shown && i == editing)
                {
                    shown = true;
                    held = i;
                }

                visible.Add(shown);
            }
        }

        _filter = filter;
        _heldIndex = held;
        return ApplyVisibility(visible, allowReset: editing < 0);
    }

    public RowsFilterChange? ReleaseHeld()
    {
        var index = _heldIndex;

        if (index < 0 || _visible is null || index >= _visible.Count)
        {
            _heldIndex = -1;
            return null;
        }

        if ((EditingIndexProvider?.Invoke() ?? -1) == index)
            return null;

        _heldIndex = -1;

        if (EvaluateSafe(_items[index]))
            return null;

        var visible = new List<bool>(_visible) { [index] = false };
        return ApplyVisibility(visible, allowReset: false);
    }

    internal override bool IsFilteredOut(IndexPath modelIndex)
    {
        return _visible is not null &&
               modelIndex.Count == 1 &&
               modelIndex[0] >= 0 &&
               modelIndex[0] < _visible.Count &&
               !_visible[modelIndex[0]];
    }

    internal override int ModelIndexToRowIndex(IndexPath modelIndex)
    {
        if (modelIndex.Count != 1)
            return -1;

        var i = modelIndex[0];

        if (i < 0 || i >= _items.Count)
            return -1;

        var map = _display ?? _sortedIndexes;

        if (map is null)
            return i;

        if (_rowIndexOfModel is null)
        {
            _rowIndexOfModel = new int[_items.Count];

            if (_display is not null)
                Array.Fill(_rowIndexOfModel, -1);

            for (var r = 0; r < map.Count; ++r)
                _rowIndexOfModel[map[r]] = r;
        }

        return _rowIndexOfModel[i];
    }

    internal override IndexPath RowIndexToModelIndex(int rowIndex)
    {
        if (rowIndex < 0 || rowIndex >= Count)
            return default;

        return ModelIndexAt(rowIndex);
    }

    private int ModelIndexAt(int rowIndex)
    {
        if (_display is not null)
            return _display[rowIndex];

        return _sortedIndexes?[rowIndex] ?? rowIndex;
    }

    private void Sort(RowSorter? sorter, bool raise)
    {
        if (!ReferenceEquals(_sorter, sorter))
            _sorter?.Dispose();

        _sorter = sorter;
        _rowIndexOfModel = null;

        if (sorter is not null)
        {
            sorter.Reset(_items);
            _sortedIndexes = StableSort.SortedMap(_items.Count, _compareItemsByIndex);
        }
        else
        {
            _sortedIndexes = null;
        }

        RebuildDisplay();

        if (raise)
            OnCollectionChanged(s_reset);
    }

    private void RebuildDisplay()
    {
        _rowIndexOfModel = null;

        if (_visible is null)
        {
            _display = null;
            return;
        }

        var order = _sortedIndexes;
        var count = _items.Count;
        var display = new List<int>();

        for (var k = 0; k < count; ++k)
        {
            var m = order?[k] ?? k;

            if (_visible[m])
                display.Add(m);
        }

        _display = display;
    }

    private RowsFilterChange? ApplyVisibility(List<bool>? visible, bool allowReset)
    {
        var oldVisible = _visible;
        var order = _sortedIndexes;
        var count = _items.Count;
        var runs = 0;
        var state = 0;

        for (var k = 0; k < count; ++k)
        {
            var m = order?[k] ?? k;
            var was = oldVisible?[m] ?? true;
            var now = visible?[m] ?? true;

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
        }

        if (runs == 0)
        {
            _visible = visible;
            RebuildDisplay();
            return null;
        }

        RaiseFilterChanging();

        var oldRows = new int[Count];

        for (var r = 0; r < oldRows.Length; ++r)
            oldRows[r] = ModelIndexAt(r);

        int Map(int oldRow)
        {
            for (var k = oldRow; k < oldRows.Length; ++k)
            {
                var m = oldRows[k];

                if (IsShown(m))
                    return ModelIndexToRowIndex(m);
            }

            return -1;
        }

        if (allowReset && runs > RowsFilterChange.MaxRuns)
        {
            _visible = visible;
            RebuildDisplay();
            OnCollectionChanged(s_reset);
            return new RowsFilterChange(isReset: true, Map);
        }

        // 成段通知：从原来显示的行出发，按排序顺序走一遍，逐段删除 / 插入。
        var display = _display ?? (order is not null ? new List<int>(order) : CreateIdentity(count));
        _display = display;
        _visible = visible;

        var pos = 0;
        var pending = new List<int>();
        var pendingKind = 0;

        for (var k = 0; k < count; ++k)
        {
            var m = order?[k] ?? k;
            var was = oldVisible?[m] ?? true;
            var now = visible?[m] ?? true;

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
                pending.Add(m);
            }
        }

        Flush();

        if (visible is null)
        {
            _display = null;
            _rowIndexOfModel = null;
        }

        return new RowsFilterChange(isReset: false, Map);

        void Flush()
        {
            if (pending.Count == 0)
            {
                pendingKind = 0;
                return;
            }

            var models = pending.ToArray();
            pending.Clear();
            _rowIndexOfModel = null;

            if (pendingKind == 1)
            {
                display.RemoveRange(pos, models.Length);
                OnCollectionChanged(new NotifyCollectionChangedEventArgs(
                    NotifyCollectionChangedAction.Remove,
                    new ModelIndexRowList(_items, models),
                    pos));
            }
            else
            {
                display.InsertRange(pos, models);
                OnCollectionChanged(new NotifyCollectionChangedEventArgs(
                    NotifyCollectionChangedAction.Add,
                    new ModelIndexRowList(_items, models),
                    pos));
                pos += models.Length;
            }

            pendingKind = 0;
        }
    }

    private static List<int> CreateIdentity(int count)
    {
        var list = new List<int>(count);

        for (var i = 0; i < count; ++i)
            list.Add(i);

        return list;
    }

    private List<bool> EvaluateAllSafe()
    {
        var count = _items.Count;
        var visible = new List<bool>(count);

        for (var i = 0; i < count; ++i)
            visible.Add(EvaluateSafe(_items[i]));

        return visible;
    }

    private bool EvaluateSafe(TModel item)
    {
        try
        {
            return _filter is null || _filter(item);
        }
        catch (Exception ex)
        {
            Logger.TryGet(LogEventLevel.Error, LogArea.Control)?.Log(this, "TreeDataGrid filter threw an exception: {Exception}", ex);
            return true;
        }
    }

    private void OnItemsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        _rowIndexOfModel = null;

        if (_visible is not null)
            OnItemsCollectionChangedFiltered(e);
        else if (_sorter is null)
            OnItemsCollectionChangedUnsorted(e);
        else
            OnItemsCollectionChangedSorted(e);
    }

    private void OnItemsCollectionChangedFiltered(NotifyCollectionChangedEventArgs e)
    {
        switch (e.Action)
        {
            case NotifyCollectionChangedAction.Add:
                if (e.NewStartingIndex < 0)
                    goto case NotifyCollectionChangedAction.Reset;
                InsertFiltered(e.NewStartingIndex, e.NewItems!, null);
                break;
            case NotifyCollectionChangedAction.Remove:
                if (e.OldStartingIndex < 0)
                    goto case NotifyCollectionChangedAction.Reset;
                RemoveFiltered(e.OldStartingIndex, e.OldItems!);
                break;
            case NotifyCollectionChangedAction.Replace:
                if (e.OldStartingIndex < 0 || e.NewStartingIndex < 0)
                    goto case NotifyCollectionChangedAction.Reset;
                RemoveFiltered(e.OldStartingIndex, e.OldItems!);
                InsertFiltered(e.NewStartingIndex, e.NewItems!, null);
                break;
            case NotifyCollectionChangedAction.Move:
                if (e.OldStartingIndex < 0 || e.NewStartingIndex < 0)
                    goto case NotifyCollectionChangedAction.Reset;

                // 移动的项保持原来的过滤结果。
                var flags = _visible!.GetRange(e.OldStartingIndex, e.OldItems!.Count);
                var held = _heldIndex >= e.OldStartingIndex && _heldIndex < e.OldStartingIndex + flags.Count ?
                    _heldIndex - e.OldStartingIndex : -1;
                RemoveFiltered(e.OldStartingIndex, e.OldItems!);
                InsertFiltered(e.NewStartingIndex, e.NewItems!, flags);

                if (held >= 0)
                    _heldIndex = e.NewStartingIndex + held;
                break;
            case NotifyCollectionChangedAction.Reset:
                _heldIndex = -1;
                _visible = EvaluateAllSafe();

                if (_sorter is not null)
                {
                    _sorter.Reset(_items);
                    _sortedIndexes = StableSort.SortedMap(_items.Count, _compareItemsByIndex);
                }

                RebuildDisplay();
                OnCollectionChanged(s_reset);
                break;
            default:
                throw new NotSupportedException();
        }
    }

    private void InsertFiltered(int start, IList items, List<bool>? flags)
    {
        var count = items.Count;

        if (count == 0)
            return;

        var shown = new bool[count];

        for (var i = 0; i < count; ++i)
            shown[i] = flags?[i] ?? EvaluateSafe((TModel)items[i]!);

        if (_sorter is { } sorter)
        {
            var sortedIndexes = _sortedIndexes!;
            sorter.Inserted(start, items);

            for (var i = 0; i < sortedIndexes.Count; ++i)
            {
                if (sortedIndexes[i] >= start)
                    sortedIndexes[i] += count;
            }

            for (var i = 0; i < count; ++i)
            {
                var index = SortHelper<int>.BinarySearch(sortedIndexes, start + i, _compareItemsByIndex);
                sortedIndexes.Insert(index < 0 ? ~index : index, start + i);
            }
        }

        _visible!.InsertRange(start, shown);

        if (_heldIndex >= start)
            _heldIndex += count;

        var display = _display!;

        for (var i = 0; i < display.Count; ++i)
        {
            if (display[i] >= start)
                display[i] += count;
        }

        _rowIndexOfModel = null;

        if (_sorter is null)
        {
            // 没有排序：新加入的显示行在显示中连在一起，一次通知。
            var added = new List<int>();

            for (var i = 0; i < count; ++i)
            {
                if (shown[i])
                    added.Add(start + i);
            }

            if (added.Count == 0)
                return;

            var pos = LowerBound(display, start);
            display.InsertRange(pos, added);
            OnCollectionChanged(new NotifyCollectionChangedEventArgs(
                NotifyCollectionChangedAction.Add,
                new ModelIndexRowList(_items, added.ToArray()),
                pos));
            return;
        }

        for (var i = 0; i < count; ++i)
        {
            if (!shown[i])
                continue;

            var modelIndex = start + i;
            var pos = SortHelper<int>.BinarySearch(display, modelIndex, _compareItemsByIndex);

            if (pos < 0)
                pos = ~pos;

            display.Insert(pos, modelIndex);
            _rowIndexOfModel = null;
            OnCollectionChanged(new NotifyCollectionChangedEventArgs(
                NotifyCollectionChangedAction.Add,
                new FlatRowModel<TModel>().Update(modelIndex, _items[modelIndex]),
                pos));
        }
    }

    private void RemoveFiltered(int start, IList removed)
    {
        var count = removed.Count;

        if (count == 0)
            return;

        var end = start + count;

        if (_sorter is { } sorter)
        {
            var sortedIndexes = _sortedIndexes!;
            sorter.Removed(start, count);

            for (var i = sortedIndexes.Count - 1; i >= 0; --i)
            {
                var ix = sortedIndexes[i];

                if (ix >= end)
                    sortedIndexes[i] = ix - count;
                else if (ix >= start)
                    sortedIndexes.RemoveAt(i);
            }
        }

        _visible!.RemoveRange(start, count);

        if (_heldIndex >= end)
            _heldIndex -= count;
        else if (_heldIndex >= start)
            _heldIndex = -1;

        var display = _display!;
        _rowIndexOfModel = null;

        if (_sorter is null)
        {
            // 没有排序：被删除的显示行在显示中连在一起，一次通知。
            var pos = LowerBound(display, start);
            var n = 0;

            while (pos + n < display.Count && display[pos + n] < end)
                ++n;

            var rows = new List<FlatRowModel<TModel>>(n);

            for (var j = 0; j < n; ++j)
            {
                var ix = display[pos + j];
                rows.Add(new FlatRowModel<TModel>().Update(ix, (TModel)removed[ix - start]!));
            }

            display.RemoveRange(pos, n);

            for (var i = pos; i < display.Count; ++i)
                display[i] -= count;

            if (n > 0)
                OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Remove, rows, pos));

            return;
        }

        for (var i = 0; i < display.Count; ++i)
        {
            var ix = display[i];

            if (ix >= start && ix < end)
            {
                display.RemoveAt(i);
                _rowIndexOfModel = null;
                OnCollectionChanged(new NotifyCollectionChangedEventArgs(
                    NotifyCollectionChangedAction.Remove,
                    new FlatRowModel<TModel>().Update(ix, (TModel)removed[ix - start]!),
                    i));
                --i;
            }
            else if (ix >= end)
            {
                display[i] = ix - count;
            }
        }
    }

    private static int LowerBound(List<int> sorted, int value)
    {
        int lo = 0, hi = sorted.Count;

        while (lo < hi)
        {
            var mid = (lo + hi) >>> 1;

            if (sorted[mid] < value)
                lo = mid + 1;
            else
                hi = mid;
        }

        return lo;
    }

    private void OnItemsCollectionChangedUnsorted(NotifyCollectionChangedEventArgs e)
    {
        var ev = e.Action switch
        {
            NotifyCollectionChangedAction.Add => new NotifyCollectionChangedEventArgs(
                e.Action,
                new RowModelList(e.NewItems!, e.NewStartingIndex),
                e.NewStartingIndex),
            NotifyCollectionChangedAction.Remove => new NotifyCollectionChangedEventArgs(
                e.Action,
                new RowModelList(e.OldItems!, e.OldStartingIndex),
                e.OldStartingIndex),
            NotifyCollectionChangedAction.Replace => new NotifyCollectionChangedEventArgs(
                e.Action,
                new RowModelList(e.NewItems!, e.NewStartingIndex),
                new RowModelList(e.OldItems!, e.OldStartingIndex),
                e.OldStartingIndex),
            NotifyCollectionChangedAction.Move => new NotifyCollectionChangedEventArgs(
                e.Action,
                new RowModelList(e.NewItems!, e.NewStartingIndex),
                e.NewStartingIndex,
                e.OldStartingIndex),
            NotifyCollectionChangedAction.Reset => s_reset,
            _ => throw new NotSupportedException(),
        };

        // Replace / Move 的位置为 -1（集合没给出位置）时按 Reset 处理。
        if (e.Action is NotifyCollectionChangedAction.Replace or NotifyCollectionChangedAction.Move &&
            e.OldStartingIndex < 0)
        {
            ev = s_reset;
        }

        OnCollectionChanged(ev);
    }

    private void OnItemsCollectionChangedSorted(NotifyCollectionChangedEventArgs e)
    {
        var sorter = _sorter!;
        var sortedIndexes = _sortedIndexes!;

        void Add(int startIndex, IList newItems)
        {
            var count = newItems.Count;
            sorter.Inserted(startIndex, newItems);

            for (var i = 0; i < sortedIndexes.Count; i++)
            {
                var ix = sortedIndexes[i];

                if (ix >= startIndex)
                    sortedIndexes[i] = ix + count;
            }

            for (var i = 0; i < count; ++i)
            {
                var modelIndex = startIndex + i;
                var index = SortHelper<int>.BinarySearch(sortedIndexes, modelIndex, _compareItemsByIndex);

                if (index < 0)
                    index = ~index;

                sortedIndexes.Insert(index, modelIndex);
                OnCollectionChanged(new NotifyCollectionChangedEventArgs(
                    NotifyCollectionChangedAction.Add,
                    new FlatRowModel<TModel>().Update(modelIndex, _items[modelIndex]),
                    index));
            }
        }

        void Remove(int startIndex, IList removed)
        {
            var count = removed.Count;
            var endIndex = startIndex + count;
            sorter.Removed(startIndex, count);

            for (var i = 0; i < sortedIndexes.Count; i++)
            {
                var ix = sortedIndexes[i];

                if (ix >= startIndex && ix < endIndex)
                {
                    sortedIndexes.RemoveAt(i);
                    OnCollectionChanged(new NotifyCollectionChangedEventArgs(
                        NotifyCollectionChangedAction.Remove,
                        new FlatRowModel<TModel>().Update(ix, (TModel)removed[ix - startIndex]!),
                        i));
                    --i;
                }
                else if (ix >= endIndex)
                {
                    sortedIndexes[i] = ix - count;
                }
            }
        }

        switch (e.Action)
        {
            case NotifyCollectionChangedAction.Add:
                Add(e.NewStartingIndex, e.NewItems!);
                break;
            case NotifyCollectionChangedAction.Remove:
                Remove(e.OldStartingIndex, e.OldItems!);
                break;
            case NotifyCollectionChangedAction.Replace:
            case NotifyCollectionChangedAction.Move:
                if (e.OldStartingIndex < 0)
                    goto case NotifyCollectionChangedAction.Reset;
                Remove(e.OldStartingIndex, e.OldItems!);
                Add(e.NewStartingIndex, e.NewItems!);
                break;
            case NotifyCollectionChangedAction.Reset:
                sorter.Reset(_items);
                _sortedIndexes = StableSort.SortedMap(_items.Count, _compareItemsByIndex);
                OnCollectionChanged(s_reset);
                break;
            default:
                throw new NotSupportedException();
        }
    }

    private int CompareItemsByIndex(int index1, int index2)
    {
        var c = _sorter!.Compare(_items, index1, index2);

        if (c == 0)
            return index1 - index2; // 值相同时按数据顺序，保证排序稳定

        // 用 -c 遇到 int.MinValue 会出错，统一为 ±1。
        return c > 0 ? 1 : -1;
    }

    private sealed class RowModelList : IList
    {
        private readonly IList _models;
        private readonly int _startIndex;

        public RowModelList(IList models, int startIndex)
        {
            _models = models;
            _startIndex = startIndex;
        }

        public object? this[int index]
        {
            get => new FlatRowModel<TModel>().Update(_startIndex + index, (TModel)_models[index]!);
            set => throw new NotSupportedException();
        }

        public int Count => _models.Count;
        public bool IsFixedSize => true;
        public bool IsReadOnly => true;
        public bool IsSynchronized => false;
        public object SyncRoot => this;
        public int Add(object? value) => throw new NotSupportedException();
        public void Clear() => throw new NotSupportedException();
        public bool Contains(object? value) => IndexOf(value) >= 0;

        public void CopyTo(Array array, int index)
        {
            for (var i = 0; i < Count; ++i)
                array.SetValue(this[i], index + i);
        }

        public IEnumerator GetEnumerator()
        {
            for (var i = 0; i < Count; ++i)
                yield return this[i];
        }

        public int IndexOf(object? value) => -1;
        public void Insert(int index, object? value) => throw new NotSupportedException();
        public void Remove(object? value) => throw new NotSupportedException();
        public void RemoveAt(int index) => throw new NotSupportedException();
    }
    private sealed class ModelIndexRowList : IList
    {
        private readonly TreeDataGridItemsSourceView<TModel> _items;
        private readonly int[] _modelIndexes;

        public ModelIndexRowList(TreeDataGridItemsSourceView<TModel> items, int[] modelIndexes)
        {
            _items = items;
            _modelIndexes = modelIndexes;
        }

        public object? this[int index]
        {
            get => new FlatRowModel<TModel>().Update(_modelIndexes[index], _items[_modelIndexes[index]]);
            set => throw new NotSupportedException();
        }

        public int Count => _modelIndexes.Length;
        public bool IsFixedSize => true;
        public bool IsReadOnly => true;
        public bool IsSynchronized => false;
        public object SyncRoot => this;
        public int Add(object? value) => throw new NotSupportedException();
        public void Clear() => throw new NotSupportedException();
        public bool Contains(object? value) => false;

        public void CopyTo(Array array, int index)
        {
            for (var i = 0; i < Count; ++i)
                array.SetValue(this[i], index + i);
        }

        public IEnumerator GetEnumerator()
        {
            for (var i = 0; i < Count; ++i)
                yield return this[i];
        }

        public int IndexOf(object? value) => -1;
        public void Insert(int index, object? value) => throw new NotSupportedException();
        public void Remove(object? value) => throw new NotSupportedException();
        public void RemoveAt(int index) => throw new NotSupportedException();
    }
}

internal sealed class FlatRowModel<TModel> : ITreeDataGridRowModel
{
    private int _modelIndex;
    [AllowNull] private TModel _model;

    public object? Header => _modelIndex;

    public TModel Model => _model;

    object? ITreeDataGridRowModel.Model => _model;

    public int ModelIndex => _modelIndex;

    public IndexPath ModelIndexPath => _modelIndex;

    public GridLength Height
    {
        get => GridLength.Auto;
        set { }
    }

    public FlatRowModel<TModel> Update(int modelIndex, TModel model)
    {
        _modelIndex = modelIndex;
        _model = model;
        return this;
    }
}

internal sealed class RowSortSpec : IDisposable
{
    private BindingEvaluator? _evaluator;

    private RowSortSpec(Comparison<object?> custom)
    {
        Custom = custom;
    }

    private RowSortSpec(BindingEvaluator evaluator, bool descending)
    {
        _evaluator = evaluator;
        Descending = descending;
    }

    public Comparison<object?>? Custom { get; }

    public bool Descending { get; }

    public static RowSortSpec? Create(TreeDataGridColumn column, ListSortDirection direction)
    {
        if (column.GetComparison(direction) is { } custom)
            return new RowSortSpec(custom);

        if (column.SortBinding is { } binding)
        {
            var evaluator = new BindingEvaluator(BindingEvaluator.CreateSortBinding(binding));
            return new RowSortSpec(evaluator, direction == ListSortDirection.Descending);
        }

        return null;
    }

    public static RowSortSpec FromComparison(Comparison<object?> comparison) => new(comparison);

    public object? GetKey(object? model) => _evaluator?.Evaluate(model);

    public void ReleaseModel() => _evaluator?.Evaluate(null);

    public void Dispose()
    {
        _evaluator?.Dispose();
        _evaluator = null;
    }
}

internal sealed class RowSorter : IDisposable
{
    private readonly bool _ownsSpec;
    private RowSortSpec? _spec;
    private List<object?>? _keys;

    public RowSorter(RowSortSpec spec)
        : this(spec, ownsSpec: false)
    {
    }

    private RowSorter(RowSortSpec spec, bool ownsSpec)
    {
        _spec = spec;
        _ownsSpec = ownsSpec;
    }

    public static RowSorter? Create(TreeDataGridColumn column, ListSortDirection direction)
    {
        return RowSortSpec.Create(column, direction) is { } spec ? new RowSorter(spec, ownsSpec: true) : null;
    }

    public void Reset(TreeDataGridItemsSourceView items)
    {
        if (_spec is null || _spec.Custom is not null)
            return;

        _keys = new List<object?>(items.Count);

        for (var i = 0; i < items.Count; ++i)
            _keys.Add(_spec.GetKey(items.GetAt(i)));

        _spec.ReleaseModel();
    }

    public void Inserted(int index, IList items)
    {
        if (_spec is null || _spec.Custom is not null || _keys is null)
            return;

        var keys = new object?[items.Count];

        for (var i = 0; i < keys.Length; ++i)
            keys[i] = _spec.GetKey(items[i]);

        _spec.ReleaseModel();
        _keys.InsertRange(index, keys);
    }

    public void Removed(int index, int count)
    {
        _keys?.RemoveRange(index, count);
    }

    public void Moved(int oldIndex, int newIndex, int count)
    {
        if (_keys is null)
            return;

        var keys = _keys.GetRange(oldIndex, count);
        _keys.RemoveRange(oldIndex, count);
        _keys.InsertRange(newIndex, keys);
    }

    public int Compare(TreeDataGridItemsSourceView items, int x, int y)
    {
        if (_spec!.Custom is { } custom)
            return custom(items.GetAt(x), items.GetAt(y));

        var c = CompareValues(_keys![x], _keys[y]);
        return _spec.Descending ? -Math.Sign(c) : c;
    }

    public void Dispose()
    {
        if (_ownsSpec)
            _spec?.Dispose();

        _spec = null;
        _keys = null;
    }

    internal static int CompareValues(object? a, object? b)
    {
        if (ReferenceEquals(a, b))
            return 0;
        if (a is null)
            return -1;
        if (b is null)
            return 1;

        if (a is string sa && b is string sb)
            return string.Compare(sa, sb, StringComparison.CurrentCulture);

        if (a.GetType() == b.GetType() && a is IComparable ca)
            return ca.CompareTo(b);

        if (IsNumber(a) && IsNumber(b))
        {
            return Convert.ToDouble(a, CultureInfo.InvariantCulture)
                .CompareTo(Convert.ToDouble(b, CultureInfo.InvariantCulture));
        }

        if (a is IComparable c)
        {
            try
            {
                return c.CompareTo(b);
            }
            catch (ArgumentException)
            {
            }
        }

        return string.Compare(
            Convert.ToString(a, CultureInfo.CurrentCulture),
            Convert.ToString(b, CultureInfo.CurrentCulture),
            StringComparison.CurrentCulture);
    }

    private static bool IsNumber(object o) => o is sbyte or byte or short or ushort or int or uint or long or ulong
        or float or double or decimal;
}
