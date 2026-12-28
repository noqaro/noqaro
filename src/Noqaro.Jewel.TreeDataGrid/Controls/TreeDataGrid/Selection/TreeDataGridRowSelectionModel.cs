using System.Collections;
using System.Diagnostics.CodeAnalysis;

namespace Noqaro.Jewel.Controls.Selection;

public partial class TreeDataGridRowSelectionModel<TModel> : TreeDataGridSelectionModel, ITreeDataGridRowSelection
{
    private readonly TreeDataGridSource<TModel> _owner;
    private readonly TreeSelectionNode<TModel> _root;
    private int _count;
    private bool _singleSelect = true;
    private IndexPath _anchorIndex;
    private IndexPath _rangeAnchorIndex;
    private IndexPath _selectedIndex;
    private Operation? _operation;
    private TreeSelectedIndexes<TModel>? _selectedIndexes;
    private TreeSelectedItems<TModel>? _selectedItems;
    private int _collectionChanging;

    public TreeDataGridRowSelectionModel(TreeDataGridSource<TModel> source)
    {
        _owner = source ?? throw new ArgumentNullException(nameof(source));
        _root = new TreeSelectionNode<TModel>(this);
        RootSource = source.ItemsForSelection;
    }

    public override bool IsCellSelectionModel => false;

    public int Count
    {
        get => _count;
        private set
        {
            if (_count != value)
            {
                _count = value;
                RaisePropertyChanged(nameof(Count));
            }
        }
    }

    public override bool SingleSelect
    {
        get => _singleSelect;
        set
        {
            if (_singleSelect != value)
            {
                if (value)
                    SelectedIndex = _selectedIndex;

                _singleSelect = value;
                RaisePropertyChanged(nameof(SingleSelect));
            }
        }
    }

    public IndexPath SelectedIndex
    {
        get => _selectedIndex;
        set
        {
            using var update = BatchUpdate();
            Clear();
            Select(value, updateRangeAnchorIndex: true);
        }
    }

    public IReadOnlyList<IndexPath> SelectedIndexes => _selectedIndexes ??= new TreeSelectedIndexes<TModel>(this);

    public TModel? SelectedItem => RootSource is null || _selectedIndex == default ? default : GetSelectedItemAt(_selectedIndex);

    public IReadOnlyList<TModel?> SelectedItems => _selectedItems ??= new TreeSelectedItems<TModel>(this);

    public IndexPath AnchorIndex
    {
        get => _anchorIndex;
        set
        {
            if (!TryGetItemAt(value, out _) || _owner.IsFilteredOut(value))
                return;

            using var update = BatchUpdate();
            update.Operation.AnchorIndex = value;
        }
    }

    public IndexPath RangeAnchorIndex
    {
        get => _rangeAnchorIndex;
        set
        {
            if (!TryGetItemAt(value, out _) || _owner.IsFilteredOut(value))
                return;

            using var update = BatchUpdate();
            update.Operation.RangeAnchorIndex = value;
        }
    }

    public override IEnumerable? Source
    {
        get => RootSource;
        set => RootSource = value;
    }

    object? ITreeDataGridRowSelection.SelectedItem => SelectedItem;

    IReadOnlyList<object?> ITreeDataGridRowSelection.SelectedItems => _selectedItems ??= new TreeSelectedItems<TModel>(this);

    internal TreeSelectionNode<TModel> Root => _root;

    internal int SourceVersion { get; private set; }

    private bool IsSourceCollectionChanging => _collectionChanging > 0;

    private IEnumerable? RootSource
    {
        get => _root.Source;
        set
        {
            if (_root.Source != value)
            {
                if (_root.Source is not null && value is not null)
                {
                    using var update = BatchUpdate();
                    Clear();
                }

                _root.Source = value;
            }
        }
    }

    public new event EventHandler<TreeDataGridSelectionChangedEventArgs<TModel>>? SelectionChanged;

