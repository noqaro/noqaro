using System.Collections;

namespace Noqaro.Jewel.Controls.Selection;

internal class TreeSelectedIndexes<T> : IReadOnlyList<IndexPath>
{
    private readonly TreeDataGridRowSelectionModel<T> _owner;

    public TreeSelectedIndexes(TreeDataGridRowSelectionModel<T> owner) => _owner = owner;

    public int Count => _owner.Count;

    public IndexPath this[int index]
    {
        get
        {
            if (index < 0 || index >= Count)
                throw new IndexOutOfRangeException("The index was out of range.");

            if (_owner.SingleSelect)
                return _owner.SelectedIndex;

            var next = 0;
            TryGetElementAt(_owner.Root, index, ref next, out var result);
            return result;
        }
    }

    public IEnumerator<IndexPath> GetEnumerator()
    {
        if (_owner.SingleSelect)
        {
            if (_owner.SelectedIndex.Count != 0)
                yield return _owner.SelectedIndex;
        }
        else
        {
            foreach (var i in EnumerateNode(_owner.Root))
                yield return i;
        }
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    private static IEnumerable<IndexPath> EnumerateNode(TreeSelectionNode<T> node)
    {
        foreach (var range in node.Ranges)
        {
            for (var i = range.Begin; i <= range.End; ++i)
                yield return node.Path.Append(i);
        }

        if (node.Children is not null)
        {
            foreach (var child in node.Children)
            {
                if (child is not null)
                {
                    foreach (var i in EnumerateNode(child))
                        yield return i;
                }
            }
        }
    }

    private static bool TryGetElementAt(TreeSelectionNode<T> node, int target, ref int next, out IndexPath result)
    {
        var nodeCount = IndexRange.GetCount(node.Ranges);

        if (target < next + nodeCount)
        {
            result = node.Path.Append(IndexRange.GetAt(node.Ranges, target - next));
            return true;
        }

        next += nodeCount;

        if (node.Children is not null)
        {
            foreach (var child in node.Children)
            {
                if (child is not null && TryGetElementAt(child, target, ref next, out result))
                    return true;
            }
        }

        result = default;
        return false;
    }
}

internal class TreeSelectedItemsBase<T> : IReadOnlyList<T?>
{
    private readonly TreeDataGridRowSelectionModel<T> _owner;

    public TreeSelectedItemsBase(TreeDataGridRowSelectionModel<T> owner) => _owner = owner;

    public int Count => _owner.Count;

    public T? this[int index]
    {
        get
        {
            if (index < 0 || index >= Count)
                throw new IndexOutOfRangeException("The index was out of range.");

            if (_owner.SingleSelect)
                return _owner.SelectedItem;

            var next = 0;
            TryGetElementAt(_owner.Root, index, ref next, out var result);
            return result;
        }
    }

    public IEnumerator<T?> GetEnumerator()
    {
        if (_owner.SingleSelect)
        {
            if (_owner.SelectedIndex.Count > 0)
                yield return _owner.SelectedItem;
        }
        else
        {
            foreach (var i in EnumerateNode(_owner.Root))
                yield return i;
        }
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    private static IEnumerable<T?> EnumerateNode(TreeSelectionNode<T> node)
    {
        foreach (var range in node.Ranges)
        {
            for (var i = range.Begin; i <= range.End; ++i)
            {
                if (node.ItemsView is not null)
                    yield return node.ItemsView[i];
            }
        }

        if (node.Children is not null)
        {
            foreach (var child in node.Children)
            {
                if (child is not null)
                {
                    foreach (var i in EnumerateNode(child))
                        yield return i;
                }
            }
        }
    }

    private static bool TryGetElementAt(TreeSelectionNode<T> node, int target, ref int next, out T? result)
    {
        var nodeCount = IndexRange.GetCount(node.Ranges);

        if (target < next + nodeCount)
        {
            result = node.ItemsView![IndexRange.GetAt(node.Ranges, target - next)];
            return true;
        }

        next += nodeCount;

        if (node.Children is not null)
        {
            foreach (var child in node.Children)
            {
                if (child is not null && TryGetElementAt(child, target, ref next, out result))
                    return true;
            }
        }

        result = default;
        return false;
    }
}

internal class TreeSelectedItems<T> : TreeSelectedItemsBase<T>, IReadOnlyList<object?>
{
    public TreeSelectedItems(TreeDataGridRowSelectionModel<T> owner) : base(owner) { }

    object? IReadOnlyList<object?>.this[int index] => this[index];

    IEnumerator<object?> IEnumerable<object?>.GetEnumerator()
    {
        foreach (var i in this)
            yield return i;
    }
}

internal class TreeSelectionChangedItems<T> : IReadOnlyList<T?>
{
    private readonly TreeDataGridRowSelectionModel<T> _owner;
    private readonly IndexRanges _ranges;
    private readonly int _sourceVersion;

    private TreeSelectionChangedItems(TreeDataGridRowSelectionModel<T> owner, IndexRanges ranges)
    {
        _owner = owner;
        _ranges = ranges;
        _sourceVersion = owner.SourceVersion;
    }

    public T? this[int index]
    {
        get
        {
            CheckVersion();
            return _owner.GetSelectedItemAt(_ranges[index]);
        }
    }

    public int Count => _ranges.Count;

    public IEnumerator<T?> GetEnumerator()
    {
        CheckVersion();

        foreach (var index in _ranges)
            yield return _owner.GetSelectedItemAt(index);
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    public static TreeSelectionChangedItems<T>? Create(TreeDataGridRowSelectionModel<T> owner, IndexRanges? ranges)
    {
        return ranges is not null ? new TreeSelectionChangedItems<T>(owner, ranges) : null;
    }

    private void CheckVersion()
    {
        if (_owner.SourceVersion != _sourceVersion)
        {
            throw new InvalidOperationException(
                "The data source has been modified since the selection changed; use the index lists instead of the items.");
        }
    }
}

internal sealed class RowCellIndexes : IReadOnlyList<CellIndex>
{
    private readonly IReadOnlyList<IndexPath> _rows;
    private readonly int _columnCount;

    private RowCellIndexes(IReadOnlyList<IndexPath> rows, int columnCount)
    {
        _rows = rows;
        _columnCount = columnCount;
    }

    public CellIndex this[int index]
    {
        get
        {
            if (index < 0 || index >= Count)
                throw new IndexOutOfRangeException("The index was out of range.");

            return new CellIndex(index % _columnCount, _rows[index / _columnCount]);
        }
    }

    public int Count => _rows.Count * _columnCount;

    public IEnumerator<CellIndex> GetEnumerator()
    {
        foreach (var row in _rows)
        {
            for (var c = 0; c < _columnCount; ++c)
                yield return new CellIndex(c, row);
        }
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    public static IReadOnlyList<CellIndex>? Create(IReadOnlyList<IndexPath>? rows, int columnCount)
    {
        return rows is null || columnCount == 0 ? null : new RowCellIndexes(rows, columnCount);
    }
}
