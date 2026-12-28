using System.Collections.Immutable;
using System.Runtime.InteropServices;

namespace Noqaro.Text;

internal readonly record struct MarkerSummary(
    int TotalAdvance,
    int MaxEndOffset,
    int Count) : IMonoid<MarkerSummary>
{
    public static MarkerSummary Identity => new(0, 0, 0);

    public static MarkerSummary Combine(in MarkerSummary left, in MarkerSummary right)
    {
        if (left.Count == 0)
            return right;
        if (right.Count == 0)
            return left;

        return new MarkerSummary(
            TotalAdvance: left.TotalAdvance + right.TotalAdvance,
            MaxEndOffset: Math.Max(left.MaxEndOffset, left.TotalAdvance + right.MaxEndOffset),
            Count: left.Count + right.Count);
    }
}

internal readonly struct MarkerMaxEndDimension : IDimension<MarkerSummary, ByteOffset>
{
    public static ByteOffset Project(in MarkerSummary summary) => new(summary.MaxEndOffset);
}

internal readonly struct MarkerStartDimension : IDimension<MarkerSummary, ByteOffset>
{
    public static ByteOffset Project(in MarkerSummary summary) => new(summary.TotalAdvance);
}

internal readonly record struct RelativeMarkerNode<TPayload>(
    int DeltaStart,
    int Length,
    TPayload Payload) : ISummarizable<MarkerSummary>, ICoalescable<RelativeMarkerNode<TPayload>>
{
    public MarkerSummary Summary => new(
        TotalAdvance: DeltaStart,
        MaxEndOffset: DeltaStart + Length,
        Count: 1);

    public static bool TryMerge(
        in RelativeMarkerNode<TPayload> left,
        in RelativeMarkerNode<TPayload> right,
        out RelativeMarkerNode<TPayload> merged)
    {
        _ = left;
        _ = right;
        merged = default;
        return false;
    }
}

public readonly record struct MarkerEntry<TPayload>(
    Interval<ByteOffset> Span,
    TPayload Payload);

/// <summary>
/// Immutable interval/point marker collection supporting range queries and <see cref="ChangeSet"/> remapping.
/// </summary>
public sealed class MarkerTree<TPayload>
{
    public static MarkerTree<TPayload> EmptyIntervals { get; } =
        new(SumTree<RelativeMarkerNode<TPayload>, MarkerSummary>.Empty, dropEmpty: true);

    public static MarkerTree<TPayload> EmptyPoints { get; } =
        new(SumTree<RelativeMarkerNode<TPayload>, MarkerSummary>.Empty, dropEmpty: false);

    private readonly SumTree<RelativeMarkerNode<TPayload>, MarkerSummary> _tree;
    private readonly bool _dropEmpty;

    private MarkerTree(SumTree<RelativeMarkerNode<TPayload>, MarkerSummary> tree, bool dropEmpty)
    {
        _tree = tree;
        _dropEmpty = dropEmpty;
    }

    public int Count => _tree.Summary.Count;
    public bool IsEmpty => _tree.IsEmpty;
    public bool DropsEmpty => _dropEmpty;
    public bool HasSameRoot(MarkerTree<TPayload> other) => _dropEmpty == other._dropEmpty && _tree.HasSameRoot(other._tree);

    public static MarkerTree<TPayload> BuildIntervals(ReadOnlySpan<MarkerEntry<TPayload>> items) =>
        Build(items, dropEmpty: true);

    public static MarkerTree<TPayload> BuildWithPoints(ReadOnlySpan<MarkerEntry<TPayload>> items) =>
        Build(items, dropEmpty: false);

    public static MarkerTree<TPayload> Build(
        ReadOnlySpan<MarkerEntry<TPayload>> items,
        bool dropEmpty)
    {
        MarkerTree<TPayload> empty = dropEmpty ? EmptyIntervals : EmptyPoints;
        if (items.IsEmpty)
            return empty;

        var sorted = new MarkerEntry<TPayload>[items.Length];
        items.CopyTo(sorted);
        Array.Sort(sorted, static (a, b) =>
        {
            int cmp = a.Span.Start.CompareTo(b.Span.Start);
            return cmp != 0 ? cmp : a.Span.End.CompareTo(b.Span.End);
        });

        var nodes = new List<RelativeMarkerNode<TPayload>>(sorted.Length);
        int prevStart = 0;

        for (int i = 0; i < sorted.Length; i++)
        {
            var (span, payload) = sorted[i];
            if (dropEmpty && span.IsEmpty)
                continue;

            int deltaStart = span.Start.Value - prevStart;
            int length = span.End - span.Start;
            nodes.Add(new RelativeMarkerNode<TPayload>(deltaStart, length, payload));
            prevStart = span.Start.Value;
        }

        if (nodes.Count == 0)
            return empty;

        return new MarkerTree<TPayload>(
            SumTree<RelativeMarkerNode<TPayload>, MarkerSummary>.FromItems(CollectionsMarshal.AsSpan(nodes)),
            dropEmpty);
    }