    public BatchUpdateOperation BatchUpdate() => new(this);

    public void BeginBatchUpdate()
    {
        _operation ??= new Operation(this);
        ++_operation.UpdateCount;
    }

    public void EndBatchUpdate()
    {
        if (_operation is null || _operation.UpdateCount == 0)
            throw new InvalidOperationException("No batch update in progress.");

        if (--_operation.UpdateCount == 0)
            CommitOperation(_operation);
    }

    public void Clear()
    {
        _pressedPoint = s_invalidPoint;
        using var update = BatchUpdate();
        var o = update.Operation;
        _root.Clear(o);
        o.SelectedIndex = default;
    }

    public void Deselect(IndexPath index)
    {
        if (!IsSelected(index))
            return;

        using var update = BatchUpdate();
        var o = update.Operation;
        o.DeselectedRanges ??= new IndexRanges();
        o.SelectedRanges?.Remove(index);
        o.DeselectedRanges.Add(index);

        if (o.DeselectedRanges.Contains(_selectedIndex))
            o.SelectedIndex = GetFirstSelectedIndex(_root, except: o.DeselectedRanges);
    }

    public bool IsSelected(IndexPath index)
    {
        if (index == default)
            return false;

        var node = GetNode(index[..^1]);
        return node is not null && IndexRange.Contains(node.Ranges, index[^1]);
    }

    public void Select(IndexPath index) => Select(index, updateRangeAnchorIndex: false);

    public void SelectAll()
    {
        if (SingleSelect || RootSource is null)
            return;

        var rows = _owner.Rows;

        if (rows.Count == 0)
            return;

        using var update = BatchUpdate();
        var o = update.Operation;

        if (!_owner.IsHierarchical)
        {
            // 平铺数据：按数据顺序直接选中显示的行所在的区间（没有过滤时就是整个集合；排序后的行逐个选中会把区间打碎，10 万行时很慢）。
            o.SelectedRanges ??= new IndexRanges();

            foreach (var range in GetShownRanges(rows, _root.ItemsView!.Count))
            {
                o.DeselectedRanges?.Remove(default, range);
                o.SelectedRanges.Add(default, range);
            }

            foreach (var r in _root.Ranges)
                o.SelectedRanges.Remove(default, r);
        }
        else
        {
            for (var i = 0; i < rows.Count; ++i)
                SelectCore(o, rows.RowIndexToModelIndex(i));
        }

        if (o.SelectedIndex == default)
            o.SelectedIndex = rows.RowIndexToModelIndex(0);
    }

    public void SelectRange(IndexPath start, IndexPath end)
    {
        if (SingleSelect)
            return;

        var rows = _owner.Rows;
        var from = rows.ModelIndexToRowIndex(start);
        var to = rows.ModelIndexToRowIndex(end);

        if (from < 0 || to < 0)
            return;

        using var update = BatchUpdate();
        Clear();
        SelectRowRange(update.Operation, from, to);
        update.Operation.RangeAnchorIndex = start;
        update.Operation.AnchorIndex = end;
    }

    internal IEnumerable? GetChildren(TModel node) => _owner.GetModelChildren(node);

    internal void MoveSelectionOutOfCollapsed(IReadOnlyList<IndexPath> collapsed, Func<IndexPath, IndexPath> nearestVisible)
    {
        using var update = BatchUpdate();
        var o = update.Operation;

        foreach (var path in collapsed)
        {
            var target = nearestVisible(path);

            if (GetNode(path) is { } node && (node.Ranges.Count > 0 || node.HasChildren))
            {
                node.Clear(o);

                if (target != default)
                    SelectCore(o, target);

                if (path.IsAncestorOf(o.SelectedIndex))
                    o.SelectedIndex = target != default ? target : GetFirstSelectedIndex(_root, except: o.DeselectedRanges);
            }

            if (path.IsAncestorOf(o.AnchorIndex))
                o.AnchorIndex = target;

            if (path.IsAncestorOf(o.RangeAnchorIndex))
                o.RangeAnchorIndex = target;
        }
    }

