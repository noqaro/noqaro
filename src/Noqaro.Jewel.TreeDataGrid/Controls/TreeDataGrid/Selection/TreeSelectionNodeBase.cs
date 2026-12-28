using System.Collections;
using System.Collections.Specialized;
using Noqaro.Jewel.Controls.Utils;

namespace Noqaro.Jewel.Controls.Selection;

internal abstract class TreeSelectionNodeBase<T> : ICollectionChangedListener
{
    private IEnumerable? _source;
    private List<IndexRange>? _ranges;

    protected IEnumerable? Source
    {
        get => _source;
        set
        {
            if (_source != value)
            {
                ItemsView?.RemoveListener(this);
                _source = value;
                ItemsView = value is not null ? TreeDataGridItemsSourceView<T>.GetOrCreate(value) : null;
                ItemsView?.AddListener(this);
            }
        }
    }

    internal TreeDataGridItemsSourceView<T>? ItemsView { get; private set; }

    internal IReadOnlyList<IndexRange> Ranges => _ranges ??= new List<IndexRange>();

    void ICollectionChangedListener.PreChanged(INotifyCollectionChanged sender, NotifyCollectionChangedEventArgs e)
    {
        OnSourceCollectionChangeStarted();
    }

    void ICollectionChangedListener.Changed(INotifyCollectionChanged sender, NotifyCollectionChangedEventArgs e)
    {
        OnSourceCollectionChanged(e);
    }

    void ICollectionChangedListener.PostChanged(INotifyCollectionChanged sender, NotifyCollectionChangedEventArgs e)
    {
        OnSourceCollectionChangeFinished();
    }

    protected virtual void OnSourceCollectionChangeStarted()
    {
    }

    protected abstract void OnSourceCollectionChanged(NotifyCollectionChangedEventArgs e);

    protected virtual void OnSourceCollectionChangeFinished()
    {
    }

    protected abstract void OnSourceReset();

    protected int CommitSelect(int begin, int end)
    {
        _ranges ??= new List<IndexRange>();
        return IndexRange.Add(_ranges, new IndexRange(begin, end));
    }

    protected int CommitDeselect(int begin, int end)
    {
        _ranges ??= new List<IndexRange>();
        return IndexRange.Remove(_ranges, new IndexRange(begin, end));
    }

    protected CollectionChangeState OnItemsAdded(int index, IList items)
    {
        var count = items.Count;
        var shifted = false;

        if (_ranges is not null)
        {
            List<IndexRange>? toAdd = null;

            for (var i = 0; i < Ranges.Count; ++i)
            {
                var range = Ranges[i];

                // 区间在插入位置之后：右移。插入位置的左边一项在区间内时，先把区间拆开。
                if (range.End >= index)
                {
                    var begin = range.Begin;

                    if (range.Contains(index - 1))
                    {
                        range.Split(index - 1, out var before, out _);
                        (toAdd ??= new List<IndexRange>()).Add(before);
                        begin = index;
                    }

                    _ranges[i] = new IndexRange(begin + count, range.End + count);
                    shifted = true;
                }
            }

            if (toAdd is not null)
            {
                foreach (var range in toAdd)
                    IndexRange.Add(_ranges, range);
            }
        }

        return new CollectionChangeState
        {
            ShiftIndex = index,
            ShiftDelta = shifted ? count : 0,
        };
    }

    protected CollectionChangeState OnItemsRemoved(int index, IList items)
    {
        var count = items.Count;
        var removedRange = new IndexRange(index, index + count - 1);
        var shifted = false;
        List<T>? removed = null;

        if (_ranges is not null)
        {
            var deselected = new List<IndexRange>();

            if (IndexRange.Remove(_ranges, removedRange, deselected) > 0)
            {
                removed = new List<T>();

                foreach (var range in deselected)
                {
                    for (var i = range.Begin; i <= range.End; ++i)
                        removed.Add((T)items[i - index]!);
                }
            }

            for (var i = 0; i < Ranges.Count; ++i)
            {
                var existing = Ranges[i];

                if (existing.End > removedRange.Begin)
                {
                    _ranges[i] = new IndexRange(existing.Begin - count, existing.End - count);
                    shifted = true;
                }
            }
        }

        return new CollectionChangeState
        {
            ShiftIndex = index,
            ShiftDelta = shifted ? -count : 0,
            RemovedItems = removed,
        };
    }

    protected bool IsValidCollectionChange(NotifyCollectionChangedEventArgs e)
    {
        if (ItemsView is not null &&
            Ranges.Count > 0 &&
            e.Action == NotifyCollectionChangedAction.Add)
        {
            var lastIndex = Ranges[^1].End;

            if (e.NewStartingIndex <= lastIndex)
                return lastIndex + e.NewItems!.Count < ItemsView.Count;
        }

        return true;
    }

    protected class CollectionChangeState
    {
        public int ShiftIndex { get; set; }
        public int ShiftDelta { get; set; }
        public List<T>? RemovedItems { get; set; }
    }
}
