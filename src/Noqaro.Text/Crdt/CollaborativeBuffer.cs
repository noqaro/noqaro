using System.Collections.Immutable;
using Generator.Equals;

namespace Noqaro.Text;

internal readonly record struct FragmentSummary(
    int VisibleBytes,
    int TotalBytes,
    Locator MaxLocator) : IMonoid<FragmentSummary>
{
    public static FragmentSummary Identity => new(0, 0, Locator.Min);

    public static FragmentSummary Combine(in FragmentSummary left, in FragmentSummary right)
    {
        if (left.TotalBytes == 0 && left.MaxLocator.Equals(Locator.Min))
            return right;
        if (right.TotalBytes == 0 && right.MaxLocator.Equals(Locator.Min))
            return left;

        return new FragmentSummary(
            VisibleBytes: left.VisibleBytes + right.VisibleBytes,
            TotalBytes: left.TotalBytes + right.TotalBytes,
            MaxLocator: Locator.Combine(left.MaxLocator, right.MaxLocator));
    }
}

internal readonly struct VisibleByteDimension : IDimension<FragmentSummary, ByteOffset>
{
    public static ByteOffset Project(in FragmentSummary summary) => new(summary.VisibleBytes);
}

internal readonly struct TotalByteDimension : IDimension<FragmentSummary, ByteOffset>
{
    public static ByteOffset Project(in FragmentSummary summary) => new(summary.TotalBytes);
}

internal readonly struct LocatorDimension : IDimension<FragmentSummary, Locator>
{
    public static Locator Project(in FragmentSummary summary) => summary.MaxLocator;
}

internal readonly record struct SeqLengthSummary(int SeqBytes) : IMonoid<SeqLengthSummary>
{
    public static SeqLengthSummary Identity => new(0);
    public static SeqLengthSummary Combine(in SeqLengthSummary left, in SeqLengthSummary right) =>
        new(left.SeqBytes + right.SeqBytes);
}

internal readonly struct SeqOffsetDimension : IDimension<SeqLengthSummary, ByteOffset>
{
    public static ByteOffset Project(in SeqLengthSummary summary) => new(summary.SeqBytes);
}

internal readonly record struct IndexedSegment(
    int StartSeq,
    int Length,
    Locator Locator) : ISummarizable<SeqLengthSummary>, ICoalescable<IndexedSegment>
{
    public SeqLengthSummary Summary => new(Length);

    public static bool TryMerge(in IndexedSegment left, in IndexedSegment right, out IndexedSegment merged)
    {
        _ = left;
        _ = right;
        merged = default;
        return false;
    }
}

internal sealed record CrdtFragment(
    Locator Locator,
    OperationId Id,
    int StartSeq,
    Rope Text,
    LogicalId Parent,
    FugueSide Side,
    OperationId InsertUndoGroup,
    UndoGroupSet DeleteUndoGroups,
    bool IsVisible) : ISummarizable<FragmentSummary>, ICoalescable<CrdtFragment>
{
    public int Length => Text.ByteLength.Value;

    public FragmentSummary Summary => new(
        VisibleBytes: IsVisible ? Length : 0,
        TotalBytes: Length,
        MaxLocator: Locator);

    public static bool TryMerge(in CrdtFragment left, in CrdtFragment right, out CrdtFragment merged)
    {
        _ = left;
        _ = right;
        merged = default!;
        return false;
    }

    public (CrdtFragment Left, CrdtFragment Right) SplitAt(int localByteOffset, Locator rightLocator)
    {
        var leftSpan = new Interval<ByteOffset>(ByteOffset.Zero, new ByteOffset(localByteOffset));
        var rightSpan = new Interval<ByteOffset>(new ByteOffset(localByteOffset), Text.ByteLength);

        CrdtFragment leftFrag = this with { Text = Text.Slice(leftSpan) };
        var rightParent = new LogicalId(Id.Replica, StartSeq + localByteOffset - 1);
        var rightFrag = new CrdtFragment(
            Locator: rightLocator,
            Id: Id,
            StartSeq: StartSeq + localByteOffset,
            Text: Text.Slice(rightSpan),
            Parent: rightParent,
            Side: FugueSide.Right,
            InsertUndoGroup: InsertUndoGroup,
            DeleteUndoGroups: DeleteUndoGroups,
            IsVisible: IsVisible);

        return (leftFrag, rightFrag);
    }
}

[Equatable]
internal sealed partial record UndoSelectionSnapshot(
    [property: OrderedEquality] ImmutableArray<AnchoredSelection> Before,
    int BeforePrimaryIndex,
    [property: OrderedEquality] ImmutableArray<AnchoredSelection> After,
    int AfterPrimaryIndex);

public readonly record struct BufferEditResult(
    CollaborativeBuffer Buffer,
    ChangeSet VisibleChanges,
    ImmutableArray<CrdtOperation> BroadcastOperations,
    OperationId CommittedUndoGroup,
    bool HasUndoGroup,
    SelectionSet RestoredSelections,
    bool HasRestoredSelections)
{
    public static BufferEditResult NoOp(CollaborativeBuffer buffer) =>
        new(
            buffer,
            ChangeSet.Identity(buffer.Text.ByteLength),
            [],
            OperationId.Root,
            HasUndoGroup: false,
            SelectionSet.Origin,
            HasRestoredSelections: false);
}

/// <summary>
/// Immutable collaborative text buffer supporting remote operation merging and per-replica undo/redo.
/// </summary>
public sealed class CollaborativeBuffer
{
    public ReplicaId ReplicaId { get; }
    public Rope Text { get; }
    public LamportClock Clock { get; }
    public VersionVector Version { get; }
    public LineEnding DefaultLineEnding { get; }

    internal SumTree<CrdtFragment, FragmentSummary> Fragments { get; }

    private readonly int _nextLocalSeq;
    private readonly ImmutableDictionary<ReplicaId, SumTree<IndexedSegment, SeqLengthSummary>> _replicaIndex;
    private readonly ImmutableDictionary<OperationId, ImmutableList<LogicalRange>> _undoGroupRanges;
    private readonly ImmutableDictionary<OperationId, int> _undoCounters;
    private readonly ImmutableDictionary<OperationId, UndoSelectionSnapshot> _localUndoSelections;
    private readonly ImmutableStack<OperationId> _localUndoStack;
    private readonly ImmutableStack<OperationId> _localRedoStack;
    private readonly ImmutableHashSet<OperationId> _appliedDeletes;
    private readonly ImmutableList<CrdtOperation> _pendingCausalOps;

    private CollaborativeBuffer(
        ReplicaId replicaId,
        Rope text,
        LamportClock clock,
        VersionVector version,
        LineEnding defaultLineEnding,
        SumTree<CrdtFragment, FragmentSummary> fragments,
        int nextLocalSeq,
        ImmutableDictionary<ReplicaId, SumTree<IndexedSegment, SeqLengthSummary>> replicaIndex,
        ImmutableDictionary<OperationId, ImmutableList<LogicalRange>> undoGroupRanges,
        ImmutableDictionary<OperationId, int> undoCounters,
        ImmutableDictionary<OperationId, UndoSelectionSnapshot> localUndoSelections,
        ImmutableStack<OperationId> localUndoStack,
        ImmutableStack<OperationId> localRedoStack,
        ImmutableHashSet<OperationId> appliedDeletes,
        ImmutableList<CrdtOperation> pendingCausalOps)
    {
        ReplicaId = replicaId;
        Text = text;
        Clock = clock;
        Version = version;
        DefaultLineEnding = defaultLineEnding;
        Fragments = fragments;
        _nextLocalSeq = nextLocalSeq;
        _replicaIndex = replicaIndex;
        _undoGroupRanges = undoGroupRanges;
        _undoCounters = undoCounters;
        _localUndoSelections = localUndoSelections;
        _localUndoStack = localUndoStack;
        _localRedoStack = localRedoStack;
        _appliedDeletes = appliedDeletes;
        _pendingCausalOps = pendingCausalOps;
    }

