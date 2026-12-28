using System.Collections;

namespace Noqaro.Jewel.Controls.Selection;

public class TreeDataGridSelectionChangedEventArgs : EventArgs
{
    private readonly IReadOnlyList<object?> _selectedItems;
    private readonly IReadOnlyList<object?> _deselectedItems;

    protected TreeDataGridSelectionChangedEventArgs(
        IReadOnlyList<IndexPath>? selectedIndexes,
        IReadOnlyList<IndexPath>? deselectedIndexes,
        IReadOnlyList<object?>? selectedItems,
        IReadOnlyList<object?>? deselectedItems,
        IReadOnlyList<CellIndex>? selectedCellIndexes,
        IReadOnlyList<CellIndex>? deselectedCellIndexes)
    {
        SelectedIndexes = selectedIndexes ?? Array.Empty<IndexPath>();
        DeselectedIndexes = deselectedIndexes ?? Array.Empty<IndexPath>();
        _selectedItems = selectedItems ?? Array.Empty<object?>();
        _deselectedItems = deselectedItems ?? Array.Empty<object?>();
        SelectedCellIndexes = selectedCellIndexes ?? Array.Empty<CellIndex>();
        DeselectedCellIndexes = deselectedCellIndexes ?? Array.Empty<CellIndex>();
    }

    public IReadOnlyList<IndexPath> SelectedIndexes { get; }

    public IReadOnlyList<IndexPath> DeselectedIndexes { get; }

    public IReadOnlyList<object?> SelectedItems => _selectedItems;

    public IReadOnlyList<object?> DeselectedItems => _deselectedItems;

    public IReadOnlyList<CellIndex> SelectedCellIndexes { get; }

    public IReadOnlyList<CellIndex> DeselectedCellIndexes { get; }
}

public class TreeDataGridSelectionChangedEventArgs<T> : TreeDataGridSelectionChangedEventArgs
{
    public TreeDataGridSelectionChangedEventArgs(
        IReadOnlyList<IndexPath>? selectedIndexes = null,
        IReadOnlyList<IndexPath>? deselectedIndexes = null,
        IReadOnlyList<T?>? selectedItems = null,
        IReadOnlyList<T?>? deselectedItems = null,
        IReadOnlyList<CellIndex>? selectedCellIndexes = null,
        IReadOnlyList<CellIndex>? deselectedCellIndexes = null)
        : base(
            selectedIndexes,
            deselectedIndexes,
            Untyped.Wrap(selectedItems),
            Untyped.Wrap(deselectedItems),
            selectedCellIndexes,
            deselectedCellIndexes)
    {
        SelectedItems = selectedItems ?? Array.Empty<T?>();
        DeselectedItems = deselectedItems ?? Array.Empty<T?>();
    }

    public new IReadOnlyList<T?> SelectedItems { get; }

    public new IReadOnlyList<T?> DeselectedItems { get; }

    private sealed class Untyped : IReadOnlyList<object?>
    {
        private readonly IReadOnlyList<T?> _source;

        private Untyped(IReadOnlyList<T?> source) => _source = source;

        public object? this[int index] => _source[index];

        public int Count => _source.Count;

        public IEnumerator<object?> GetEnumerator()
        {
            foreach (var i in _source)
                yield return i;
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        public static IReadOnlyList<object?>? Wrap(IReadOnlyList<T?>? source)
        {
            return source switch
            {
                null => null,
                IReadOnlyList<object?> o => o,
                _ => new Untyped(source),
            };
        }
    }
}