    internal void DeselectFilteredOut(Func<IndexPath, bool> isFilteredOut)
    {
        using var update = BatchUpdate();
        var o = update.Operation;
        var hidden = new List<IndexPath>();
        CollectSelected(_root, isFilteredOut, hidden);

        if (hidden.Count > 0)
        {
            o.DeselectedRanges ??= new IndexRanges();

            foreach (var index in hidden)
            {
                o.SelectedRanges?.Remove(index);
                o.DeselectedRanges.Add(index);
            }

            if (o.DeselectedRanges.Contains(o.SelectedIndex))
                o.SelectedIndex = GetFirstSelectedIndex(_root, except: o.DeselectedRanges);
        }

        if (o.AnchorIndex != default && isFilteredOut(o.AnchorIndex))
            o.AnchorIndex = default;

        if (o.RangeAnchorIndex != default && isFilteredOut(o.RangeAnchorIndex))
            o.RangeAnchorIndex = default;

        static void CollectSelected(TreeSelectionNode<TModel> node, Func<IndexPath, bool> isFilteredOut, List<IndexPath> into)
        {
            foreach (var range in node.Ranges)
            {
                for (var i = range.Begin; i <= range.End; ++i)
                {
                    var index = node.Path.Append(i);

                    if (isFilteredOut(index))
                        into.Add(index);
                }
            }

            if (node.Children is not null)
            {
                foreach (var child in node.Children)
                {
                    if (child is not null)
                        CollectSelected(child, isFilteredOut, into);
                }
            }
        }
    }

    internal void OnChildrenReplaced(IndexPath path, TModel model)
    {
        if (GetNode(path) is { } node && path.Count > 0)
            node.ResetSource(GetChildren(model));
    }

    internal TModel GetSelectedItemAt(in IndexPath path)
    {
        if (path == default)
            throw new ArgumentOutOfRangeException(nameof(path));

        if (RootSource is null)
            throw new InvalidOperationException("Cannot get item from null Source.");

        var node = GetNode(path[..^1]);

        if (node?.ItemsView is { } items && path[^1] < items.Count)
            return items[path[^1]];

        throw new ArgumentOutOfRangeException(nameof(path));
    }

    internal void OnNodeCollectionChangeStarted()
    {
        _pressedPoint = s_invalidPoint;
        ++_collectionChanging;
        ++SourceVersion;
    }

    internal void OnNodeCollectionChanged(
        IndexPath parentIndex,
        int shiftStartIndex,
        int shiftEndIndex,
        int shiftDelta,
        bool raiseIndexesChanged,
        IReadOnlyList<TModel>? removed)
    {
        if (_operation?.UpdateCount > 0)
            throw new InvalidOperationException("Source collection was modified during selection update.");

        if (shiftDelta == 0 && !(removed?.Count > 0))
            return;

        if (raiseIndexesChanged)
            RaiseIndexesChanged(new TreeDataGridIndexesChangedEventArgs(parentIndex, shiftStartIndex, shiftEndIndex, shiftDelta));

        // 按插入 / 删除平移或清除 SelectedIndex 与 AnchorIndex。
        var hadSelection = _selectedIndex != default;
        var selectedIndexChanged = ShiftIndex(parentIndex, shiftStartIndex, shiftDelta, ref _selectedIndex);
        var anchorIndexChanged = ShiftIndex(parentIndex, shiftStartIndex, shiftDelta, ref _anchorIndex);
        var rangeAnchorIndexChanged = ShiftIndex(parentIndex, shiftStartIndex, shiftDelta, ref _rangeAnchorIndex);
        var selectedItemChanged = false;

        // Replace 可能让 SelectedIndex 不再选中。
        if (hadSelection && !IsSelected(_selectedIndex))
        {
            _selectedIndex = GetFirstSelectedIndex(_root);
            selectedIndexChanged = selectedItemChanged = true;
        }

        if (removed?.Count > 0)
        {
            Count -= removed.Count;
            RaiseSelectionChanged(new TreeDataGridSelectionChangedEventArgs<TModel>(deselectedItems: removed));
        }

        if (selectedIndexChanged)
            RaisePropertyChanged(nameof(SelectedIndex));
        if (selectedItemChanged)
            RaisePropertyChanged(nameof(SelectedItem));
        if (anchorIndexChanged)
            RaisePropertyChanged(nameof(AnchorIndex));
        if (rangeAnchorIndexChanged)
            RaisePropertyChanged(nameof(RangeAnchorIndex));
    }