    public OverlappingEnumerator QueryOverlapping(Interval<ByteOffset> queryWindow) =>
        new(_tree, queryWindow);

    public OverlappingEnumerator QueryPoint(ByteOffset offset) =>
        new(_tree, new Interval<ByteOffset>(offset, offset + 1));

    public MarkerTree<TPayload> Map(
        ChangeSet delta,
        Rope nextText,
        Func<TPayload, Affinity>? pointAffinity = null)
    {
        if (_tree.IsEmpty || delta.IsIdentity)
            return this;

        ByteOffset firstEditStart = delta.Splices[0].SourceStart;
        Splice lastSplice = delta.Splices[^1];
        ByteOffset lastEditEnd = lastSplice.SourceEnd;
        int totalByteDelta = delta.TargetLength - delta.SourceLength;

        var (leftTree, fromFirstEdit) = _tree.Split<MarkerMaxEndDimension, ByteOffset>(
            firstEditStart,
            Affinity.Backward,
            static (item, _) => ItemSplit<RelativeMarkerNode<TPayload>>.RightOnly(item));

        if (fromFirstEdit.IsEmpty)
            return this;

        int leftLastStart = leftTree.Summary.TotalAdvance;
        ByteOffset relativeCutoffAfterEdits = new(Math.Max(0, lastEditEnd.Value - leftLastStart));

        var (middleTree, rightTree) = fromFirstEdit.Split<MarkerStartDimension, ByteOffset>(
            relativeCutoffAfterEdits,
            Affinity.Forward,
            static (item, _) => ItemSplit<RelativeMarkerNode<TPayload>>.RightOnly(item));

        var mappedMiddle = new List<MarkerEntry<TPayload>>();
        int cursorStart = leftLastStart;
        foreach (RelativeMarkerNode<TPayload> node in middleTree)
        {
            cursorStart += node.DeltaStart;
            var oldSpan = new Interval<ByteOffset>(new ByteOffset(cursorStart), new ByteOffset(cursorStart + node.Length));
            Interval<ByteOffset> rawMapped = oldSpan.IsEmpty && pointAffinity is not null
                ? Interval<ByteOffset>.EmptyAt(delta.MapOffset(oldSpan.Start, pointAffinity(node.Payload)))
                : delta.MapInterval(oldSpan);
            Interval<ByteOffset> mapped = ClampInterval(rawMapped, nextText);
            if (!_dropEmpty || !mapped.IsEmpty)
                mappedMiddle.Add(new MarkerEntry<TPayload>(mapped, node.Payload));
        }

        int originalMiddleEndStart = leftLastStart + middleTree.Summary.TotalAdvance;

        mappedMiddle.Sort(static (a, b) =>
        {
            int cmp = a.Span.Start.CompareTo(b.Span.Start);
            return cmp != 0 ? cmp : a.Span.End.CompareTo(b.Span.End);
        });

        SumTree<RelativeMarkerNode<TPayload>, MarkerSummary> combinedPrefix = leftTree;
        int currentLastStart = leftLastStart;

        if (mappedMiddle.Count > 0)
        {
            var midNodes = new RelativeMarkerNode<TPayload>[mappedMiddle.Count];
            for (int i = 0; i < mappedMiddle.Count; i++)
            {
                var (sp, payload) = mappedMiddle[i];
                midNodes[i] = new RelativeMarkerNode<TPayload>(
                    DeltaStart: sp.Start.Value - currentLastStart,
                    Length: sp.End - sp.Start,
                    Payload: payload);
                currentLastStart = sp.Start.Value;
            }

            combinedPrefix = SumTree<RelativeMarkerNode<TPayload>, MarkerSummary>.Concat(
                combinedPrefix,
                SumTree<RelativeMarkerNode<TPayload>, MarkerSummary>.FromItems(midNodes));
        }

        if (rightTree.IsEmpty)
            return new MarkerTree<TPayload>(combinedPrefix, _dropEmpty);

        var (firstRightSingle, rightRest) = PopFirst(rightTree);
        int oldFirstRightAbsStart = originalMiddleEndStart + firstRightSingle.DeltaStart;
        int newFirstRightAbsStart = Math.Max(currentLastStart, oldFirstRightAbsStart + totalByteDelta);
        var adjustedFirstRight = firstRightSingle with
        {
            DeltaStart = newFirstRightAbsStart - currentLastStart
        };

        var mergedAll = SumTree<RelativeMarkerNode<TPayload>, MarkerSummary>.Concat(
            SumTree<RelativeMarkerNode<TPayload>, MarkerSummary>.Concat(
                combinedPrefix,
                SumTree<RelativeMarkerNode<TPayload>, MarkerSummary>.FromItem(adjustedFirstRight)),
            rightRest);

        return new MarkerTree<TPayload>(mergedAll, _dropEmpty);
    }