    public bool CanUndo => !_localUndoStack.IsEmpty;
    public bool CanRedo => !_localRedoStack.IsEmpty;
    public int PendingOperationCount => _pendingCausalOps.Count;

    public static CollaborativeBuffer Create(
        ReplicaId replicaId,
        Rope? initialSeedText = null,
        LineEnding defaultLineEnding = LineEnding.Lf)
    {
        if (replicaId == ReplicaId.Seed)
            throw new ArgumentException("ReplicaId 0 is reserved for shared initial seed content.", nameof(replicaId));

        Rope seed = initialSeedText ?? Rope.Empty;
        if (seed.IsEmpty)
        {
            return new CollaborativeBuffer(
                replicaId,
                Rope.Empty,
                LamportClock.Zero,
                VersionVector.Empty,
                defaultLineEnding,
                SumTree<CrdtFragment, FragmentSummary>.Empty,
                nextLocalSeq: 0,
                ImmutableDictionary<ReplicaId, SumTree<IndexedSegment, SeqLengthSummary>>.Empty,
                ImmutableDictionary<OperationId, ImmutableList<LogicalRange>>.Empty,
                ImmutableDictionary<OperationId, int>.Empty,
                ImmutableDictionary<OperationId, UndoSelectionSnapshot>.Empty,
                ImmutableStack<OperationId>.Empty,
                ImmutableStack<OperationId>.Empty,
                ImmutableHashSet<OperationId>.Empty,
                ImmutableList<CrdtOperation>.Empty);
        }

        Locator seedLoc = Locator.Between(Locator.Min, Locator.Max);
        var seedId = new OperationId(new LamportClock(1UL), ReplicaId.Seed);
        var frag = new CrdtFragment(
            Locator: seedLoc,
            Id: seedId,
            StartSeq: 0,
            Text: seed,
            Parent: LogicalId.Root,
            Side: FugueSide.Right,
            InsertUndoGroup: seedId,
            DeleteUndoGroups: UndoGroupSet.Empty,
            IsVisible: true);

        var segTree = SumTree<IndexedSegment, SeqLengthSummary>.FromItem(
            new IndexedSegment(0, seed.ByteLength.Value, seedLoc));
        var index = ImmutableDictionary<ReplicaId, SumTree<IndexedSegment, SeqLengthSummary>>.Empty
            .Add(ReplicaId.Seed, segTree);

        var seedRange = new LogicalRange(ReplicaId.Seed, new Interval<int>(0, seed.ByteLength.Value));
        var undoRanges = ImmutableDictionary<OperationId, ImmutableList<LogicalRange>>.Empty
            .Add(seedId, [seedRange]);

        return new CollaborativeBuffer(
            replicaId,
            seed,
            new LamportClock(1UL),
            VersionVector.Empty.WithObserved(ReplicaId.Seed, seed.ByteLength.Value),
            defaultLineEnding,
            SumTree<CrdtFragment, FragmentSummary>.FromItem(frag),
            nextLocalSeq: 0,
            index,
            undoRanges,
            ImmutableDictionary<OperationId, int>.Empty,
            ImmutableDictionary<OperationId, UndoSelectionSnapshot>.Empty,
            ImmutableStack<OperationId>.Empty,
            ImmutableStack<OperationId>.Empty,
            ImmutableHashSet<OperationId>.Empty,
            ImmutableList<CrdtOperation>.Empty);
    }

    public CollaborativeBuffer Fork(ReplicaId newReplicaId)
    {
        if (newReplicaId == ReplicaId.Seed || newReplicaId == ReplicaId)
            throw new ArgumentException("Forked replica must use a distinct non-seed ReplicaId.", nameof(newReplicaId));

        return new CollaborativeBuffer(
            newReplicaId,
            Text,
            Clock,
            Version,
            DefaultLineEnding,
            Fragments,
            nextLocalSeq: Version.GetObserved(newReplicaId),
            _replicaIndex,
            _undoGroupRanges,
            _undoCounters,
            ImmutableDictionary<OperationId, UndoSelectionSnapshot>.Empty,
            ImmutableStack<OperationId>.Empty,
            ImmutableStack<OperationId>.Empty,
            _appliedDeletes,
            _pendingCausalOps);
    }

    public BufferEditResult Edit(ChangeSet changes) =>
        EditCore(changes, hasCoalesceGroup: false, OperationId.Root, recordSelections: false, SelectionSet.Origin, SelectionSet.Origin);

    public BufferEditResult Edit(ChangeSet changes, OperationId coalesceUndoGroup) =>
        EditCore(changes, hasCoalesceGroup: true, coalesceUndoGroup, recordSelections: false, SelectionSet.Origin, SelectionSet.Origin);

    public BufferEditResult EditWithSelections(
        ChangeSet changes,
        SelectionSet beforeSelections,
        SelectionSet afterSelections) =>
        EditCore(changes, hasCoalesceGroup: false, OperationId.Root, recordSelections: true, beforeSelections, afterSelections);

    public BufferEditResult EditWithSelections(
        ChangeSet changes,
        OperationId coalesceUndoGroup,
        SelectionSet beforeSelections,
        SelectionSet afterSelections) =>
        EditCore(changes, hasCoalesceGroup: true, coalesceUndoGroup, recordSelections: true, beforeSelections, afterSelections);