    internal void OnNodeCollectionChangeFinished()
    {
        if (--_collectionChanging == 0)
            OnSourceCollectionChangeFinished();
    }

    internal void OnNodeCollectionReset(IndexPath parentIndex, int removeCount)
    {
        var selectedIndexChanged = false;
        var anchorIndexChanged = false;
        var selectedItemChanged = false;

        if (_selectedIndex != default && !IsSelected(_selectedIndex))
        {
            _selectedIndex = GetFirstSelectedIndex(_root);
            selectedIndexChanged = selectedItemChanged = true;
        }

        if (_anchorIndex != default && !TryGetItemAt(_anchorIndex, out _))
        {
            _anchorIndex = default;
            anchorIndexChanged = true;
        }

        if (_rangeAnchorIndex != default && !TryGetItemAt(_rangeAnchorIndex, out _))
            _rangeAnchorIndex = default;

        Count -= removeCount;
        RaiseSourceReset(new TreeDataGridItemsResetEventArgs(parentIndex));

        if (selectedIndexChanged)
            RaisePropertyChanged(nameof(SelectedIndex));
        if (selectedItemChanged)
            RaisePropertyChanged(nameof(SelectedItem));
        if (anchorIndexChanged)
            RaisePropertyChanged(nameof(AnchorIndex));
    }

    private void RaiseSelectionChanged(TreeDataGridSelectionChangedEventArgs<TModel> e)
    {
        if (!IsSourceCollectionChanging)
            _viewSelectionChanged?.Invoke(this, EventArgs.Empty);
        else
            _raiseViewSelectionChanged = true;

        SelectionChanged?.Invoke(this, e);
        base.RaiseSelectionChanged(e);
    }

    private bool HasAnySelectionChangedHandlers =>
        SelectionChanged is not null || HasSelectionChangedHandlers || _viewSelectionChanged is not null;

    private bool TryGetItemAt(IndexPath index, out TModel? result)
    {
        IEnumerable? items = _root.ItemsView;
        var count = index.Count;

        for (var i = 0; i < count; ++i)
        {
            if (items is null)
                break;

            if (TryGetElementAt(items, index[i], out var item))
            {
                if (i == count - 1)
                {
                    result = item;
                    return true;
                }

                items = item is null ? null : GetChildren(item);
            }
            else
            {
                break;
            }
        }

        result = default;
        return false;
    }

    private IndexPath GetFirstSelectedIndex(TreeSelectionNode<TModel> node, IndexRanges? except = null)
    {
        if (node.Ranges.Count > 0)
        {
            var count = IndexRange.GetCount(node.Ranges);
            var index = 0;

            while (index < count)
            {
                var result = node.Path.Append(IndexRange.GetAt(node.Ranges, index++));

                if (except?.Contains(result) != true)
                    return result;
            }
        }

        if (node.Children is not null)
        {
            foreach (var child in node.Children)
            {
                if (child is not null)
                {
                    var i = GetFirstSelectedIndex(child, except);

                    if (i != default)
                        return i;
                }
            }
        }

        return default;
    }

