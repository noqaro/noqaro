using System.Collections.Immutable;
using System.Runtime.InteropServices;
using Generator.Equals;

namespace Noqaro.Text;

public readonly record struct Splice(
    ByteOffset SourceStart,
    ByteOffset TargetStart,
    Rope Deleted,
    Rope Inserted)
{
    public Splice(ByteOffset sourceStart, Rope deleted, Rope inserted)
        : this(sourceStart, sourceStart, deleted, inserted)
    {
    }

    public ByteOffset SourceEnd => SourceStart + Deleted.ByteLength;
    public ByteOffset TargetEnd => TargetStart + Inserted.ByteLength;
    public Interval<ByteOffset> SourceSpan => new(SourceStart, SourceEnd);
    public Interval<ByteOffset> TargetSpan => new(TargetStart, TargetEnd);
    public int ByteDelta => Inserted.ByteLength - Deleted.ByteLength;
}

/// <summary>
/// Invertible text edit mapping offsets from <see cref="SourceLength"/> to <see cref="TargetLength"/>.
/// </summary>
[Equatable]
public sealed partial record ChangeSet
{
    public ByteOffset SourceLength { get; }
    public ByteOffset TargetLength { get; }

    [OrderedEquality]
    public ImmutableArray<Splice> Splices { get; }

    private ChangeSet(ByteOffset sourceLength, ByteOffset targetLength, ImmutableArray<Splice> splices)
    {
        SourceLength = sourceLength;
        TargetLength = targetLength;
        Splices = splices;
    }

    public bool IsIdentity => Splices.IsEmpty;

    public static ChangeSet Identity(ByteOffset length)
    {
        if (length.Value < 0)
            throw new ArgumentOutOfRangeException(nameof(length));

        return new ChangeSet(length, length, []);
    }

    public static ChangeSet Single(ByteOffset sourceLength, Splice splice) =>
        Create(sourceLength, [splice]);

    public static ChangeSet Create(ByteOffset sourceLength, ReadOnlySpan<Splice> splices)
    {
        if (sourceLength.Value < 0)
            throw new ArgumentOutOfRangeException(nameof(sourceLength));

        if (splices.IsEmpty)
            return Identity(sourceLength);

        var builder = ImmutableArray.CreateBuilder<Splice>(splices.Length);
        ByteOffset cursor = ByteOffset.Zero;
        int netDelta = 0;

        for (int i = 0; i < splices.Length; i++)
        {
            Splice s = splices[i];
            if (s.SourceStart < cursor || s.SourceEnd > sourceLength)
                throw new ArgumentException($"Splice {s.SourceSpan} is out of order, overlapping, or exceeds source length {sourceLength}.", nameof(splices));

            cursor = s.SourceEnd;
            if (s.Deleted.IsEmpty && s.Inserted.IsEmpty)
                continue;

            if (builder.Count > 0 && builder[^1].SourceEnd == s.SourceStart)
            {
                Splice prev = builder[^1];
                builder[^1] = new Splice(
                    prev.SourceStart,
                    prev.TargetStart,
                    prev.Deleted + s.Deleted,
                    prev.Inserted + s.Inserted);
            }
            else
            {
                builder.Add(new Splice(
                    s.SourceStart,
                    s.SourceStart + netDelta,
                    s.Deleted,
                    s.Inserted));
            }

            netDelta += s.ByteDelta;
        }

        return new ChangeSet(
            sourceLength,
            sourceLength + netDelta,
            builder.ToImmutable());
    }

    /// <summary>
    /// Computes the minimal single-splice <see cref="ChangeSet"/> transforming <paramref name="source"/> into <paramref name="target"/>.
    /// </summary>
    public static ChangeSet Minimal(Rope source, Rope target)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(target);

        if (source.Equals(target))
            return Identity(source.ByteLength);

        int curLen = source.ByteLength.Value;
        int tgtLen = target.ByteLength.Value;
        int minLen = Math.Min(curLen, tgtLen);

        int rawPrefix = 0;
        while (rawPrefix < minLen)
        {
            var (curStart, curMem) = source.ReadChunkAt(new ByteOffset(rawPrefix));
            var (tgtStart, tgtMem) = target.ReadChunkAt(new ByteOffset(rawPrefix));
            ReadOnlySpan<byte> curSpan = curMem.Span[(rawPrefix - curStart.Value)..];
            ReadOnlySpan<byte> tgtSpan = tgtMem.Span[(rawPrefix - tgtStart.Value)..];
            int step = Math.Min(curSpan.Length, tgtSpan.Length);
            int matched = curSpan[..step].CommonPrefixLength(tgtSpan[..step]);
            rawPrefix += matched;
            if (matched < step)
                break;
        }

        ByteOffset prefixEnd = source.SnapToScalarBoundary(new ByteOffset(rawPrefix), Affinity.Backward);