    private BufferEditResult EditCore(
        ChangeSet changes,
        bool hasCoalesceGroup,
        OperationId coalesceUndoGroup,
        bool recordSelections,
        SelectionSet beforeSelections,
        SelectionSet afterSelections)
    {
        ArgumentNullException.ThrowIfNull(changes);
        if (changes.SourceLength != Text.ByteLength)
            throw new ArgumentException($"ChangeSet SourceLength {changes.SourceLength} does not match buffer length {Text.ByteLength}.", nameof(changes));

        if (changes.IsIdentity)
            return BufferEditResult.NoOp(this);

        LamportClock clock = Clock.Next();
        OperationId group = hasCoalesceGroup ? coalesceUndoGroup : new OperationId(clock, ReplicaId);

        ImmutableArray<AnchoredSelection> capturedBefore = default;
        int beforePrimary = 0;
        if (recordSelections)
        {
            if (hasCoalesceGroup && _localUndoSelections.TryGetValue(group, out UndoSelectionSnapshot? priorSnap))
            {
                capturedBefore = priorSnap.Before;
                beforePrimary = priorSnap.BeforePrimaryIndex;
            }
            else
            {
                capturedBefore = beforeSelections.CaptureAnchors(this);
                beforePrimary = beforeSelections.PrimaryIndex;
            }
        }

        CollaborativeBuffer current = this;
        var ops = ImmutableArray.CreateBuilder<CrdtOperation>(changes.Splices.Length * 2);
        int deltaSoFar = 0;

        foreach (Splice splice in changes.Splices)
        {
            ByteOffset liveStart = splice.SourceStart + deltaSoFar;
            ByteOffset liveEnd = liveStart + splice.Deleted.ByteLength;

            if (!splice.Deleted.IsEmpty)
            {
                LamportClock delClock = current.Clock.Next();
                var delId = new OperationId(delClock, ReplicaId);
                ImmutableArray<LogicalRange> targets = current.CollectVisibleLogicalRanges(
                    new Interval<ByteOffset>(liveStart, liveEnd));

                var delOp = new CrdtDelete(delId, targets, group);
                ops.Add(delOp);
                current = current.ApplyReadyDelete(delOp, out _);
            }

            if (!splice.Inserted.IsEmpty)
            {
                LamportClock insClock = current.Clock.Next();
                var insId = new OperationId(insClock, ReplicaId);
                var (parent, side) = current.ChooseLocalFugueOrigin(liveStart);
                int startSeq = current._nextLocalSeq;

                var insOp = new CrdtInsert(
                    insId,
                    startSeq,
                    splice.Inserted,
                    parent,
                    side,
                    group);

                ops.Add(insOp);
                current = current.ApplyReadyInsert(insOp, isLocalAuthor: true, out _);
            }

            deltaSoFar += splice.ByteDelta;
        }

        ImmutableStack<OperationId> nextUndo = current._localUndoStack;
        if (nextUndo.IsEmpty || nextUndo.Peek() != group)
            nextUndo = nextUndo.Push(group);

        ImmutableDictionary<OperationId, UndoSelectionSnapshot> nextUndoSelections = current._localUndoSelections;
        if (recordSelections)
        {
            ImmutableArray<AnchoredSelection> capturedAfter = afterSelections.CaptureAnchors(current);
            nextUndoSelections = nextUndoSelections.SetItem(
                group,
                new UndoSelectionSnapshot(capturedBefore, beforePrimary, capturedAfter, afterSelections.PrimaryIndex));
        }

        var finalized = new CollaborativeBuffer(
            current.ReplicaId,
            current.Text,
            current.Clock,
            current.Version,
            current.DefaultLineEnding,
            current.Fragments,
            current._nextLocalSeq,
            current._replicaIndex,
            current._undoGroupRanges,
            current._undoCounters,
            nextUndoSelections,
            nextUndo,
            ImmutableStack<OperationId>.Empty,
            current._appliedDeletes,
            current._pendingCausalOps);

        return new BufferEditResult(
            finalized,
            changes,
            ops.ToImmutable(),
            CommittedUndoGroup: group,
            HasUndoGroup: true,
            RestoredSelections: recordSelections ? afterSelections : SelectionSet.Origin,
            HasRestoredSelections: recordSelections);
    }

    public (CollaborativeBuffer Buffer, ChangeSet VisibleChanges) Integrate(ReadOnlySpan<CrdtOperation> operations)
    {
        if (operations.IsEmpty)
            return (this, ChangeSet.Identity(Text.ByteLength));

        CollaborativeBuffer current = this;
        ChangeSet composed = ChangeSet.Identity(Text.ByteLength);

        for (int i = 0; i < operations.Length; i++)
        {
            var (nextBuf, delta) = current.IntegrateSingle(operations[i]);
            composed = composed.Compose(delta);
            current = nextBuf;
        }

        return (current, composed);
    }

    public BufferEditResult Undo()
    {
        if (_localUndoStack.IsEmpty)
            return BufferEditResult.NoOp(this);

        ImmutableStack<OperationId> nextUndo = _localUndoStack.Pop(out OperationId targetGroup);
        int prevCount = GetUndoCounter(targetGroup);
        int nextCount = (prevCount & 1) == 1 ? prevCount : prevCount + 1;

        LamportClock nextClock = Clock.Next();
        var toggleOp = new CrdtUndoToggle(new OperationId(nextClock, ReplicaId), targetGroup, nextCount);
        CollaborativeBuffer toggled = ApplyUndoToggle(toggleOp, out ChangeSet visibleDelta);

        var finalized = new CollaborativeBuffer(
            toggled.ReplicaId,
            toggled.Text,
            toggled.Clock,
            toggled.Version,
            toggled.DefaultLineEnding,
            toggled.Fragments,
            toggled._nextLocalSeq,
            toggled._replicaIndex,
            toggled._undoGroupRanges,
            toggled._undoCounters,
            toggled._localUndoSelections,
            nextUndo,
            _localRedoStack.Push(targetGroup),
            toggled._appliedDeletes,
            toggled._pendingCausalOps);

        bool hasRestored = finalized._localUndoSelections.TryGetValue(targetGroup, out UndoSelectionSnapshot? snap);
        SelectionSet restored = hasRestored
            ? SelectionSet.ResolveAnchors(finalized, snap!.Before, snap.BeforePrimaryIndex)
            : SelectionSet.Origin;

        return new BufferEditResult(
            finalized,
            visibleDelta,
            [toggleOp],
            CommittedUndoGroup: targetGroup,
            HasUndoGroup: true,
            RestoredSelections: restored,
            HasRestoredSelections: hasRestored);
    }

    public BufferEditResult Redo()
    {
        if (_localRedoStack.IsEmpty)
            return BufferEditResult.NoOp(this);

        ImmutableStack<OperationId> nextRedo = _localRedoStack.Pop(out OperationId targetGroup);
        int prevCount = GetUndoCounter(targetGroup);
        int nextCount = (prevCount & 1) == 0 ? prevCount : prevCount + 1;

        LamportClock nextClock = Clock.Next();
        var toggleOp = new CrdtUndoToggle(new OperationId(nextClock, ReplicaId), targetGroup, nextCount);
        CollaborativeBuffer toggled = ApplyUndoToggle(toggleOp, out ChangeSet visibleDelta);

        var finalized = new CollaborativeBuffer(
            toggled.ReplicaId,
            toggled.Text,
            toggled.Clock,
            toggled.Version,
            toggled.DefaultLineEnding,
            toggled.Fragments,
            toggled._nextLocalSeq,
            toggled._replicaIndex,
            toggled._undoGroupRanges,
            toggled._undoCounters,
            toggled._localUndoSelections,
            _localUndoStack.Push(targetGroup),
            nextRedo,
            toggled._appliedDeletes,
            toggled._pendingCausalOps);

        bool hasRestored = finalized._localUndoSelections.TryGetValue(targetGroup, out UndoSelectionSnapshot? snap);
        SelectionSet restored = hasRestored
            ? SelectionSet.ResolveAnchors(finalized, snap!.After, snap.AfterPrimaryIndex)
            : SelectionSet.Origin;

        return new BufferEditResult(
            finalized,
            visibleDelta,
            [toggleOp],
            CommittedUndoGroup: targetGroup,
            HasUndoGroup: true,
            RestoredSelections: restored,
            HasRestoredSelections: hasRestored);
    }

    public CollaborativeBuffer CarryUndoSelectionsFrom(
        CollaborativeBuffer sourceReplicaBuffer,
        OperationId undoGroup)
    {
        if (!sourceReplicaBuffer._localUndoSelections.TryGetValue(undoGroup, out UndoSelectionSnapshot? snap))
            return this;

        return new CollaborativeBuffer(
            ReplicaId,
            Text,
            Clock,
            Version,
            DefaultLineEnding,
            Fragments,
            _nextLocalSeq,
            _replicaIndex,
            _undoGroupRanges,
            _undoCounters,
            _localUndoSelections.SetItem(undoGroup, snap),
            _localUndoStack,
            _localRedoStack,
            _appliedDeletes,
            _pendingCausalOps);
    }