    public ImmutableArray<MarkerEntry<TPayload>> ToImmutableArray()
    {
        if (_tree.IsEmpty)
            return [];

        var builder = ImmutableArray.CreateBuilder<MarkerEntry<TPayload>>(_tree.Summary.Count);
        int absStart = 0;
        foreach (RelativeMarkerNode<TPayload> node in _tree)
        {
            absStart += node.DeltaStart;
            builder.Add(new MarkerEntry<TPayload>(
                new Interval<ByteOffset>(new ByteOffset(absStart), new ByteOffset(absStart + node.Length)),
                node.Payload));
        }

        return builder.MoveToImmutable();
    }

    public bool SequenceEqual(MarkerTree<TPayload> other, IEqualityComparer<TPayload>? comparer = null)
    {
        if (ReferenceEquals(this, other) || HasSameRoot(other))
            return true;
        if (Count != other.Count || _dropEmpty != other._dropEmpty)
            return false;

        comparer ??= EqualityComparer<TPayload>.Default;
        var e1 = _tree.GetEnumerator();
        var e2 = other._tree.GetEnumerator();
        while (e1.MoveNext() && e2.MoveNext())
        {
            RelativeMarkerNode<TPayload> a = e1.Current;
            RelativeMarkerNode<TPayload> b = e2.Current;
            if (a.DeltaStart != b.DeltaStart || a.Length != b.Length || !comparer.Equals(a.Payload, b.Payload))
                return false;
        }

        return true;
    }

    private static (RelativeMarkerNode<TPayload> First, SumTree<RelativeMarkerNode<TPayload>, MarkerSummary> Tail) PopFirst(
        SumTree<RelativeMarkerNode<TPayload>, MarkerSummary> tree)
    {
        RelativeMarkerNode<TPayload> captured = default;
        bool popped = false;

        var (_, rest) = tree.Split<MarkerCountDimension, MarkerCount>(
            new MarkerCount(1),
            Affinity.Backward,
            (item, _) =>
            {
                if (!popped)
                {
                    captured = item;
                    popped = true;
                    return ItemSplit<RelativeMarkerNode<TPayload>>.LeftOnly(item);
                }

                return ItemSplit<RelativeMarkerNode<TPayload>>.RightOnly(item);
            });

        return (captured, rest);
    }

    private static Interval<ByteOffset> ClampInterval(Interval<ByteOffset> span, Rope text)
    {
        ByteOffset s = text.SnapToScalarBoundary(span.Start, Affinity.Backward);
        ByteOffset e = text.SnapToScalarBoundary(span.End, Affinity.Backward);
        return s <= e ? new Interval<ByteOffset>(s, e) : Interval<ByteOffset>.EmptyAt(s);
    }

    private readonly record struct MarkerCount(int Value) : IMonoid<MarkerCount>, IComparable<MarkerCount>
    {
        public static MarkerCount Identity => new(0);
        public static MarkerCount Combine(in MarkerCount left, in MarkerCount right) => new(left.Value + right.Value);
        public int CompareTo(MarkerCount other) => Value.CompareTo(other.Value);
    }

    private readonly struct MarkerCountDimension : IDimension<MarkerSummary, MarkerCount>
    {
        public static MarkerCount Project(in MarkerSummary summary) => new(summary.Count);
    }

    public struct OverlappingEnumerator
    {
        private SumTree<RelativeMarkerNode<TPayload>, MarkerSummary>.PositionedEnumerator _inner;
        private readonly Interval<ByteOffset> _window;
        private MarkerEntry<TPayload> _current;

        internal OverlappingEnumerator(
            SumTree<RelativeMarkerNode<TPayload>, MarkerSummary> tree,
            Interval<ByteOffset> window)
        {
            _window = window;
            _current = default;
            _inner = tree.EnumerateFrom<MarkerMaxEndDimension, ByteOffset>(window.Start, Affinity.Backward);
        }

        public readonly MarkerEntry<TPayload> Current => _current;
        public readonly OverlappingEnumerator GetEnumerator() => this;

        public bool MoveNext()
        {
            while (_inner.MoveNext())
            {
                var (prefix, node) = _inner.Current;
                int absStart = prefix.TotalAdvance + node.DeltaStart;
                if (absStart > _window.End.Value)
                    return false;

                int absEnd = absStart + node.Length;
                if (node.Length == 0)
                {
                    if (absStart >= _window.Start.Value && absStart <= _window.End.Value)
                    {
                        var pt = new ByteOffset(absStart);
                        _current = new MarkerEntry<TPayload>(new Interval<ByteOffset>(pt, pt), node.Payload);
                        return true;
                    }
                    continue;
                }

                if (absEnd <= _window.Start.Value || absStart >= _window.End.Value)
                {
                    if (absStart >= _window.End.Value && !_window.IsEmpty)
                        return false;
                    continue;
                }

                _current = new MarkerEntry<TPayload>(
                    new Interval<ByteOffset>(new ByteOffset(absStart), new ByteOffset(absEnd)),
                    node.Payload);
                return true;
            }

            return false;
        }
    }
}
