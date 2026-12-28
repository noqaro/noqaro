using System.Collections;
using System.Collections.Specialized;

namespace Noqaro.Jewel.Controls.Selection;

internal class TreeSelectionNode<T> : TreeSelectionNodeBase<T>
{
    private readonly TreeDataGridRowSelectionModel<T> _owner;
    private List<TreeSelectionNode<T>?>? _children;

    public TreeSelectionNode(TreeDataGridRowSelectionModel<T> owner)
    {
        _owner = owner;
    }

    public TreeSelectionNode(TreeDataGridRowSelectionModel<T> owner, TreeSelectionNode<T> parent, int index)
        : this(owner)
    {
        Path = parent.Path.Append(index);

        if (parent.ItemsView is not null)
            Source = _owner.GetChildren(parent.ItemsView[index]);
    }

    public IndexPath Path { get; private set; }

    public new IEnumerable? Source
    {
        get => base.Source;
        set => base.Source = value;
    }

    public bool HasChildren
    {
        get
        {
            if (_children is null)
                return false;

            foreach (var child in _children)
            {
                if (child is not null)
                    return true;
            }

            return false;
        }
    }

    public IReadOnlyList<TreeSelectionNode<T>?>? Children => _children;

    public void Clear(TreeDataGridRowSelectionModel<T>.Operation operation)
    {
        if (Ranges.Count > 0)
        {
            operation.DeselectedRanges ??= new IndexRanges();

            foreach (var range in Ranges)
                operation.DeselectedRanges.Add(Path, range);
        }

        if (_children is not null)
        {
            foreach (var child in _children)
                child?.Clear(operation);
        }
    }

    public int CommitSelect(IndexRange range) => CommitSelect(range.Begin, range.End);

    public int CommitDeselect(IndexRange range) => CommitDeselect(range.Begin, range.End);

    public TreeSelectionNode<T>? GetChild(int index) => index < _children?.Count ? _children[index] : null;

    public void ResetSource(IEnumerable? source)
    {
        _owner.OnNodeCollectionChangeStarted();

        try
        {
            OnSourceReset();
            Source = source;
        }
        finally
        {
            _owner.OnNodeCollectionChangeFinished();
        }
    }

    public TreeSelectionNode<T>? GetOrCreateChild(int index)
    {
        if (GetChild(index) is { } result)
            return result;

        var childCount = ItemsView is not null ? ItemsView.Count : Math.Max(_children?.Count ?? 0, index);

        if (index < childCount)
        {
            _children ??= new List<TreeSelectionNode<T>?>();
            Resize(_children, childCount);
            return _children[index] ??= new TreeSelectionNode<T>(_owner, this, index);
        }

        return null;
    }

    public void PruneEmptyChildren()
    {
        if (_children is null)
            return;

        for (var i = 0; i < _children.Count; ++i)
        {
            if (_children[i] is { } node)
            {
                node.PruneEmptyChildren();

                if (node.Ranges.Count == 0 && !node.HasChildren)
                {
                    node.Source = null;
                    _children[i] = null;
                }
            }
        }
    }

    protected override void OnSourceCollectionChangeStarted()
    {
        _owner.OnNodeCollectionChangeStarted();
    }