    public Anchor CreateAnchor(ByteOffset offset, Affinity affinity)
    {
        if ((uint)offset.Value > (uint)Text.ByteLength.Value)
            throw new ArgumentOutOfRangeException(nameof(offset));

        if (Fragments.IsEmpty)
            return affinity == Affinity.Backward ? Anchor.Start : Anchor.End;
        if (offset.Value == 0 && affinity == Affinity.Backward)
            return Anchor.Start;
        if (offset == Text.ByteLength && affinity == Affinity.Forward)
            return Anchor.End;

        if (affinity == Affinity.Backward)
        {
            Fragments.TrySeekClamped<VisibleByteDimension, ByteOffset>(offset - 1, Affinity.Forward, out FragmentSummary prefix, out CrdtFragment frag);
            int local = (offset.Value - 1) - prefix.VisibleBytes;
            return Anchor.AtLogical(new LogicalId(frag.Id.Replica, frag.StartSeq + local), Affinity.Forward);
        }
        else
        {
            Fragments.TrySeekClamped<VisibleByteDimension, ByteOffset>(offset, Affinity.Forward, out FragmentSummary prefix, out CrdtFragment frag);
            int local = offset.Value - prefix.VisibleBytes;
            return Anchor.AtLogical(new LogicalId(frag.Id.Replica, frag.StartSeq + local), Affinity.Backward);
        }
    }

    public ByteOffset ResolveAnchor(Anchor anchor)
    {
        if (anchor.Kind == AnchorKind.Start || Text.IsEmpty)
            return ByteOffset.Zero;
        if (anchor.Kind == AnchorKind.End)
            return Text.ByteLength;

        if (!TryLocateLogicalId(anchor.Target, out Locator fragLoc, out int intraFragOffset))
            return ByteOffset.Zero;

        Fragments.TrySeekClamped<LocatorDimension, Locator>(fragLoc, Affinity.Backward, out FragmentSummary prefix, out CrdtFragment frag);
        int baseVisible = prefix.VisibleBytes;
        if (!frag.IsVisible)
            return Text.SnapToScalarBoundary(new ByteOffset(baseVisible), anchor.Affinity);

        int resolved = anchor.Affinity == Affinity.Backward
            ? baseVisible + intraFragOffset
            : baseVisible + intraFragOffset + 1;

        return Text.SnapToScalarBoundary(new ByteOffset(Math.Clamp(resolved, 0, Text.ByteLength.Value)), anchor.Affinity);
    }

    internal bool IsUndoGroupUndone(OperationId group) =>
        (GetUndoCounter(group) & 1) == 1;

    private int GetUndoCounter(OperationId group) =>
        _undoCounters.TryGetValue(group, out int count) ? count : 0;

    private (CollaborativeBuffer Buffer, ChangeSet Delta) IntegrateSingle(CrdtOperation op)
    {
        if (IsDuplicate(op))
            return (this, ChangeSet.Identity(Text.ByteLength));

        if (!IsCausallyReady(op))
        {
            LamportClock witnessed = Clock.Witness(GetOpId(op).Clock);
            ImmutableList<CrdtOperation> queued = _pendingCausalOps.Add(op);
            var waiting = new CollaborativeBuffer(
                ReplicaId, Text, witnessed, Version, DefaultLineEnding, Fragments,
                _nextLocalSeq, _replicaIndex, _undoGroupRanges, _undoCounters, _localUndoSelections,
                _localUndoStack, _localRedoStack, _appliedDeletes, queued);
            return (waiting, ChangeSet.Identity(Text.ByteLength));
        }

        CollaborativeBuffer step = ApplyCausallyReady(op, out ChangeSet totalDelta);

        bool progressed = true;
        while (progressed && !step._pendingCausalOps.IsEmpty)
        {
            progressed = false;
            var remaining = ImmutableList.CreateBuilder<CrdtOperation>();

            foreach (CrdtOperation pending in step._pendingCausalOps)
            {
                if (step.IsDuplicate(pending))
                {
                    progressed = true;
                    continue;
                }

                if (step.IsCausallyReady(pending))
                {
                    step = step.ApplyCausallyReady(pending, out ChangeSet subDelta);
                    totalDelta = totalDelta.Compose(subDelta);
                    progressed = true;
                }
                else
                {
                    remaining.Add(pending);
                }
            }

            if (progressed)
            {
                step = new CollaborativeBuffer(
                    step.ReplicaId, step.Text, step.Clock, step.Version, step.DefaultLineEnding,
                    step.Fragments, step._nextLocalSeq, step._replicaIndex, step._undoGroupRanges,
                    step._undoCounters, step._localUndoSelections, step._localUndoStack, step._localRedoStack,
                    step._appliedDeletes, remaining.ToImmutable());
            }
        }

        return (step, totalDelta);
    }

    private bool IsDuplicate(CrdtOperation op) => op.Value switch
    {
        CrdtInsert ins => Version.GetObserved(ins.Id.Replica) >= ins.StartSeq + ins.Text.ByteLength.Value,
        CrdtDelete del => _appliedDeletes.Contains(del.Id),
        CrdtUndoToggle tog => GetUndoCounter(tog.TargetUndoGroup) >= tog.Counter,
        _ => throw new ArgumentOutOfRangeException(nameof(op))
    };

    private bool IsCausallyReady(CrdtOperation op) => op.Value switch
    {
        CrdtInsert ins =>
            Version.GetObserved(ins.Id.Replica) == ins.StartSeq &&
            Version.Contains(ins.Parent),
        CrdtDelete del =>
            del.Targets.All(Version.ContainsRange),
        CrdtUndoToggle => true,
        _ => throw new ArgumentOutOfRangeException(nameof(op))
    };

    private static OperationId GetOpId(CrdtOperation op) => op.Value switch
    {
        CrdtInsert i => i.Id,
        CrdtDelete d => d.Id,
        CrdtUndoToggle u => u.Id,
        _ => throw new ArgumentOutOfRangeException(nameof(op))
    };

    private CollaborativeBuffer ApplyCausallyReady(CrdtOperation op, out ChangeSet visibleDelta) => op.Value switch
    {
        CrdtInsert ins => ApplyReadyInsert(ins, isLocalAuthor: false, out visibleDelta),
        CrdtDelete del => ApplyReadyDelete(del, out visibleDelta),
        CrdtUndoToggle tog => ApplyUndoToggle(tog, out visibleDelta),
        _ => throw new ArgumentOutOfRangeException(nameof(op))
    };

    private (LogicalId Parent, FugueSide Side) ChooseLocalFugueOrigin(ByteOffset visibleOffset)
    {
        if (Fragments.IsEmpty)
            return (LogicalId.Root, FugueSide.Right);

        int totalSplitOffset;
        LogicalId leftNeighbor;

        if (visibleOffset.Value == 0)
        {
            leftNeighbor = LogicalId.Root;
            totalSplitOffset = 0;
        }
        else
        {
            Fragments.TrySeekClamped<VisibleByteDimension, ByteOffset>(visibleOffset - 1, Affinity.Forward, out FragmentSummary prefix, out CrdtFragment frag);
            int local = (visibleOffset.Value - 1) - prefix.VisibleBytes;
            leftNeighbor = new LogicalId(frag.Id.Replica, frag.StartSeq + local);
            totalSplitOffset = prefix.TotalBytes + local + 1;
        }

        if (totalSplitOffset >= Fragments.Summary.TotalBytes)
            return (leftNeighbor, FugueSide.Right);

        Fragments.TrySeekClamped<TotalByteDimension, ByteOffset>(new ByteOffset(totalSplitOffset), Affinity.Forward, out FragmentSummary nextPrefix, out CrdtFragment nextFrag);
        int nextLocal = totalSplitOffset - nextPrefix.TotalBytes;
        LogicalId nextElement = new(nextFrag.Id.Replica, nextFrag.StartSeq + nextLocal);

        return IsInRightSubtreeOf(nextElement, leftNeighbor)
            ? (nextElement, FugueSide.Left)
            : (leftNeighbor, FugueSide.Right);
    }