        int maxSuffix = Math.Min(curLen - prefixEnd.Value, tgtLen - prefixEnd.Value);
        int rawSuffix = 0;
        while (rawSuffix < maxSuffix)
        {
            int curProbe = curLen - rawSuffix - 1;
            int tgtProbe = tgtLen - rawSuffix - 1;
            var (curStart, curMem) = source.ReadChunkAt(new ByteOffset(curProbe));
            var (tgtStart, tgtMem) = target.ReadChunkAt(new ByteOffset(tgtProbe));
            int curEndInChunk = (curLen - rawSuffix) - curStart.Value;
            int tgtEndInChunk = (tgtLen - rawSuffix) - tgtStart.Value;
            int maxStep = Math.Min(Math.Min(curEndInChunk, tgtEndInChunk), maxSuffix - rawSuffix);
            ReadOnlySpan<byte> curSpan = curMem.Span.Slice(curEndInChunk - maxStep, maxStep);
            ReadOnlySpan<byte> tgtSpan = tgtMem.Span.Slice(tgtEndInChunk - maxStep, maxStep);

            int matched = 0;
            while (matched < maxStep && curSpan[maxStep - 1 - matched] == tgtSpan[maxStep - 1 - matched])
                matched++;

            rawSuffix += matched;
            if (matched < maxStep)
                break;
        }

        ByteOffset curReplaceEnd = source.SnapToScalarBoundary(new ByteOffset(curLen - rawSuffix), Affinity.Forward);
        int validSuffixBytes = curLen - curReplaceEnd.Value;
        ByteOffset tgtReplaceEnd = new(tgtLen - validSuffixBytes);

