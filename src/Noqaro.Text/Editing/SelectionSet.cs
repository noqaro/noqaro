using System.Collections.Immutable;
using Generator.Equals;

namespace Noqaro.Text;

/// <summary>
/// Directed selection or caret.
/// </summary>
public readonly record struct SelectionRange(
    ByteOffset Anchor,
    ByteOffset Head,
    int GoalColumn = SelectionRange.NoGoalColumn,
    Affinity HeadAffinity = Affinity.Forward)
{
    public const int NoGoalColumn = -1;

    public bool IsCaret => Anchor == Head;
    public bool IsReversed => Head < Anchor;
    public bool HasGoalColumn => GoalColumn >= 0;
    public ByteOffset Start => Anchor <= Head ? Anchor : Head;
    public ByteOffset End => Anchor >= Head ? Anchor : Head;
    public Interval<ByteOffset> Span => new(Start, End);

    public static SelectionRange Caret(
        ByteOffset offset,
        int goalColumn = NoGoalColumn,
        Affinity headAffinity = Affinity.Forward) =>
        new(offset, offset, goalColumn, headAffinity);

    public SelectionRange Collapse(StepDirection direction) =>
        direction == StepDirection.Backward
            ? Caret(Start)
            : Caret(End);
}

public readonly record struct AnchoredInterval(Anchor Start, Anchor End)
{
    public static AnchoredInterval Capture(
        CollaborativeBuffer buffer,
        Interval<ByteOffset> span,
        Affinity startAffinity = Affinity.Forward,
        Affinity endAffinity = Affinity.Backward)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        ByteOffset clampedStart = buffer.Text.SnapToScalarBoundary(span.Start, Affinity.Backward);
        ByteOffset clampedEnd = buffer.Text.SnapToScalarBoundary(span.End, Affinity.Backward);
        if (clampedEnd < clampedStart)
            clampedEnd = clampedStart;

        return new AnchoredInterval(
            buffer.CreateAnchor(clampedStart, startAffinity),
            buffer.CreateAnchor(clampedEnd, endAffinity));
    }

    public Interval<ByteOffset> Resolve(CollaborativeBuffer buffer)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        ByteOffset s = buffer.ResolveAnchor(Start);
        ByteOffset e = buffer.ResolveAnchor(End);
        return s <= e ? new Interval<ByteOffset>(s, e) : Interval<ByteOffset>.EmptyAt(s);
    }
}

public readonly record struct AnchoredSelection(
    Anchor Anchor,
    Anchor Head,
    int GoalColumn = SelectionRange.NoGoalColumn,
    Affinity HeadAffinity = Affinity.Forward)
{
    public bool IsCaret => Anchor == Head;

    public SelectionRange Resolve(CollaborativeBuffer buffer)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        ByteOffset anchorOff = buffer.ResolveAnchor(Anchor);
        ByteOffset headOff = IsCaret ? anchorOff : buffer.ResolveAnchor(Head);
        return new SelectionRange(anchorOff, headOff, GoalColumn, HeadAffinity);
    }
}

/// <summary>
/// Non-empty, ordered, non-overlapping set of selections.
/// </summary>
[Equatable]
public sealed partial record SelectionSet
{
    public static SelectionSet Origin { get; } = Single(SelectionRange.Caret(ByteOffset.Zero));

    [OrderedEquality]
    public ImmutableArray<SelectionRange> Ranges { get; }

    public int PrimaryIndex { get; }

    public SelectionRange Primary => Ranges[PrimaryIndex];
    public int Count => Ranges.Length;
    public bool IsSingleCaret => Ranges.Length == 1 && Ranges[0].IsCaret;

    private SelectionSet(ImmutableArray<SelectionRange> ranges, int primaryIndex)
    {
        Ranges = ranges;
        PrimaryIndex = primaryIndex;
    }

    public static SelectionSet Single(SelectionRange range) =>
        new([range], 0);

    public static SelectionSet Caret(
        ByteOffset offset,
        int goalColumn = SelectionRange.NoGoalColumn,
        Affinity headAffinity = Affinity.Forward) =>
        Single(SelectionRange.Caret(offset, goalColumn, headAffinity));

    public static SelectionSet Canonicalize(ReadOnlySpan<SelectionRange> ranges, int primaryIndex = 0)
    {
        if (ranges.IsEmpty)
            throw new ArgumentException("SelectionSet must contain at least one range.", nameof(ranges));
        if ((uint)primaryIndex >= (uint)ranges.Length)
            primaryIndex = 0;

        if (ranges.Length == 1)
            return new SelectionSet([ranges[0]], 0);

        var indexed = new (SelectionRange Range, bool IsPrimary)[ranges.Length];
        for (int i = 0; i < ranges.Length; i++)
            indexed[i] = (ranges[i], i == primaryIndex);

        Array.Sort(indexed, static (a, b) =>
        {
            int cmp = a.Range.Start.CompareTo(b.Range.Start);
            return cmp != 0 ? cmp : a.Range.End.CompareTo(b.Range.End);
        });

        var merged = ImmutableArray.CreateBuilder<SelectionRange>(ranges.Length);
        int resolvedPrimary = 0;

        for (int i = 0; i < indexed.Length; i++)
        {
            var (curr, isPrimary) = indexed[i];
            if (merged.Count == 0)
            {
                merged.Add(curr);
                if (isPrimary)
                    resolvedPrimary = 0;
                continue;
            }

            SelectionRange prev = merged[^1];
            bool shouldMerge =
                prev.End > curr.Start ||
                (prev.End == curr.Start && (prev.IsCaret || curr.IsCaret));

            if (shouldMerge)
            {
                ByteOffset minStart = prev.Start <= curr.Start ? prev.Start : curr.Start;
                ByteOffset maxEnd = prev.End >= curr.End ? prev.End : curr.End;
                bool reversed = isPrimary ? curr.IsReversed : prev.IsReversed;
                int goal = isPrimary ? curr.GoalColumn : prev.GoalColumn;
                Affinity affinity = isPrimary ? curr.HeadAffinity : prev.HeadAffinity;

                merged[^1] = reversed
                    ? new SelectionRange(maxEnd, minStart, goal, affinity)
                    : new SelectionRange(minStart, maxEnd, goal, affinity);

                if (isPrimary)
                    resolvedPrimary = merged.Count - 1;
            }
            else
            {
                merged.Add(curr);
                if (isPrimary)
                    resolvedPrimary = merged.Count - 1;
            }
        }

        return new SelectionSet(merged.ToImmutable(), resolvedPrimary);
    }