    private bool IsInRightSubtreeOf(LogicalId candidate, LogicalId ancestor)
    {
        if (ancestor.IsRoot)
            return !candidate.IsRoot;

        LogicalId cursor = candidate;
        while (!cursor.IsRoot)
        {
            var (parent, side) = GetParentAndSide(cursor);
            if (parent == ancestor)
                return side == FugueSide.Right;
            cursor = parent;
        }
        return false;
    }

    private (LogicalId Parent, FugueSide Side) GetParentAndSide(LogicalId id)
    {
        if (!TryLocateLogicalId(id, out Locator loc, out int intra))
            return (LogicalId.Root, FugueSide.Right);

        Fragments.TrySeekClamped<LocatorDimension, Locator>(loc, Affinity.Backward, out _, out CrdtFragment frag);
        return intra == 0
            ? (frag.Parent, frag.Side)
            : (new LogicalId(frag.Id.Replica, frag.StartSeq + intra - 1), FugueSide.Right);
    }

    private CollaborativeBuffer ApplyReadyInsert(
        CrdtInsert ins,
        bool isLocalAuthor,
        out ChangeSet visibleDelta)
    {
        LamportClock nextClock = isLocalAuthor ? ins.Id.Clock : Clock.Witness(ins.Id.Clock);
        Rope cleanText = ins.Text;
        if (cleanText.IsEmpty)
        {
            visibleDelta = ChangeSet.Identity(Text.ByteLength);
            return this;
        }

        CollaborativeBuffer working = EnsureSplitAfterParentIfNeeded(ins.Parent, ins.Side);
        int insertTotalByteOffset = working.ComputeFugueInsertTotalOffset(ins.Parent, ins.Side, ins.Id);
        var (leftTree, rightTree, newFragLocator, updatedIndex) = working.SplitFragmentsForInsertAt(insertTotalByteOffset);

        bool isVisible = !working.IsUndoGroupUndone(ins.UndoGroup);
        var newFrag = new CrdtFragment(
            Locator: newFragLocator,
            Id: ins.Id,
            StartSeq: ins.StartSeq,
            Text: cleanText,
            Parent: ins.Parent,
            Side: ins.Side,
            InsertUndoGroup: ins.UndoGroup,
            DeleteUndoGroups: UndoGroupSet.Empty,
            IsVisible: isVisible);

        var mergedFragments = SumTree<CrdtFragment, FragmentSummary>.Concat(
            SumTree<CrdtFragment, FragmentSummary>.Concat(leftTree, SumTree<CrdtFragment, FragmentSummary>.FromItem(newFrag)),
            rightTree);

        int len = cleanText.ByteLength.Value;
        updatedIndex = AddIndexedSegment(
            updatedIndex,
            ins.Id.Replica,
            new IndexedSegment(ins.StartSeq, len, newFragLocator));

        var insertedRange = new LogicalRange(ins.Id.Replica, new Interval<int>(ins.StartSeq, ins.StartSeq + len));
        ImmutableDictionary<OperationId, ImmutableList<LogicalRange>> nextUndoRanges = AddUndoGroupRange(
            working._undoGroupRanges,
            ins.UndoGroup,
            insertedRange);

        ByteOffset visibleInsertPos = new(leftTree.Summary.VisibleBytes);
        Rope nextText = working.Text;
        if (isVisible)
        {
            visibleDelta = ChangeSet.Single(
                working.Text.ByteLength,
                new Splice(visibleInsertPos, Rope.Empty, cleanText));
            nextText = visibleDelta.Apply(working.Text);
        }
        else
        {
            visibleDelta = ChangeSet.Identity(working.Text.ByteLength);
        }

        int nextLocal = ins.Id.Replica == ReplicaId
            ? Math.Max(working._nextLocalSeq, ins.StartSeq + len)
            : working._nextLocalSeq;

        VersionVector nextVersion = working.Version.WithObserved(ins.Id.Replica, ins.StartSeq + len);

        return new CollaborativeBuffer(
            working.ReplicaId,
            nextText,
            nextClock,
            nextVersion,
            working.DefaultLineEnding,
            mergedFragments,
            nextLocal,
            updatedIndex,
            nextUndoRanges,
            working._undoCounters,
            working._localUndoSelections,
            working._localUndoStack,
            working._localRedoStack,
            working._appliedDeletes,
            working._pendingCausalOps);
    }

    private int ComputeFugueInsertTotalOffset(LogicalId parent, FugueSide side, OperationId newOpId)
    {
        if (Fragments.IsEmpty)
            return 0;

        if (side == FugueSide.Right)
        {
            int startScanTotal = 0;
            if (!parent.IsRoot)
            {
                if (!TryLocateLogicalId(parent, out Locator pLoc, out int pIntra))
                    return Fragments.Summary.TotalBytes;

                Fragments.TrySeekClamped<LocatorDimension, Locator>(pLoc, Affinity.Backward, out FragmentSummary pPrefix, out _);
                startScanTotal = pPrefix.TotalBytes + pIntra + 1;
            }

            int cursorTotal = startScanTotal;
            int totalLen = Fragments.Summary.TotalBytes;
            bool skippingCurrentRightChildSubtree = false;
            LogicalId activeRightChildRoot = LogicalId.Root;

            while (cursorTotal < totalLen)
            {
                Fragments.TrySeekClamped<TotalByteDimension, ByteOffset>(new ByteOffset(cursorTotal), Affinity.Forward, out FragmentSummary prefix, out CrdtFragment frag);
                int local = cursorTotal - prefix.TotalBytes;
                LogicalId elemId = new(frag.Id.Replica, frag.StartSeq + local);

                if (!IsInRightSubtreeOf(elemId, parent))
                    break;

                var (directChildId, directChildOpId) = FindDirectChildOfParent(elemId, parent);

                if (skippingCurrentRightChildSubtree && directChildId == activeRightChildRoot)
                {
                    cursorTotal += local == 0 ? frag.Length : (frag.Length - local);
                    continue;
                }

                if (directChildOpId < newOpId)
                {
                    skippingCurrentRightChildSubtree = true;
                    activeRightChildRoot = directChildId;
                    cursorTotal += frag.Length - local;
                }
                else
                {
                    break;
                }
            }

            return cursorTotal;
        }
        else
        {
            if (!TryLocateLogicalId(parent, out Locator pLoc, out int pIntra))
                return 0;

            Fragments.TrySeekClamped<LocatorDimension, Locator>(pLoc, Affinity.Backward, out FragmentSummary pPrefix, out _);
            int parentTotalOffset = pPrefix.TotalBytes + pIntra;

            int insertPos = parentTotalOffset;
            while (insertPos > 0)
            {
                int probe = insertPos - 1;
                Fragments.TrySeekClamped<TotalByteDimension, ByteOffset>(new ByteOffset(probe), Affinity.Forward, out FragmentSummary prefix, out CrdtFragment frag);
                int local = probe - prefix.TotalBytes;
                LogicalId elemId = new(frag.Id.Replica, frag.StartSeq + local);

                if (!IsInLeftSubtreeOf(elemId, parent))
                    break;

                var (_, directLeftChildOpId) = FindDirectChildOfParent(elemId, parent);
                if (directLeftChildOpId > newOpId)
                {
                    insertPos = local > 0 && IsInLeftSubtreeOf(new LogicalId(frag.Id.Replica, frag.StartSeq), parent) &&
                                FindDirectChildOfParent(new LogicalId(frag.Id.Replica, frag.StartSeq), parent).OpId > newOpId
                        ? prefix.TotalBytes
                        : probe;
                }
                else
                {
                    break;
                }
            }

            return insertPos;
        }
    }

    private bool IsInLeftSubtreeOf(LogicalId candidate, LogicalId ancestor)
    {
        if (ancestor.IsRoot || candidate.IsRoot)
            return false;

        LogicalId cursor = candidate;
        while (!cursor.IsRoot)
        {
            var (parent, side) = GetParentAndSide(cursor);
            if (parent == ancestor)
                return side == FugueSide.Left;
            cursor = parent;
        }
        return false;
    }