        Rope deleted = source.Slice(new Interval<ByteOffset>(prefixEnd, curReplaceEnd));
        Rope inserted = target.Slice(new Interval<ByteOffset>(prefixEnd, tgtReplaceEnd));
        return Single(source.ByteLength, new Splice(prefixEnd, prefixEnd, deleted, inserted));
    }

    public Rope Apply(Rope source)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (source.ByteLength != SourceLength)
            throw new ArgumentException($"Rope length {source.ByteLength} does not match ChangeSet SourceLength {SourceLength}.", nameof(source));

        if (IsIdentity)
            return source;

        Rope result = Rope.Empty;
        ByteOffset sourceCursor = ByteOffset.Zero;

        foreach (Splice splice in Splices)
        {
            if (splice.SourceStart > sourceCursor)
                result += source.Slice(new Interval<ByteOffset>(sourceCursor, splice.SourceStart));

            Rope actualDeleted = source.Slice(splice.SourceSpan);
            if (actualDeleted != splice.Deleted)
                throw new InvalidOperationException($"ChangeSet deleted content mismatch at {splice.SourceSpan}.");

            if (!splice.Inserted.IsEmpty)
                result += splice.Inserted;

            sourceCursor = splice.SourceEnd;
        }

        if (sourceCursor < SourceLength)
            result += source.Slice(new Interval<ByteOffset>(sourceCursor, SourceLength));

        return result;
    }

    public ChangeSet Invert()
    {
        if (IsIdentity)
            return this;

        var inverted = ImmutableArray.CreateBuilder<Splice>(Splices.Length);
        foreach (Splice s in Splices)
            inverted.Add(new Splice(s.TargetStart, s.SourceStart, s.Inserted, s.Deleted));

        return new ChangeSet(TargetLength, SourceLength, inverted.MoveToImmutable());
    }

    public ChangeSet Compose(ChangeSet next)
    {
        ArgumentNullException.ThrowIfNull(next);
        if (TargetLength != next.SourceLength)
            throw new ArgumentException($"Cannot compose ChangeSet targeting {TargetLength} with next expecting {next.SourceLength}.", nameof(next));

        if (IsIdentity)
            return next;
        if (next.IsIdentity)
            return this;

        var segA = BuildSegments(this);
        var segB = BuildSegments(next);

        int idxA = 0, offA = 0;
        int idxB = 0, offB = 0;
        int sourcePos = 0;
        var outSplices = new List<Splice>(Splices.Length + next.Splices.Length);

        while (idxA < segA.Count || idxB < segB.Count)
        {
            if (idxB < segB.Count && segB[idxB].Kind == SegmentKind.Insert)
            {
                AppendSplice(outSplices, new ByteOffset(sourcePos), Rope.Empty, segB[idxB].Text!);
                idxB++;
                offB = 0;
                continue;
            }

            if (idxA < segA.Count && segA[idxA].Kind == SegmentKind.Delete)
            {
                Rope delA = segA[idxA].Text!;
                AppendSplice(outSplices, new ByteOffset(sourcePos), delA, Rope.Empty);
                sourcePos += delA.ByteLength.Value;
                idxA++;
                offA = 0;
                continue;
            }

            if (idxA >= segA.Count || idxB >= segB.Count)
                break;

            Segment curA = segA[idxA];
            Segment curB = segB[idxB];

            int step = Math.Min(curA.Length - offA, curB.Length - offB);
            var subSpanA = new Interval<ByteOffset>(new ByteOffset(offA), new ByteOffset(offA + step));
            var subSpanB = new Interval<ByteOffset>(new ByteOffset(offB), new ByteOffset(offB + step));

            if (curA.Kind == SegmentKind.Retain && curB.Kind == SegmentKind.Retain)
            {
                sourcePos += step;
            }
            else if (curA.Kind == SegmentKind.Retain && curB.Kind == SegmentKind.Delete)
            {
                AppendSplice(outSplices, new ByteOffset(sourcePos), curB.Text!.Slice(subSpanB), Rope.Empty);
                sourcePos += step;
            }
            else if (curA.Kind == SegmentKind.Insert && curB.Kind == SegmentKind.Retain)
            {
                AppendSplice(outSplices, new ByteOffset(sourcePos), Rope.Empty, curA.Text!.Slice(subSpanA));
            }

            offA += step;
            if (offA == curA.Length)
            {
                idxA++;
                offA = 0;
            }

            offB += step;
            if (offB == curB.Length)
            {
                idxB++;
                offB = 0;
            }
        }

        return Create(SourceLength, CollectionsMarshal.AsSpan(outSplices));
    }

    public ByteOffset MapOffset(ByteOffset offset, Affinity affinity)
    {
        if ((uint)offset.Value > (uint)SourceLength.Value)
            throw new ArgumentOutOfRangeException(nameof(offset));

        if (IsIdentity)
            return offset;

        int lo = 0;
        int hi = Splices.Length - 1;
        while (lo <= hi)
        {
            int mid = lo + ((hi - lo) >> 1);
            Splice s = Splices[mid];
            if (offset < s.SourceStart)
            {
                hi = mid - 1;
            }
            else if (offset > s.SourceEnd)
            {
                lo = mid + 1;
            }
            else
            {
                if (s.Deleted.IsEmpty)
                    return affinity == Affinity.Backward ? s.TargetStart : s.TargetEnd;

                if (offset == s.SourceStart && affinity == Affinity.Backward)
                    return s.TargetStart;
                if (offset == s.SourceEnd && affinity == Affinity.Forward)
                    return s.TargetEnd;

                return affinity == Affinity.Backward ? s.TargetStart : s.TargetEnd;
            }
        }

        if (lo == 0)
            return offset;

        Splice prev = Splices[lo - 1];
        return prev.TargetEnd + (offset - prev.SourceEnd);
    }

    public Interval<ByteOffset> MapInterval(
        Interval<ByteOffset> span,
        Affinity startAffinity = Affinity.Forward,
        Affinity endAffinity = Affinity.Backward)
    {
        if (span.IsEmpty)
        {
            ByteOffset mapped = MapOffset(span.Start, startAffinity);
            return Interval<ByteOffset>.EmptyAt(mapped);
        }

        ByteOffset start = MapOffset(span.Start, startAffinity);
        ByteOffset end = MapOffset(span.End, endAffinity);
        return start <= end ? new Interval<ByteOffset>(start, end) : Interval<ByteOffset>.EmptyAt(start);
    }

    private static void AppendSplice(List<Splice> list, ByteOffset sourceStart, Rope deleted, Rope inserted)
    {
        if (deleted.IsEmpty && inserted.IsEmpty)
            return;

        if (list.Count > 0 && list[^1].SourceEnd == sourceStart)
        {
            Splice prev = list[^1];
            list[^1] = new Splice(prev.SourceStart, prev.Deleted + deleted, prev.Inserted + inserted);
        }
        else
        {
            list.Add(new Splice(sourceStart, deleted, inserted));
        }
    }

    private enum SegmentKind : byte { Retain, Delete, Insert }
    private readonly record struct Segment(SegmentKind Kind, int Length, Rope? Text);

    private static List<Segment> BuildSegments(ChangeSet cs)
    {
        var list = new List<Segment>((cs.Splices.Length * 3) + 1);
        ByteOffset pos = ByteOffset.Zero;

        foreach (Splice s in cs.Splices)
        {
            int gap = s.SourceStart - pos;
            if (gap > 0)
                list.Add(new Segment(SegmentKind.Retain, gap, null));
            if (!s.Deleted.IsEmpty)
                list.Add(new Segment(SegmentKind.Delete, s.Deleted.ByteLength.Value, s.Deleted));
            if (!s.Inserted.IsEmpty)
                list.Add(new Segment(SegmentKind.Insert, s.Inserted.ByteLength.Value, s.Inserted));
            pos = s.SourceEnd;
        }

        int tail = cs.SourceLength - pos;
        if (tail > 0)
            list.Add(new Segment(SegmentKind.Retain, tail, null));

        return list;
    }
}

public static class RopeChangeExtensions
{
    extension(Rope rope)
    {
        public Rope Apply(ChangeSet changes) => changes.Apply(rope);
    }
}
