using System.Collections;
using System.Collections.Specialized;
using System.ComponentModel;
using Noqaro.Jewel.Controls.Models;

namespace Noqaro.Jewel.Controls;

public abstract class TreeDataGridRows : IReadOnlyList<ITreeDataGridRowModel>, INotifyCollectionChanged, INotifyPropertyChanged
{
    private protected TreeDataGridRows()
    {
    }

    public abstract int Count { get; }

    public abstract ITreeDataGridRowModel this[int index] { get; }

    public event NotifyCollectionChangedEventHandler? CollectionChanged;

    public event PropertyChangedEventHandler? PropertyChanged;

    internal event EventHandler? FilterChanging;

    internal event EventHandler<RowsFilterChange>? FilterChanged;

    public IEnumerator<ITreeDataGridRowModel> GetEnumerator()
    {
        for (var i = 0; i < Count; ++i)
            yield return this[i];
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    internal abstract int ModelIndexToRowIndex(IndexPath modelIndex);

    internal abstract IndexPath RowIndexToModelIndex(int rowIndex);

    internal virtual bool IsFilteredOut(IndexPath modelIndex) => false;

    internal void RaiseFilterChanged(RowsFilterChange change) => FilterChanged?.Invoke(this, change);

    internal ITreeDataGridCellModel RealizeCell(TreeDataGridColumn column, int rowIndex)
    {
        return column.CreateCell(this[rowIndex]);
    }

    internal static void UnrealizeCell(ITreeDataGridCellModel cell)
    {
        (cell as IDisposable)?.Dispose();
    }

    private protected void OnCollectionChanged(NotifyCollectionChangedEventArgs e)
    {
        CollectionChanged?.Invoke(this, e);

        if (e.Action != NotifyCollectionChangedAction.Move && e.Action != NotifyCollectionChangedAction.Replace)
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Count)));

        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
    }

    private protected void RaiseFilterChanging() => FilterChanging?.Invoke(this, EventArgs.Empty);
}

internal sealed class RowsFilterChange : EventArgs
{
    internal const int MaxRuns = 64;

    private readonly Func<int, int> _map;

    public RowsFilterChange(bool isReset, Func<int, int> map)
    {
        IsReset = isReset;
        _map = map;
    }

    public bool IsReset { get; }

    public int MapRowIndex(int oldRowIndex) => oldRowIndex < 0 ? -1 : _map(oldRowIndex);
}