    private (LogicalId ChildId, OperationId OpId) FindDirectChildOfParent(LogicalId descendant, LogicalId targetParent)
    {
        LogicalId cursor = descendant;
        while (true)
        {
            if (!TryLocateLogicalId(cursor, out Locator loc, out int intra))
                return (cursor, OperationId.Root);

            Fragments.TrySeekClamped<LocatorDimension, Locator>(loc, Affinity.Backward, out _, out CrdtFragment frag);
            LogicalId parent = intra == 0
                ? frag.Parent
                : new LogicalId(frag.Id.Replica, frag.StartSeq + intra - 1);

            if (parent == targetParent)
                return (cursor, frag.Id);

            cursor = parent;
        }
    }

    private CollaborativeBuffer EnsureSplitAfterParentIfNeeded(LogicalId parent, FugueSide side)
    {
        if (parent.IsRoot || !TryLocateLogicalId(parent, out Locator loc, out int intra))
            return this;

        Fragments.TrySeekClamped<LocatorDimension, Locator>(loc, Affinity.Backward, out FragmentSummary prefix, out CrdtFragment frag);
        if (side == FugueSide.Left && intra > 0)
            return SplitFragmentAtTotalOffsetOnly(prefix.TotalBytes + intra);
        if (side == FugueSide.Right && intra + 1 < frag.Length)
            return SplitFragmentAtTotalOffsetOnly(prefix.TotalBytes + intra + 1);

        return this;
    }

    private CollaborativeBuffer SplitFragmentAtTotalOffsetOnly(int totalByteOffset)
    {
        if (totalByteOffset <= 0 || totalByteOffset >= Fragments.Summary.TotalBytes)
            return this;

        Fragments.TrySeekClamped<TotalByteDimension, ByteOffset>(new ByteOffset(totalByteOffset), Affinity.Forward, out FragmentSummary prefix, out CrdtFragment frag);
        int local = totalByteOffset - prefix.TotalBytes;
        if (local <= 0 || local >= frag.Length)
            return this;

        _ = SplitFragmentsForInsertAt(totalByteOffset, out var rebuilt, out var updatedIndex);
        return new CollaborativeBuffer(
            ReplicaId, Text, Clock, Version, DefaultLineEnding, rebuilt,
            _nextLocalSeq, updatedIndex, _undoGroupRanges, _undoCounters, _localUndoSelections,
            _localUndoStack, _localRedoStack, _appliedDeletes, _pendingCausalOps);
    }

    private (
        SumTree<CrdtFragment, FragmentSummary> Left,
        SumTree<CrdtFragment, FragmentSummary> Right,
        Locator NewMiddleLocator,
        ImmutableDictionary<ReplicaId, SumTree<IndexedSegment, SeqLengthSummary>> UpdatedIndex)
        SplitFragmentsForInsertAt(int totalByteOffset) =>
        SplitFragmentsForInsertAt(totalByteOffset, out _, out _);

    private (
        SumTree<CrdtFragment, FragmentSummary> Left,
        SumTree<CrdtFragment, FragmentSummary> Right,
        Locator NewMiddleLocator,
        ImmutableDictionary<ReplicaId, SumTree<IndexedSegment, SeqLengthSummary>> UpdatedIndex)
        SplitFragmentsForInsertAt(
            int totalByteOffset,
            out SumTree<CrdtFragment, FragmentSummary> rejoinedWithoutMiddle,
            out ImmutableDictionary<ReplicaId, SumTree<IndexedSegment, SeqLengthSummary>> updatedIndexOut)
    {
        updatedIndexOut = _replicaIndex;

        if (Fragments.IsEmpty)
        {
            rejoinedWithoutMiddle = SumTree<CrdtFragment, FragmentSummary>.Empty;
            return (rejoinedWithoutMiddle, rejoinedWithoutMiddle, Locator.Between(Locator.Min, Locator.Max), updatedIndexOut);
        }

        if (totalByteOffset <= 0)
        {
            Locator firstLoc = FirstLocator(Fragments);
            Locator midLoc = Locator.Between(Locator.Min, firstLoc);
            rejoinedWithoutMiddle = Fragments;
            return (SumTree<CrdtFragment, FragmentSummary>.Empty, Fragments, midLoc, updatedIndexOut);
        }

        if (totalByteOffset >= Fragments.Summary.TotalBytes)
        {
            Locator lastLoc = Fragments.Summary.MaxLocator;
            Locator midLoc = Locator.Between(lastLoc, Locator.Max);
            rejoinedWithoutMiddle = Fragments;
            return (Fragments, SumTree<CrdtFragment, FragmentSummary>.Empty, midLoc, updatedIndexOut);
        }

        Fragments.TrySeekClamped<TotalByteDimension, ByteOffset>(new ByteOffset(totalByteOffset), Affinity.Forward, out FragmentSummary rightPrefix, out CrdtFragment rightFrag);
        int localInRight = totalByteOffset - rightPrefix.TotalBytes;

        if (localInRight == 0)
        {
            Fragments.TrySeekClamped<TotalByteDimension, ByteOffset>(new ByteOffset(totalByteOffset - 1), Affinity.Forward, out _, out CrdtFragment leftFrag);
            Locator midLoc = Locator.Between(leftFrag.Locator, rightFrag.Locator);

            var (lTree, rTree) = Fragments.Split<TotalByteDimension, ByteOffset>(
                new ByteOffset(totalByteOffset),
                Affinity.Forward,
                static (item, _) => ItemSplit<CrdtFragment>.RightOnly(item));

            rejoinedWithoutMiddle = Fragments;
            return (lTree, rTree, midLoc, updatedIndexOut);
        }

        Locator fragLoc = rightFrag.Locator;
        int afterOriginalTotal = rightPrefix.TotalBytes + rightFrag.Length;
        Locator upperBound;
        if (afterOriginalTotal < Fragments.Summary.TotalBytes)
        {
            Fragments.TrySeekClamped<TotalByteDimension, ByteOffset>(new ByteOffset(afterOriginalTotal), Affinity.Forward, out _, out CrdtFragment afterFrag);
            upperBound = afterFrag.Locator;
        }
        else
        {
            upperBound = Locator.Max;
        }

        Locator rightPartLocator = Locator.Between(fragLoc, upperBound);
        Locator middleInsertLocator = Locator.Between(fragLoc, rightPartLocator);

        var (splitLeftFrag, splitRightFrag) = rightFrag.SplitAt(localInRight, rightPartLocator);

        int capturedTarget = totalByteOffset;
        var (leftSplitTree, rightSplitTree) = Fragments.Split<TotalByteDimension, ByteOffset>(
            new ByteOffset(totalByteOffset),
            Affinity.Forward,
            (item, prefix) =>
            {
                int splitAt = capturedTarget - prefix.TotalBytes;
                if (splitAt <= 0)
                    return ItemSplit<CrdtFragment>.RightOnly(item);
                if (splitAt >= item.Length)
                    return ItemSplit<CrdtFragment>.LeftOnly(item);

                return ItemSplit<CrdtFragment>.Both(splitLeftFrag, splitRightFrag);
            });

        updatedIndexOut = SplitIndexedSegment(
            updatedIndexOut,
            rightFrag.Id.Replica,
            rightFrag.StartSeq,
            localInRight,
            fragLoc,
            rightPartLocator);

        rejoinedWithoutMiddle = SumTree<CrdtFragment, FragmentSummary>.Concat(leftSplitTree, rightSplitTree);
        return (leftSplitTree, rightSplitTree, middleInsertLocator, updatedIndexOut);
    }