    public SelectionSet SnapTo(Rope text)
    {
        Span<SelectionRange> snapped = Ranges.Length <= 32
            ? stackalloc SelectionRange[Ranges.Length]
            : new SelectionRange[Ranges.Length];

        for (int i = 0; i < Ranges.Length; i++)
        {
            SelectionRange r = Ranges[i];
            snapped[i] = new SelectionRange(
                text.SnapToScalarBoundary(r.Anchor, Affinity.Backward),
                text.SnapToScalarBoundary(r.Head, Affinity.Backward),
                r.GoalColumn,
                r.HeadAffinity);
        }

        return Canonicalize(snapped, PrimaryIndex);
    }

    public SelectionSet Map(ChangeSet changes, Rope targetText)
    {
        if (changes.IsIdentity)
            return this;

        Span<SelectionRange> mapped = Ranges.Length <= 32
            ? stackalloc SelectionRange[Ranges.Length]
            : new SelectionRange[Ranges.Length];

        for (int i = 0; i < Ranges.Length; i++)
        {
            SelectionRange r = Ranges[i];
            if (r.IsCaret)
            {
                ByteOffset nextPos = targetText.SnapToScalarBoundary(
                    changes.MapOffset(r.Head, Affinity.Forward),
                    Affinity.Forward);
                mapped[i] = SelectionRange.Caret(nextPos);
            }
            else
            {
                ByteOffset nextStart = targetText.SnapToScalarBoundary(
                    changes.MapOffset(r.Start, Affinity.Forward),
                    Affinity.Forward);
                ByteOffset nextEnd = targetText.SnapToScalarBoundary(
                    changes.MapOffset(r.End, Affinity.Backward),
                    Affinity.Backward);
                if (nextEnd < nextStart)
                    nextEnd = nextStart;

                mapped[i] = r.IsReversed
                    ? new SelectionRange(nextEnd, nextStart)
                    : new SelectionRange(nextStart, nextEnd);
            }
        }

        return Canonicalize(mapped, PrimaryIndex);
    }

    public ImmutableArray<AnchoredSelection> CaptureAnchors(CollaborativeBuffer buffer)
    {
        var builder = ImmutableArray.CreateBuilder<AnchoredSelection>(Ranges.Length);
        foreach (SelectionRange r in Ranges)
        {
            if (r.IsCaret)
            {
                Anchor a = buffer.CreateAnchor(r.Head, Affinity.Backward);
                builder.Add(new AnchoredSelection(a, a, r.GoalColumn, r.HeadAffinity));
            }
            else
            {
                Anchor startAnchor = buffer.CreateAnchor(r.Start, Affinity.Forward);
                Anchor endAnchor = buffer.CreateAnchor(r.End, Affinity.Backward);
                builder.Add(r.IsReversed
                    ? new AnchoredSelection(endAnchor, startAnchor, r.GoalColumn, r.HeadAffinity)
                    : new AnchoredSelection(startAnchor, endAnchor, r.GoalColumn, r.HeadAffinity));
            }
        }

        return builder.MoveToImmutable();
    }

    public static SelectionSet ResolveAnchors(
        CollaborativeBuffer buffer,
        ImmutableArray<AnchoredSelection> anchors,
        int primaryIndex) =>
        anchors.IsDefaultOrEmpty
            ? Origin
            : ResolveAnchors(buffer, anchors.AsSpan(), primaryIndex);

    public static SelectionSet ResolveAnchors(
        CollaborativeBuffer buffer,
        ReadOnlySpan<AnchoredSelection> anchors,
        int primaryIndex)
    {
        if (anchors.IsEmpty)
            return Origin;

        Span<SelectionRange> resolved = anchors.Length <= 32
            ? stackalloc SelectionRange[anchors.Length]
            : new SelectionRange[anchors.Length];

        for (int i = 0; i < anchors.Length; i++)
        {
            AnchoredSelection item = anchors[i];
            ByteOffset anchorOff = buffer.ResolveAnchor(item.Anchor);
            ByteOffset headOff = item.IsCaret ? anchorOff : buffer.ResolveAnchor(item.Head);
            resolved[i] = new SelectionRange(anchorOff, headOff, item.GoalColumn, item.HeadAffinity);
        }

        return Canonicalize(resolved, primaryIndex);
    }
}
