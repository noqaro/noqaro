using System.Collections;

namespace Noqaro.Jewel.Controls.Selection;

internal class IndexRanges : IReadOnlyList<IndexPath>
{
    private readonly SortedList<IndexPath, List<IndexRange>> _ranges = new();

    public IndexPath this[int index]
    {
        get
        {
            foreach (var r in _ranges)
            {
                var parent = r.Key;
                var ranges = r.Value;
                var count = IndexRange.GetCount(ranges);

                if (index < count)
                    return parent.Append(IndexRange.GetAt(ranges, index));

                index -= count;
            }

            throw new IndexOutOfRangeException();
        }
    }

    public int Count { get; private set; }

    public IDictionary<IndexPath, List<IndexRange>> Ranges => _ranges;

    public void Add(in IndexPath index)
    {
        var parent = index[..^1];

        if (!_ranges.TryGetValue(parent, out var ranges))
        {
            ranges = new List<IndexRange>();
            _ranges.Add(parent, ranges);
        }

        Count += IndexRange.Add(ranges, new IndexRange(index[^1]));
    }

    public void Add(in IndexPath parent, in IndexRange range)
    {
        if (!_ranges.TryGetValue(parent, out var ranges))
        {
            ranges = new List<IndexRange>();
            _ranges.Add(parent, ranges);
        }

        Count += IndexRange.Add(ranges, range);
    }

    public bool Remove(in IndexPath index)
    {
        var parent = index[..^1];

        if (_ranges.TryGetValue(parent, out var ranges) &&
            IndexRange.Remove(ranges, new IndexRange(index[^1])) > 0)
        {
            --Count;
            return true;
        }

        return false;
    }

    public bool Remove(in IndexPath parent, IndexRange range)
    {
        if (_ranges.TryGetValue(parent, out var existing))
        {
            var removed = IndexRange.Remove(existing, range);
            Count -= removed;
            return removed > 0;
        }

        return false;
    }

    public bool Contains(in IndexPath index)
    {
        var parent = index[..^1];
        return _ranges.TryGetValue(parent, out var ranges) && IndexRange.Contains(ranges, index[^1]);
    }

    public IEnumerator<IndexPath> GetEnumerator()
    {
        foreach (var r in _ranges)
        {
            var parent = r.Key;
            var ranges = r.Value;
            var count = IndexRange.GetCount(ranges);

            for (var i = 0; i < count; ++i)
                yield return parent.Append(IndexRange.GetAt(ranges, i));
        }
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