    private CollaborativeBuffer ApplyReadyDelete(CrdtDelete del, out ChangeSet visibleDelta)
    {
        LamportClock nextClock = del.Id.Replica == ReplicaId && del.Id.Clock > Clock
            ? del.Id.Clock
            : Clock.Witness(del.Id.Clock);

        CollaborativeBuffer working = this;
        var splices = new List<Splice>();
        ImmutableDictionary<OperationId, ImmutableList<LogicalRange>> nextUndoRanges = _undoGroupRanges;

        foreach (LogicalRange target in del.Targets)
        {
            if (target.Length <= 0)
                continue;

            nextUndoRanges = AddUndoGroupRange(nextUndoRanges, del.UndoGroup, target);
            working = working.EnsureLogicalRangeBoundariesSplit(target);
            working = working.TagDeletedRange(target, del.UndoGroup, splices);
        }

        visibleDelta = ComputeSequentialDeleteChangeSet(Text, splices);

        return new CollaborativeBuffer(
            working.ReplicaId,
            working.Text,
            nextClock,
            working.Version,
            working.DefaultLineEnding,
            working.Fragments,
            working._nextLocalSeq,
            working._replicaIndex,
            nextUndoRanges,
            working._undoCounters,
            working._localUndoSelections,
            working._localUndoStack,
            working._localRedoStack,
            working._appliedDeletes.Add(del.Id),
            working._pendingCausalOps);
    }

    private CollaborativeBuffer EnsureLogicalRangeBoundariesSplit(LogicalRange range)
    {
        CollaborativeBuffer current = this;

        if (current.TryLocateLogicalId(new LogicalId(range.Replica, range.SeqSpan.Start), out Locator startLoc, out int startIntra) &&
            startIntra > 0)
        {
            current.Fragments.TrySeekClamped<LocatorDimension, Locator>(startLoc, Affinity.Backward, out FragmentSummary prefix, out _);
            current = current.SplitFragmentAtTotalOffsetOnly(prefix.TotalBytes + startIntra);
        }

        if (range.SeqSpan.End < current.Version.GetObserved(range.Replica) &&
            current.TryLocateLogicalId(new LogicalId(range.Replica, range.SeqSpan.End), out Locator endLoc, out int endIntra) &&
            endIntra > 0)
        {
            current.Fragments.TrySeekClamped<LocatorDimension, Locator>(endLoc, Affinity.Backward, out FragmentSummary prefix, out _);
            current = current.SplitFragmentAtTotalOffsetOnly(prefix.TotalBytes + endIntra);
        }

        return current;
    }

    private CollaborativeBuffer TagDeletedRange(
        LogicalRange range,
        OperationId deleteUndoGroup,
        List<Splice> recordedStepChanges)
    {
        if (!_replicaIndex.TryGetValue(range.Replica, out SumTree<IndexedSegment, SeqLengthSummary>? segTree) || segTree.IsEmpty)
            return this;

        CollaborativeBuffer current = this;
        var targetLocators = new List<Locator>();

        foreach (var (prefix, seg) in segTree.EnumerateFrom<SeqOffsetDimension, ByteOffset>(new ByteOffset(range.SeqSpan.Start), Affinity.Forward))
        {
            if (prefix.SeqBytes >= range.SeqSpan.End)
                break;
            if (seg.StartSeq + seg.Length > range.SeqSpan.Start)
                targetLocators.Add(seg.Locator);
        }

        foreach (Locator loc in targetLocators)
        {
            current = current.UpdateFragmentByLocator(
                loc,
                frag =>
                {
                    UndoGroupSet nextDeletes = frag.DeleteUndoGroups.Add(deleteUndoGroup);
                    bool nextVisible = current.ComputeVisibility(frag.InsertUndoGroup, nextDeletes);
                    return frag with
                    {
                        DeleteUndoGroups = nextDeletes,
                        IsVisible = nextVisible
                    };
                },
                out bool hasSplice,
                out Splice stepSplice);

            if (hasSplice)
                recordedStepChanges.Add(stepSplice);
        }

        return current;
    }

    private CollaborativeBuffer ApplyUndoToggle(CrdtUndoToggle tog, out ChangeSet visibleDelta)
    {
        LamportClock nextClock = tog.Id.Replica == ReplicaId && tog.Id.Clock > Clock
            ? tog.Id.Clock
            : Clock.Witness(tog.Id.Clock);

        int prevCounter = GetUndoCounter(tog.TargetUndoGroup);
        if (tog.Counter <= prevCounter)
        {
            visibleDelta = ChangeSet.Identity(Text.ByteLength);
            return new CollaborativeBuffer(
                ReplicaId, Text, nextClock, Version, DefaultLineEnding, Fragments,
                _nextLocalSeq, _replicaIndex, _undoGroupRanges, _undoCounters, _localUndoSelections,
                _localUndoStack, _localRedoStack, _appliedDeletes, _pendingCausalOps);
        }

        ImmutableDictionary<OperationId, int> nextCounters = _undoCounters.SetItem(tog.TargetUndoGroup, tog.Counter);
        var updated = new CollaborativeBuffer(
            ReplicaId, Text, nextClock, Version, DefaultLineEnding, Fragments,
            _nextLocalSeq, _replicaIndex, _undoGroupRanges, nextCounters, _localUndoSelections,
            _localUndoStack, _localRedoStack, _appliedDeletes, _pendingCausalOps);

        if (!updated._undoGroupRanges.TryGetValue(tog.TargetUndoGroup, out ImmutableList<LogicalRange>? touchedRanges) ||
            touchedRanges.IsEmpty)
        {
            visibleDelta = ChangeSet.Identity(Text.ByteLength);
            return updated;
        }

        var candidateLocators = new SortedSet<Locator>();
        foreach (LogicalRange range in touchedRanges)
        {
            if (!updated._replicaIndex.TryGetValue(range.Replica, out SumTree<IndexedSegment, SeqLengthSummary>? segTree) || segTree.IsEmpty)
                continue;

            foreach (var (prefix, seg) in segTree.EnumerateFrom<SeqOffsetDimension, ByteOffset>(new ByteOffset(range.SeqSpan.Start), Affinity.Forward))
            {
                if (prefix.SeqBytes >= range.SeqSpan.End)
                    break;
                if (seg.StartSeq + seg.Length > range.SeqSpan.Start)
                    candidateLocators.Add(seg.Locator);
            }
        }

        ChangeSet composed = ChangeSet.Identity(Text.ByteLength);
        foreach (Locator loc in candidateLocators)
        {
            Rope before = updated.Text;
            updated = updated.UpdateFragmentByLocator(
                loc,
                frag => frag with { IsVisible = updated.ComputeVisibility(frag.InsertUndoGroup, frag.DeleteUndoGroups) },
                out bool hasSplice,
                out Splice stepSplice);

            if (hasSplice)
                composed = composed.Compose(ChangeSet.Single(before.ByteLength, stepSplice));
        }

        visibleDelta = composed;
        return updated;
    }