    private TreeSelectionNode<TModel>? GetNode(in IndexPath path)
    {
        var depth = path.Count;
        var node = _root;

        for (var i = 0; i < depth; ++i)
        {
            node = node.GetChild(path[i]);

            if (node is null)
                break;
        }

        return node;
    }

    private TreeSelectionNode<TModel>? GetOrCreateNode(in IndexPath path)
    {
        var depth = path.Count;
        var node = _root;

        for (var i = 0; i < depth; ++i)
        {
            node = node.GetOrCreateChild(path[i]);

            if (node is null)
                break;
        }

        return node;
    }

    private static IEnumerable<IndexRange> GetShownRanges(TreeDataGridRows rows, int count)
    {
        if (count == 0)
            yield break;

        if (rows is not FlatTreeDataGridRows<TModel> flat || !flat.IsFiltered)
        {
            yield return new IndexRange(0, count - 1);
            yield break;
        }

        var begin = -1;

        for (var i = 0; i < count; ++i)
        {
            if (flat.IsShown(i))
            {
                if (begin < 0)
                    begin = i;
            }
            else if (begin >= 0)
            {
                yield return new IndexRange(begin, i - 1);
                begin = -1;
            }
        }

        if (begin >= 0)
            yield return new IndexRange(begin, count - 1);
    }

    private void Select(IndexPath index, bool updateRangeAnchorIndex)
    {
        if (index == default || !TryGetItemAt(index, out _) || _owner.IsFilteredOut(index))
            return;

        using var update = BatchUpdate();
        var o = update.Operation;

        if (SingleSelect)
            Clear();

        SelectCore(o, index);
        o.AnchorIndex = index;

        if (updateRangeAnchorIndex)
            o.RangeAnchorIndex = index;
    }

    private void SelectCore(Operation o, IndexPath index)
    {
        o.DeselectedRanges?.Remove(index);

        if (!IsSelected(index))
        {
            o.SelectedRanges ??= new IndexRanges();
            o.SelectedRanges.Add(index);
        }

        if (o.SelectedIndex == default)
            o.SelectedIndex = index;
    }

    private void SelectRowRange(Operation o, int from, int to)
    {
        var rows = _owner.Rows;
        var step = from <= to ? 1 : -1;

        for (var i = from; ; i += step)
        {
            SelectCore(o, rows.RowIndexToModelIndex(i));

            if (i == to)
                break;
        }
    }

    private void CommitOperation(Operation operation)
    {
        var oldAnchorIndex = _anchorIndex;
        var oldRangeAnchorIndex = _rangeAnchorIndex;
        var oldSelectedIndex = _selectedIndex;
        var indexesChanged = false;

        _selectedIndex = operation.SelectedIndex;
        _anchorIndex = operation.AnchorIndex;
        _rangeAnchorIndex = operation.RangeAnchorIndex;

        if (operation.SelectedRanges is not null)
            indexesChanged |= CommitSelect(operation.SelectedRanges) > 0;

        if (operation.DeselectedRanges is not null)
            indexesChanged |= CommitDeselect(operation.DeselectedRanges) > 0;

        Count += (operation.SelectedRanges?.Count ?? 0) - (operation.DeselectedRanges?.Count ?? 0);

        if (HasAnySelectionChangedHandlers &&
            (operation.DeselectedRanges?.Count > 0 || operation.SelectedRanges?.Count > 0))
        {
            var deselectedIndexes = operation.DeselectedRanges;
            var selectedIndexes = operation.SelectedRanges;
            var columnCount = _owner.Columns.Count;
            var e = new TreeDataGridSelectionChangedEventArgs<TModel>(
                selectedIndexes,
                deselectedIndexes,
                TreeSelectionChangedItems<TModel>.Create(this, selectedIndexes),
                TreeSelectionChangedItems<TModel>.Create(this, deselectedIndexes),
                RowCellIndexes.Create(selectedIndexes, columnCount),
                RowCellIndexes.Create(deselectedIndexes, columnCount));
            RaiseSelectionChanged(e);
        }

        _root.PruneEmptyChildren();

        if (oldSelectedIndex != _selectedIndex)
        {
            indexesChanged = true;
            RaisePropertyChanged(nameof(SelectedIndex));
            RaisePropertyChanged(nameof(SelectedItem));
        }

        if (oldAnchorIndex != _anchorIndex)
            RaisePropertyChanged(nameof(AnchorIndex));

        if (oldRangeAnchorIndex != _rangeAnchorIndex)
            RaisePropertyChanged(nameof(RangeAnchorIndex));

        if (indexesChanged)
        {
            RaisePropertyChanged(nameof(SelectedIndexes));
            RaisePropertyChanged(nameof(SelectedItems));
        }

        _operation = null;
    }