    protected override void OnSourceCollectionChanged(NotifyCollectionChangedEventArgs e)
    {
        if (!IsValidCollectionChange(e))
            return;

        var shiftStartIndex = 0;
        var shiftEndIndex = -1;
        var shiftDelta = 0;
        var indexesChanged = false;
        List<T>? removed = null;

        switch (e.Action)
        {
            case NotifyCollectionChangedAction.Add:
                shiftStartIndex = e.NewStartingIndex;
                shiftDelta = e.NewItems!.Count;
                indexesChanged = OnItemsAdded(shiftStartIndex, e.NewItems).ShiftDelta > 0;
                break;
            case NotifyCollectionChangedAction.Remove:
                shiftStartIndex = e.OldStartingIndex;
                shiftDelta = -e.OldItems!.Count;
                var change = OnItemsRemoved(shiftStartIndex, e.OldItems);
                indexesChanged = change.ShiftDelta != 0;
                removed = change.RemovedItems;
                break;
            case NotifyCollectionChangedAction.Replace:
                if (e.OldStartingIndex < 0)
                    goto case NotifyCollectionChangedAction.Reset;
                var removeChange = OnItemsRemoved(e.OldStartingIndex, e.OldItems!);
                var addChange = OnItemsAdded(e.NewStartingIndex, e.NewItems!);
                shiftStartIndex = removeChange.ShiftIndex;
                shiftDelta = removeChange.ShiftDelta + addChange.ShiftDelta;
                indexesChanged = shiftDelta != 0;
                removed = removeChange.RemovedItems;
                break;
            case NotifyCollectionChangedAction.Move:
                if (e.OldStartingIndex < 0)
                    goto case NotifyCollectionChangedAction.Reset;
                shiftStartIndex = Math.Min(e.OldStartingIndex, e.NewStartingIndex);
                shiftEndIndex = Math.Max(e.OldStartingIndex, e.NewStartingIndex);
                shiftDelta = e.OldStartingIndex < e.NewStartingIndex ? -e.OldItems!.Count : e.OldItems!.Count;
                var moveRemoveChange = OnItemsRemoved(e.OldStartingIndex, e.OldItems!);
                OnItemsAdded(e.NewStartingIndex, e.NewItems!);
                indexesChanged = shiftDelta != 0;
                removed = moveRemoveChange.RemovedItems;
                break;
            case NotifyCollectionChangedAction.Reset:
                OnSourceReset();
                break;
            default:
                throw new NotSupportedException($"Collection {e.Action} not supported.");
        }

        // 调整子节点的路径。
        if (_children?.Count > 0 && shiftDelta != 0)
        {
            for (var i = shiftStartIndex; i < _children.Count; ++i)
            {
                var child = _children[i];

                if (shiftDelta < 1 && i >= shiftStartIndex && i < shiftStartIndex - shiftDelta)
                {
                    child?.AncestorRemoved(ref removed);
                }
                else
                {
                    child?.AncestorIndexChanged(Path, shiftStartIndex, shiftDelta);
                    indexesChanged = true;
                }
            }

            if (shiftDelta > 0)
                _children.InsertRange(shiftStartIndex, Enumerable.Repeat<TreeSelectionNode<T>?>(null, shiftDelta));
            else
                _children.RemoveRange(shiftStartIndex, Math.Min(-shiftDelta, _children.Count - shiftStartIndex));
        }

        if (shiftDelta != 0 || removed?.Count > 0)
        {
            if (shiftEndIndex == -1)
                shiftEndIndex = ItemsView?.Count ?? 0;

            _owner.OnNodeCollectionChanged(Path, shiftStartIndex, shiftEndIndex, shiftDelta, indexesChanged, removed);
        }
    }

    protected override void OnSourceCollectionChangeFinished()
    {
        _owner.OnNodeCollectionChangeFinished();
    }

    protected override void OnSourceReset()
    {
        var removed = CommitDeselect(new IndexRange(0, int.MaxValue));

        if (_children is not null)
        {
            foreach (var child in _children)
                child?.AncestorReset(ref removed);

            _children = null;
        }

        _owner.OnNodeCollectionReset(Path, removed);
    }

    private void AncestorIndexChanged(IndexPath parentIndex, int shiftIndex, int shiftDelta)
    {
        var path = Path;

        if (ShiftIndex(parentIndex, shiftIndex, shiftDelta, ref path))
            Path = path;

        if (_children is not null)
        {
            foreach (var child in _children)
                child?.AncestorIndexChanged(parentIndex, shiftIndex, shiftDelta);
        }
    }

    private void AncestorRemoved(ref List<T>? removed)
    {
        if (Ranges.Count > 0)
        {
            removed ??= new List<T>();

            foreach (var range in Ranges)
            {
                for (var i = range.Begin; i <= range.End; i++)
                    removed.Add(ItemsView![i]);
            }
        }

        if (_children is not null)
        {
            foreach (var child in _children)
                child?.AncestorRemoved(ref removed);
        }

        Source = null;
    }

    private void AncestorReset(ref int removedCount)
    {
        if (Ranges.Count > 0)
            removedCount += CommitDeselect(0, int.MaxValue);

        if (_children is not null)
        {
            foreach (var child in _children)
                child?.AncestorReset(ref removedCount);
        }

        Source = null;
    }

    private static void Resize(List<TreeSelectionNode<T>?> list, int count)
    {
        var current = list.Count;

        if (count < current)
            list.RemoveRange(count, current - count);
        else if (count > current)
            list.AddRange(Enumerable.Repeat<TreeSelectionNode<T>?>(null, count - current));
    }

    private static bool ShiftIndex(IndexPath parentIndex, int shiftIndex, int shiftDelta, ref IndexPath path)
    {
        if (path[parentIndex.Count] >= shiftIndex)
        {
            var indexes = path.ToArray();
            indexes[parentIndex.Count] += shiftDelta;
            path = new IndexPath(indexes);
            return true;
        }

        return false;
    }
}