    private CollaborativeBuffer UpdateFragmentByLocator(
        Locator targetLocator,
        Func<CrdtFragment, CrdtFragment> transform,
        out bool hasVisibleSplice,
        out Splice visibleSplice)
    {
        Fragments.TrySeekClamped<LocatorDimension, Locator>(targetLocator, Affinity.Backward, out _, out CrdtFragment oldFrag);
        CrdtFragment newFrag = transform(oldFrag);

        if (ReferenceEquals(oldFrag, newFrag) ||
            (oldFrag.IsVisible == newFrag.IsVisible && oldFrag.DeleteUndoGroups == newFrag.DeleteUndoGroups))
        {
            hasVisibleSplice = false;
            visibleSplice = default;
            return this;
        }

        var (leftPart, rest) = Fragments.Split<LocatorDimension, Locator>(
            targetLocator,
            Affinity.Backward,
            static (item, _) => ItemSplit<CrdtFragment>.RightOnly(item));

        var (_, rightPart) = rest.Split<TotalByteDimension, ByteOffset>(
            new ByteOffset(oldFrag.Length),
            Affinity.Backward,
            static (item, _) => ItemSplit<CrdtFragment>.LeftOnly(item));

        var nextFragments = SumTree<CrdtFragment, FragmentSummary>.Concat(
            SumTree<CrdtFragment, FragmentSummary>.Concat(leftPart, SumTree<CrdtFragment, FragmentSummary>.FromItem(newFrag)),
            rightPart);

        ByteOffset visPos = new(leftPart.Summary.VisibleBytes);
        Rope nextText = Text;
        hasVisibleSplice = false;
        visibleSplice = default;

        if (oldFrag.IsVisible && !newFrag.IsVisible)
        {
            visibleSplice = new Splice(visPos, oldFrag.Text, Rope.Empty);
            hasVisibleSplice = true;
            nextText = nextText.Replace(new Interval<ByteOffset>(visPos, visPos + oldFrag.Text.ByteLength), Rope.Empty);
        }
        else if (!oldFrag.IsVisible && newFrag.IsVisible)
        {
            visibleSplice = new Splice(visPos, Rope.Empty, newFrag.Text);
            hasVisibleSplice = true;
            nextText = nextText.Replace(Interval<ByteOffset>.EmptyAt(visPos), newFrag.Text);
        }

        return new CollaborativeBuffer(
            ReplicaId, nextText, Clock, Version, DefaultLineEnding, nextFragments,
            _nextLocalSeq, _replicaIndex, _undoGroupRanges, _undoCounters, _localUndoSelections,
            _localUndoStack, _localRedoStack, _appliedDeletes, _pendingCausalOps);
    }

    private static ChangeSet ComputeSequentialDeleteChangeSet(Rope initialText, List<Splice> stepSplices)
    {
        if (stepSplices.Count == 0)
            return ChangeSet.Identity(initialText.ByteLength);

        ChangeSet acc = ChangeSet.Identity(initialText.ByteLength);
        ByteOffset curLen = initialText.ByteLength;

        foreach (Splice sp in stepSplices)
        {
            var single = ChangeSet.Single(curLen, sp);
            acc = acc.Compose(single);
            curLen += sp.ByteDelta;
        }

        return acc;
    }

    private ImmutableArray<LogicalRange> CollectVisibleLogicalRanges(Interval<ByteOffset> visibleSpan)
    {
        if (visibleSpan.IsEmpty)
            return [];

        var ranges = ImmutableArray.CreateBuilder<LogicalRange>();
        int remaining = visibleSpan.End - visibleSpan.Start;
        int curVis = visibleSpan.Start.Value;

        while (remaining > 0)
        {
            Fragments.TrySeekClamped<VisibleByteDimension, ByteOffset>(new ByteOffset(curVis), Affinity.Forward, out FragmentSummary prefix, out CrdtFragment frag);
            int localStart = curVis - prefix.VisibleBytes;
            int take = Math.Min(remaining, frag.Length - localStart);

            var newRange = new LogicalRange(
                frag.Id.Replica,
                new Interval<int>(frag.StartSeq + localStart, frag.StartSeq + localStart + take));

            if (ranges.Count > 0 &&
                ranges[^1].Replica == newRange.Replica &&
                ranges[^1].SeqSpan.End == newRange.SeqSpan.Start)
            {
                LogicalRange prev = ranges[^1];
                ranges[^1] = new LogicalRange(prev.Replica, new Interval<int>(prev.SeqSpan.Start, newRange.SeqSpan.End));
            }
            else
            {
                ranges.Add(newRange);
            }

            curVis += take;
            remaining -= take;
        }

        return ranges.ToImmutable();
    }

    private bool ComputeVisibility(OperationId insertGroup, UndoGroupSet deleteGroups) =>
        !IsUndoGroupUndone(insertGroup) && !deleteGroups.AnyActive(this);

    private bool TryLocateLogicalId(LogicalId id, out Locator locator, out int intraOffset)
    {
        if (!_replicaIndex.TryGetValue(id.Replica, out SumTree<IndexedSegment, SeqLengthSummary>? segTree) ||
            segTree.IsEmpty ||
            (uint)id.SeqOffset >= (uint)segTree.Summary.SeqBytes)
        {
            locator = default;
            intraOffset = 0;
            return false;
        }

        segTree.TrySeekClamped<SeqOffsetDimension, ByteOffset>(new ByteOffset(id.SeqOffset), Affinity.Forward, out SeqLengthSummary prefix, out IndexedSegment seg);
        locator = seg.Locator;
        intraOffset = id.SeqOffset - prefix.SeqBytes;
        return true;
    }

    private static Locator FirstLocator(SumTree<CrdtFragment, FragmentSummary> tree)
    {
        foreach (CrdtFragment item in tree)
            return item.Locator;
        return Locator.Max;
    }

    private static ImmutableDictionary<OperationId, ImmutableList<LogicalRange>> AddUndoGroupRange(
        ImmutableDictionary<OperationId, ImmutableList<LogicalRange>> dict,
        OperationId group,
        LogicalRange range) =>
        !dict.TryGetValue(group, out ImmutableList<LogicalRange>? list) || list.IsEmpty
            ? dict.SetItem(group, [range])
            : dict.SetItem(group, list.Add(range));

    private static ImmutableDictionary<ReplicaId, SumTree<IndexedSegment, SeqLengthSummary>> AddIndexedSegment(
        ImmutableDictionary<ReplicaId, SumTree<IndexedSegment, SeqLengthSummary>> dict,
        ReplicaId replica,
        IndexedSegment segment) =>
        !dict.TryGetValue(replica, out SumTree<IndexedSegment, SeqLengthSummary>? tree) || tree.IsEmpty
            ? dict.SetItem(replica, SumTree<IndexedSegment, SeqLengthSummary>.FromItem(segment))
            : dict.SetItem(replica, tree.Append(segment));

    private static ImmutableDictionary<ReplicaId, SumTree<IndexedSegment, SeqLengthSummary>> SplitIndexedSegment(
        ImmutableDictionary<ReplicaId, SumTree<IndexedSegment, SeqLengthSummary>> dict,
        ReplicaId replica,
        int originalStartSeq,
        int splitOffset,
        Locator leftLocator,
        Locator rightLocator)
    {
        SumTree<IndexedSegment, SeqLengthSummary> tree = dict[replica];
        int splitSeqTarget = originalStartSeq + splitOffset;

        var (leftTree, rightTree) = tree.Split<SeqOffsetDimension, ByteOffset>(
            new ByteOffset(splitSeqTarget),
            Affinity.Forward,
            (seg, prefix) =>
            {
                int local = splitSeqTarget - prefix.SeqBytes;
                if (local <= 0)
                    return ItemSplit<IndexedSegment>.RightOnly(seg);
                if (local >= seg.Length)
                    return ItemSplit<IndexedSegment>.LeftOnly(seg);

                return ItemSplit<IndexedSegment>.Both(
                    new IndexedSegment(seg.StartSeq, local, leftLocator),
                    new IndexedSegment(seg.StartSeq + local, seg.Length - local, rightLocator));
            });

        return dict.SetItem(replica, SumTree<IndexedSegment, SeqLengthSummary>.Concat(leftTree, rightTree));
    }
}