    private int CommitSelect(IndexRanges selectedRanges)
    {
        var result = 0;

        foreach (var (parent, ranges) in selectedRanges.Ranges)
        {
            if (GetOrCreateNode(parent) is { } node)
            {
                foreach (var range in ranges)
                    result += node.CommitSelect(range);
            }
        }

        return result;
    }

    private int CommitDeselect(IndexRanges selectedRanges)
    {
        var result = 0;

        foreach (var (parent, ranges) in selectedRanges.Ranges)
        {
            if (GetOrCreateNode(parent) is { } node)
            {
                foreach (var range in ranges)
                    result += node.CommitDeselect(range);
            }
        }

        return result;
    }

    private static bool ShiftIndex(IndexPath parentIndex, int shiftIndex, int shiftDelta, ref IndexPath path)
    {
        if (parentIndex.IsAncestorOf(path) && path[parentIndex.Count] >= shiftIndex)
        {
            var changeDepth = parentIndex.Count;
            var pathIndex = path[changeDepth];

            if (shiftDelta < 0 && pathIndex >= shiftIndex && pathIndex < shiftIndex - shiftDelta)
            {
                // 该项被删除：清除。
                path = default;
                return true;
            }

            if (pathIndex >= shiftIndex)
            {
                // 该项还在，位置平移。
                var indexes = path.ToArray();
                indexes[changeDepth] += shiftDelta;
                path = new IndexPath(indexes);
                return true;
            }
        }

        return false;
    }

    private static bool TryGetElementAt(IEnumerable items, int index, [MaybeNullWhen(false)] out TModel result)
    {
        if (index >= 0)
        {
            if (items is IReadOnlyList<TModel> ro)
            {
                if (index < ro.Count)
                {
                    result = ro[index];
                    return true;
                }
            }
            else if (items is IList list)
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

    public struct BatchUpdateOperation : IDisposable
    {
        private readonly TreeDataGridRowSelectionModel<TModel> _owner;
        private bool _isDisposed;

        public BatchUpdateOperation(TreeDataGridRowSelectionModel<TModel> owner)
        {
            _owner = owner;
            _isDisposed = false;
            owner.BeginBatchUpdate();
        }

        internal Operation Operation => _owner._operation!;

        public void Dispose()
        {
            if (!_isDisposed)
            {
                _owner?.EndBatchUpdate();
                _isDisposed = true;
            }
        }
    }

    internal class Operation
    {
        public Operation(TreeDataGridRowSelectionModel<TModel> owner)
        {
            AnchorIndex = owner.AnchorIndex;
            RangeAnchorIndex = owner.RangeAnchorIndex;
            SelectedIndex = owner.SelectedIndex;
        }

        public int UpdateCount { get; set; }
        public IndexPath AnchorIndex { get; set; }
        public IndexPath RangeAnchorIndex { get; set; }
        public IndexPath SelectedIndex { get; set; }
        public IndexRanges? SelectedRanges { get; set; }
        public IndexRanges? DeselectedRanges { get; set; }
    }
}
