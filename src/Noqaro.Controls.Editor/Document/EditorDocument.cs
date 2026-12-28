using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using Avalonia.Threading;
using Generator.Equals;
using Noqaro.Text;
using R3;

namespace Noqaro.Controls.Editor;

public readonly record struct DocumentVersion(Guid DocumentId, long Revision);

/// <summary>
/// Snapshot-bound decoration batch created via <see cref="DocumentSnapshot.Bind{T}(ImmutableArray{T})"/>.
/// </summary>
public readonly struct VersionedBatch<T>
{
    public DocumentSnapshot Basis { get; }
    public ImmutableArray<T> Items { get; }

    internal VersionedBatch(DocumentSnapshot basis, ImmutableArray<T> items)
    {
        Basis = basis;
        Items = items.IsDefault ? [] : items;
    }

    public bool IsEmpty => Items.IsDefaultOrEmpty;
}

public sealed record DecorationLayer<TAnnotation, TPayload>(
    LayerKey<TAnnotation> Key,
    MarkerTree<TPayload> Tree);

/// <summary>
/// Immutable versioned document snapshot containing text and decoration layers.
/// </summary>
[Equatable]
public sealed partial record DocumentSnapshot(
    DocumentVersion Version,
    [property: ReferenceEquality] CollaborativeBuffer Buffer,
    [property: OrderedEquality] ImmutableArray<DecorationLayer<StyleSpan, StylePayload>> StyleLayers,
    [property: OrderedEquality] ImmutableArray<DecorationLayer<DiagnosticSpan, DiagnosticPayload>> DiagnosticLayers,
    [property: ReferenceEquality] MarkerTree<FoldPayload> FoldRegions,
    [property: ReferenceEquality] MarkerTree<InlayHintPayload> InlayHints,
    [property: ReferenceEquality] MarkerTree<CodeLensPayload> CodeLenses,
    long DecorationRevision = 0)
{
    public Rope Text => Buffer.Text;

    [OverloadResolutionPriority(1)]
    public VersionedBatch<T> Bind<T>(ImmutableArray<T> items) => new(this, items);

    public VersionedBatch<T> Bind<T>(ReadOnlySpan<T> items) => new(this, [.. items]);

    internal DocumentSnapshot AdvanceText(DocumentVersion nextVersion, CollaborativeBuffer nextBuffer, ChangeSet visibleDelta)
    {
        if (visibleDelta.IsIdentity)
            return this with { Version = nextVersion, Buffer = nextBuffer };

        Rope nextText = nextBuffer.Text;
        var nextStyles = StyleLayers.IsEmpty
            ? StyleLayers
            : [.. StyleLayers.Select(layer => new DecorationLayer<StyleSpan, StylePayload>(
                layer.Key,
                layer.Tree.Map(visibleDelta, nextText)))];

        var nextDiagnostics = DiagnosticLayers.IsEmpty
            ? DiagnosticLayers
            : [.. DiagnosticLayers.Select(layer => new DecorationLayer<DiagnosticSpan, DiagnosticPayload>(
                layer.Key,
                layer.Tree.Map(visibleDelta, nextText)))];

        MarkerTree<FoldPayload> nextFolds = FoldRegions.IsEmpty
            ? FoldRegions
            : FoldRegions.Map(visibleDelta, nextText);

        MarkerTree<InlayHintPayload> nextInlays = InlayHints.IsEmpty
            ? InlayHints
            : InlayHints.Map(visibleDelta, nextText, static p => p.Affinity);

        MarkerTree<CodeLensPayload> nextLenses = CodeLenses.IsEmpty
            ? CodeLenses
            : CodeLenses.Map(visibleDelta, nextText, static _ => Affinity.Forward);

        return new DocumentSnapshot(
            nextVersion,
            nextBuffer,
            nextStyles,
            nextDiagnostics,
            nextFolds,
            nextInlays,
            nextLenses,
            DecorationRevision);
    }
}

public sealed record NoSessionOrigin
{
    public static NoSessionOrigin Instance { get; } = new();
}

public sealed record EditorSessionOrigin(Guid SessionId);

public union MutationOrigin(NoSessionOrigin, EditorSessionOrigin) : IEquatable<MutationOrigin>
{
    public static MutationOrigin External => NoSessionOrigin.Instance;
    public bool Equals(MutationOrigin other) => Equals(Value, other.Value);
    public override bool Equals(object? obj) => obj is MutationOrigin other && Equals(other);
    public override int GetHashCode() => Value?.GetHashCode() ?? 0;
    public static bool operator ==(MutationOrigin left, MutationOrigin right) => left.Equals(right);
    public static bool operator !=(MutationOrigin left, MutationOrigin right) => !left.Equals(right);
}

public sealed record DocumentTransition(
    DocumentSnapshot Previous,
    DocumentSnapshot Current,
    ChangeSet VisibleChanges,
    ImmutableArray<CrdtOperation> BroadcastOperations,
    MutationOrigin Origin,
    OperationId CommittedUndoGroup,
    bool HasUndoGroup,
    SelectionSet RestoredSelections,
    bool HasRestoredSelections,
    bool IsHistoryNavigation = false);

/// <summary>
/// Thread-safe reactive document store shared across one or more <see cref="EditorSession"/> instances.
/// </summary>
public sealed class EditorDocument : IDisposable
{
    private const int MaxChangeRingHistory = 64;

    private readonly record struct RevisionDelta(long FromRevision, long ToRevision, ChangeSet Delta);

    private readonly record struct PendingUiEvent(
        DocumentSnapshot? Snapshot,
        DocumentTransition? Transition,
        ImmutableArray<PeerPresence>? Peers);

    [ThreadStatic]
    private static EditorDocument? t_activeUiDrain;

    private readonly Lock _gate = new();
    private readonly SynchronizationContext? _uiContext;
    private readonly bool _usesAvaloniaUiThread;
    private readonly ReactiveProperty<DocumentSnapshot> _snapshot;
    private readonly ReactiveProperty<ImmutableArray<PeerPresence>> _peers = new([]);
    private readonly Subject<DocumentTransition> _transitions = new();
    private readonly Subject<Unit> _coalesceBreaks = new();
    private readonly Queue<RevisionDelta> _deltaRing = new(MaxChangeRingHistory);
    private readonly Queue<PendingUiEvent> _uiQueue = new();

    private DocumentSnapshot _current;
    private ImmutableArray<PeerPresence> _currentPeers = [];
    private long _revision;
    private bool _uiDrainScheduled;
    private bool _uiDrainingInline;
    private bool _disposed;

    public Guid Id { get; } = Guid.NewGuid();
    public ReadOnlyReactiveProperty<DocumentSnapshot> Snapshot => _snapshot;
    public ReadOnlyReactiveProperty<ImmutableArray<PeerPresence>> Peers => _peers;
    public Observable<DocumentTransition> Transitions => _transitions;
    public Observable<Unit> CoalesceBreaks => _coalesceBreaks;

    public DocumentSnapshot Current
    {
        get
        {
            lock (_gate)
                return _current;
        }
    }

    public EditorDocument(CollaborativeBuffer initialBuffer, SynchronizationContext? uiContext = null)
    {
        ArgumentNullException.ThrowIfNull(initialBuffer);

        if (uiContext is not null)
        {
            _uiContext = uiContext;
            _usesAvaloniaUiThread = uiContext is AvaloniaSynchronizationContext;
        }
        else if (SynchronizationContext.Current is AvaloniaSynchronizationContext avaloniaCtx)
        {
            _uiContext = avaloniaCtx;
            _usesAvaloniaUiThread = true;
        }

        _revision = 1;
        _current = new DocumentSnapshot(
            new DocumentVersion(Id, _revision),
            initialBuffer,
            StyleLayers: [],
            DiagnosticLayers: [],
            FoldRegions: MarkerTree<FoldPayload>.EmptyIntervals,
            InlayHints: MarkerTree<InlayHintPayload>.EmptyPoints,
            CodeLenses: MarkerTree<CodeLensPayload>.EmptyPoints);
        _snapshot = new ReactiveProperty<DocumentSnapshot>(_current);
    }

    public static EditorDocument Create(
        ReplicaId replicaId,
        Rope? initialText = null,
        LineEnding defaultLineEnding = LineEnding.Lf,
        SynchronizationContext? uiContext = null) =>
        new(CollaborativeBuffer.Create(replicaId, initialText, defaultLineEnding), uiContext);

    public bool IsOnUiThread =>
        _uiContext is null ||
        ReferenceEquals(t_activeUiDrain, this) ||
        (_usesAvaloniaUiThread && Dispatcher.UIThread.CheckAccess()) ||
        ReferenceEquals(SynchronizationContext.Current, _uiContext);

    public void PostToUi(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        if (_disposed)
            return;

        if (IsOnUiThread)
        {
            action();
            return;
        }

        _uiContext!.Post(state =>
        {
            if (_disposed)
                return;

            EditorDocument? prev = t_activeUiDrain;
            t_activeUiDrain = this;
            try
            {
                ((Action)state!)();
            }
            finally
            {
                t_activeUiDrain = prev;
            }
        }, action);
    }

    public Task FlushUiAsync(CancellationToken cancellationToken = default)
    {
        if (_disposed || IsOnUiThread)
            return Task.CompletedTask;

        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _uiContext!.Post(static s => ((TaskCompletionSource)s!).TrySetResult(), tcs);
        return tcs.Task.WaitAsync(cancellationToken);
    }

    public void BreakUndoCoalescing()
    {
        if (_disposed)
            return;

        PostToUi(() =>
        {
            if (!_disposed)
                _coalesceBreaks.OnNext(Unit.Default);
        });
    }

    public DocumentTransition Edit(ChangeSet changes) =>
        Edit(_ => changes, hasCoalesceGroup: false, OperationId.Root);

    public DocumentTransition Edit(ChangeSet changes, OperationId coalesceUndoGroup) =>
        Edit(_ => changes, hasCoalesceGroup: true, coalesceUndoGroup);

    public DocumentTransition Edit(Func<DocumentSnapshot, ChangeSet> buildChanges) =>
        Edit(buildChanges, hasCoalesceGroup: false, OperationId.Root);

    public DocumentTransition Edit(Func<DocumentSnapshot, ChangeSet> buildChanges, OperationId coalesceUndoGroup) =>
        Edit(buildChanges, hasCoalesceGroup: true, coalesceUndoGroup);

    private DocumentTransition Edit(
        Func<DocumentSnapshot, ChangeSet> buildChanges,
        bool hasCoalesceGroup,
        OperationId coalesceUndoGroup)
    {
        ArgumentNullException.ThrowIfNull(buildChanges);

        DocumentTransition transition;
        bool drainInline;
        bool schedulePost;

        lock (_gate)
        {
            DocumentSnapshot prev = _current;
            ChangeSet changes = buildChanges(prev);
            if (changes.IsIdentity)
                return CreateNoOpTransition(prev, MutationOrigin.External);

            BufferEditResult editResult = hasCoalesceGroup
                ? prev.Buffer.Edit(changes, coalesceUndoGroup)
                : prev.Buffer.Edit(changes);

            if (editResult.VisibleChanges.IsIdentity && editResult.BroadcastOperations.IsEmpty)
                return CreateNoOpTransition(prev, MutationOrigin.External);

            DocumentSnapshot next = AdvanceRevisionLocked(prev, editResult.Buffer, editResult.VisibleChanges);
            transition = new DocumentTransition(
                prev,
                next,
                editResult.VisibleChanges,
                editResult.BroadcastOperations,
                MutationOrigin.External,
                editResult.CommittedUndoGroup,
                editResult.HasUndoGroup,
                editResult.RestoredSelections,
                editResult.HasRestoredSelections);
            EnqueueUiEventLocked(new PendingUiEvent(next, transition, null), out drainInline, out schedulePost);
        }

        DispatchUiQueue(drainInline, schedulePost);
        return transition;
    }

    public DocumentTransition Undo() => UndoCore(MutationOrigin.External);
    public DocumentTransition Undo(MutationOrigin origin) => UndoCore(origin);

    private DocumentTransition UndoCore(MutationOrigin origin)
    {
        DocumentTransition transition;
        bool drainInline;
        bool schedulePost;

        lock (_gate)
        {
            DocumentSnapshot prev = _current;
            BufferEditResult undoResult = prev.Buffer.Undo();
            if (undoResult.BroadcastOperations.IsEmpty)
                return CreateNoOpTransition(prev, origin, isHistory: true);

            DocumentSnapshot next = AdvanceRevisionLocked(prev, undoResult.Buffer, undoResult.VisibleChanges);
            transition = new DocumentTransition(
                prev,
                next,
                undoResult.VisibleChanges,
                undoResult.BroadcastOperations,
                origin,
                undoResult.CommittedUndoGroup,
                undoResult.HasUndoGroup,
                undoResult.RestoredSelections,
                undoResult.HasRestoredSelections,
                IsHistoryNavigation: true);
            EnqueueUiEventLocked(new PendingUiEvent(next, transition, null), out drainInline, out schedulePost);
        }

        DispatchUiQueue(drainInline, schedulePost);
        return transition;
    }

    public DocumentTransition Redo() => RedoCore(MutationOrigin.External);
    public DocumentTransition Redo(MutationOrigin origin) => RedoCore(origin);

    private DocumentTransition RedoCore(MutationOrigin origin)
    {
        DocumentTransition transition;
        bool drainInline;
        bool schedulePost;

        lock (_gate)
        {
            DocumentSnapshot prev = _current;
            BufferEditResult redoResult = prev.Buffer.Redo();
            if (redoResult.BroadcastOperations.IsEmpty)
                return CreateNoOpTransition(prev, origin, isHistory: true);

            DocumentSnapshot next = AdvanceRevisionLocked(prev, redoResult.Buffer, redoResult.VisibleChanges);
            transition = new DocumentTransition(
                prev,
                next,
                redoResult.VisibleChanges,
                redoResult.BroadcastOperations,
                origin,
                redoResult.CommittedUndoGroup,
                redoResult.HasUndoGroup,
                redoResult.RestoredSelections,
                redoResult.HasRestoredSelections,
                IsHistoryNavigation: true);
            EnqueueUiEventLocked(new PendingUiEvent(next, transition, null), out drainInline, out schedulePost);
        }

        DispatchUiQueue(drainInline, schedulePost);
        return transition;
    }

    public DocumentTransition Reset(CollaborativeBuffer freshBuffer, ChangeSet visibleDelta)
    {
        ArgumentNullException.ThrowIfNull(freshBuffer);
        ArgumentNullException.ThrowIfNull(visibleDelta);

        DocumentTransition transition;
        bool drainInline;
        bool schedulePost;

        lock (_gate)
        {
            DocumentSnapshot prev = _current;
            _deltaRing.Clear();
            long nextRev = ++_revision;
            var next = new DocumentSnapshot(
                new DocumentVersion(Id, nextRev),
                freshBuffer,
                StyleLayers: [],
                DiagnosticLayers: [],
                FoldRegions: MarkerTree<FoldPayload>.EmptyIntervals,
                InlayHints: MarkerTree<InlayHintPayload>.EmptyPoints,
                CodeLenses: MarkerTree<CodeLensPayload>.EmptyPoints,
                DecorationRevision: prev.DecorationRevision + 1);
            _current = next;

            transition = new DocumentTransition(
                prev,
                next,
                visibleDelta,
                BroadcastOperations: [],
                MutationOrigin.External,
                OperationId.Root,
                HasUndoGroup: false,
                SelectionSet.Origin,
                HasRestoredSelections: false,
                IsHistoryNavigation: true);
            EnqueueUiEventLocked(new PendingUiEvent(next, transition, null), out drainInline, out schedulePost);
        }

        DispatchUiQueue(drainInline, schedulePost);
        return transition;
    }

    public DocumentTransition IntegrateRemote(ReadOnlySpan<CrdtOperation> operations)
    {
        DocumentTransition transition;
        bool drainInline;
        bool schedulePost;

        lock (_gate)
        {
            DocumentSnapshot prev = _current;
            var (nextBuffer, visibleDelta) = prev.Buffer.Integrate(operations);
            if (ReferenceEquals(nextBuffer, prev.Buffer))
                return CreateNoOpTransition(prev, MutationOrigin.External);

            DocumentSnapshot next = AdvanceRevisionLocked(prev, nextBuffer, visibleDelta);
            transition = new DocumentTransition(
                prev,
                next,
                visibleDelta,
                BroadcastOperations: [],
                MutationOrigin.External,
                OperationId.Root,
                HasUndoGroup: false,
                SelectionSet.Origin,
                HasRestoredSelections: false);
            EnqueueUiEventLocked(new PendingUiEvent(next, transition, null), out drainInline, out schedulePost);
        }

        DispatchUiQueue(drainInline, schedulePost);
        return transition;
    }

    internal DocumentTransition CommitSessionMutation(
        CollaborativeBuffer expectedBaseBuffer,
        CollaborativeBuffer nextBuffer,
        ChangeSet visibleChanges,
        ImmutableArray<CrdtOperation> broadcastOps,
        OperationId committedUndoGroup,
        bool hasUndoGroup,
        SelectionSet restoredSelections,
        bool hasRestoredSelections,
        bool isHistoryNav,
        Guid sessionId)
    {
        DocumentTransition transition;
        bool drainInline;
        bool schedulePost;
        var origin = new EditorSessionOrigin(sessionId);

        lock (_gate)
        {
            DocumentSnapshot prev = _current;
            CollaborativeBuffer resolvedNext = nextBuffer;
            ChangeSet resolvedDelta = visibleChanges;

            if (!ReferenceEquals(prev.Buffer, expectedBaseBuffer))
            {
                (resolvedNext, resolvedDelta) = prev.Buffer.Integrate(broadcastOps.AsSpan());
                if (hasUndoGroup)
                    resolvedNext = resolvedNext.CarryUndoSelectionsFrom(nextBuffer, committedUndoGroup);
            }

            DocumentSnapshot next = AdvanceRevisionLocked(prev, resolvedNext, resolvedDelta);
            transition = new DocumentTransition(
                prev,
                next,
                resolvedDelta,
                broadcastOps,
                origin,
                committedUndoGroup,
                hasUndoGroup,
                restoredSelections,
                hasRestoredSelections,
                IsHistoryNavigation: isHistoryNav);
            EnqueueUiEventLocked(new PendingUiEvent(next, transition, null), out drainInline, out schedulePost);
        }

        DispatchUiQueue(drainInline, schedulePost);
        return transition;
    }

    public void SetStyleLayer(LayerKey<StyleSpan> key, VersionedBatch<StyleSpan> batch)
    {
        ArgumentNullException.ThrowIfNull(key);
        ValidateBatchOwner(batch.Basis);

        bool drainInline;
        bool schedulePost;

        lock (_gate)
        {
            if (_disposed)
                return;

            DocumentSnapshot prev = _current;
            MarkerTree<StylePayload> aligned = BuildAlignedIntervalTree(
                batch.Items,
                batch.Basis,
                prev,
                static s => s.Span,
                static s => new StylePayload(s.StyleClass, s.Modifiers));

            if (TryGetLayer(prev.StyleLayers, key, out MarkerTree<StylePayload> existing) &&
                existing.SequenceEqual(aligned))
            {
                return;
            }

            DocumentSnapshot next = prev with
            {
                StyleLayers = UpsertLayer(prev.StyleLayers, key, aligned),
                DecorationRevision = prev.DecorationRevision + 1
            };
            _current = next;
            EnqueueUiEventLocked(new PendingUiEvent(next, null, null), out drainInline, out schedulePost);
        }

        DispatchUiQueue(drainInline, schedulePost);
    }

    public void ClearStyleLayer(LayerKey<StyleSpan> key)
    {
        ArgumentNullException.ThrowIfNull(key);
        bool drainInline;
        bool schedulePost;

        lock (_gate)
        {
            if (_disposed)
                return;

            DocumentSnapshot prev = _current;
            var updated = prev.StyleLayers.RemoveAll(e => e.Key.Name == key.Name);
            if (updated.Length == prev.StyleLayers.Length)
                return;

            DocumentSnapshot next = prev with
            {
                StyleLayers = updated,
                DecorationRevision = prev.DecorationRevision + 1
            };
            _current = next;
            EnqueueUiEventLocked(new PendingUiEvent(next, null, null), out drainInline, out schedulePost);
        }

        DispatchUiQueue(drainInline, schedulePost);
    }

    public void SetDiagnosticLayer(LayerKey<DiagnosticSpan> key, VersionedBatch<DiagnosticSpan> batch)
    {
        ArgumentNullException.ThrowIfNull(key);
        ValidateBatchOwner(batch.Basis);

        bool drainInline;
        bool schedulePost;

        lock (_gate)
        {
            if (_disposed)
                return;

            DocumentSnapshot prev = _current;
            MarkerTree<DiagnosticPayload> aligned = BuildAlignedPointOrIntervalTree(
                batch.Items,
                batch.Basis,
                prev,
                static d => d.Span,
                static d => new DiagnosticPayload(d.Severity, d.Message, d.Code, d.EffectiveFix, d.Tags),
                pointAffinity: null);

            if (TryGetLayer(prev.DiagnosticLayers, key, out MarkerTree<DiagnosticPayload> existing) &&
                existing.SequenceEqual(aligned))
            {
                return;
            }

            DocumentSnapshot next = prev with
            {
                DiagnosticLayers = UpsertLayer(prev.DiagnosticLayers, key, aligned),
                DecorationRevision = prev.DecorationRevision + 1
            };
            _current = next;
            EnqueueUiEventLocked(new PendingUiEvent(next, null, null), out drainInline, out schedulePost);
        }

        DispatchUiQueue(drainInline, schedulePost);
    }

    public void ClearDiagnosticLayer(LayerKey<DiagnosticSpan> key)
    {
        ArgumentNullException.ThrowIfNull(key);
        bool drainInline;
        bool schedulePost;

        lock (_gate)
        {
            if (_disposed)
                return;

            DocumentSnapshot prev = _current;
            var updated = prev.DiagnosticLayers.RemoveAll(e => e.Key.Name == key.Name);
            if (updated.Length == prev.DiagnosticLayers.Length)
                return;

            DocumentSnapshot next = prev with
            {
                DiagnosticLayers = updated,
                DecorationRevision = prev.DecorationRevision + 1
            };
            _current = next;
            EnqueueUiEventLocked(new PendingUiEvent(next, null, null), out drainInline, out schedulePost);
        }

        DispatchUiQueue(drainInline, schedulePost);
    }

    public void SetFoldRegions(VersionedBatch<FoldRegion> batch)
    {
        ValidateBatchOwner(batch.Basis);

        bool drainInline;
        bool schedulePost;

        lock (_gate)
        {
            if (_disposed)
                return;

            DocumentSnapshot prev = _current;
            MarkerTree<FoldPayload> aligned = BuildAlignedIntervalTree(
                batch.Items,
                batch.Basis,
                prev,
                static f => f.Span,
                static f => new FoldPayload(f.Placeholder));

            if (prev.FoldRegions.SequenceEqual(aligned))
                return;

            DocumentSnapshot next = prev with
            {
                FoldRegions = aligned,
                DecorationRevision = prev.DecorationRevision + 1
            };
            _current = next;
            EnqueueUiEventLocked(new PendingUiEvent(next, null, null), out drainInline, out schedulePost);
        }

        DispatchUiQueue(drainInline, schedulePost);
    }

    public void ClearFoldRegions()
    {
        bool drainInline;
        bool schedulePost;

        lock (_gate)
        {
            if (_disposed || _current.FoldRegions.IsEmpty)
                return;

            DocumentSnapshot next = _current with
            {
                FoldRegions = MarkerTree<FoldPayload>.EmptyIntervals,
                DecorationRevision = _current.DecorationRevision + 1
            };
            _current = next;
            EnqueueUiEventLocked(new PendingUiEvent(next, null, null), out drainInline, out schedulePost);
        }

        DispatchUiQueue(drainInline, schedulePost);
    }

    public void SetInlayHints(VersionedBatch<InlayHint> batch)
    {
        ValidateBatchOwner(batch.Basis);

        bool drainInline;
        bool schedulePost;

        lock (_gate)
        {
            if (_disposed)
                return;

            DocumentSnapshot prev = _current;
            MarkerTree<InlayHintPayload> aligned = BuildAlignedPointOrIntervalTree(
                batch.Items,
                batch.Basis,
                prev,
                static h => Interval<ByteOffset>.EmptyAt(h.Offset),
                static h => new InlayHintPayload(h.Affinity, h.Text, h.Tag),
                static p => p.Affinity);

            if (prev.InlayHints.SequenceEqual(aligned))
                return;

            DocumentSnapshot next = prev with
            {
                InlayHints = aligned,
                DecorationRevision = prev.DecorationRevision + 1
            };
            _current = next;
            EnqueueUiEventLocked(new PendingUiEvent(next, null, null), out drainInline, out schedulePost);
        }

        DispatchUiQueue(drainInline, schedulePost);
    }

    public void ClearInlayHints()
    {
        bool drainInline;
        bool schedulePost;

        lock (_gate)
        {
            if (_disposed || _current.InlayHints.IsEmpty)
                return;

            DocumentSnapshot next = _current with
            {
                InlayHints = MarkerTree<InlayHintPayload>.EmptyPoints,
                DecorationRevision = _current.DecorationRevision + 1
            };
            _current = next;
            EnqueueUiEventLocked(new PendingUiEvent(next, null, null), out drainInline, out schedulePost);
        }

        DispatchUiQueue(drainInline, schedulePost);
    }

    public void SetCodeLenses(VersionedBatch<CodeLens> batch)
    {
        ValidateBatchOwner(batch.Basis);

        bool drainInline;
        bool schedulePost;

        lock (_gate)
        {
            if (_disposed)
                return;

            DocumentSnapshot prev = _current;
            MarkerTree<CodeLensPayload> aligned = BuildAlignedPointOrIntervalTree(
                batch.Items,
                batch.Basis,
                prev,
                static c => Interval<ByteOffset>.EmptyAt(c.Offset),
                static c => new CodeLensPayload(c.Title, c.CommandId, c.Tag),
                static _ => Affinity.Forward);

            if (prev.CodeLenses.SequenceEqual(aligned))
                return;

            DocumentSnapshot next = prev with
            {
                CodeLenses = aligned,
                DecorationRevision = prev.DecorationRevision + 1
            };
            _current = next;
            EnqueueUiEventLocked(new PendingUiEvent(next, null, null), out drainInline, out schedulePost);
        }

        DispatchUiQueue(drainInline, schedulePost);
    }

    public void ClearCodeLenses()
    {
        bool drainInline;
        bool schedulePost;

        lock (_gate)
        {
            if (_disposed || _current.CodeLenses.IsEmpty)
                return;

            DocumentSnapshot next = _current with
            {
                CodeLenses = MarkerTree<CodeLensPayload>.EmptyPoints,
                DecorationRevision = _current.DecorationRevision + 1
            };
            _current = next;
            EnqueueUiEventLocked(new PendingUiEvent(next, null, null), out drainInline, out schedulePost);
        }

        DispatchUiQueue(drainInline, schedulePost);
    }

    public void SetPeers(ImmutableArray<PeerPresence> peers)
    {
        ImmutableArray<PeerPresence> normalized = peers.IsDefault ? [] : peers;
        bool drainInline;
        bool schedulePost;

        lock (_gate)
        {
            if (_disposed || _currentPeers.AsSpan().SequenceEqual(normalized.AsSpan()))
                return;

            _currentPeers = normalized;
            EnqueueUiEventLocked(new PendingUiEvent(null, null, normalized), out drainInline, out schedulePost);
        }

        DispatchUiQueue(drainInline, schedulePost);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;
            _uiQueue.Clear();
            _deltaRing.Clear();
        }

        _coalesceBreaks.Dispose();
        _transitions.Dispose();
        _peers.Dispose();
        _snapshot.Dispose();
    }

    private void ValidateBatchOwner(DocumentSnapshot? basis)
    {
        if (basis is null)
            throw new ArgumentException("VersionedBatch must be created from a valid DocumentSnapshot via snapshot.Bind(...).", nameof(basis));
        if (basis.Version.DocumentId != Id)
            throw new ArgumentException("VersionedBatch belongs to a different EditorDocument instance.", nameof(basis));
    }

    private DocumentSnapshot AdvanceRevisionLocked(DocumentSnapshot prev, CollaborativeBuffer nextBuffer, ChangeSet delta)
    {
        long nextRev = ++_revision;
        if (!delta.IsIdentity)
        {
            if (_deltaRing.Count >= MaxChangeRingHistory)
                _deltaRing.Dequeue();
            _deltaRing.Enqueue(new RevisionDelta(prev.Version.Revision, nextRev, delta));
        }

        DocumentSnapshot next = prev.AdvanceText(new DocumentVersion(Id, nextRev), nextBuffer, delta);
        _current = next;
        return next;
    }

    private bool TryComposeDeltaSinceLocked(long fromRevision, long targetRevision, out ChangeSet composed)
    {
        if (fromRevision == targetRevision)
        {
            composed = ChangeSet.Identity(_current.Text.ByteLength);
            return true;
        }

        ChangeSet? acc = null;
        long expected = fromRevision;

        foreach (RevisionDelta step in _deltaRing)
        {
            if (step.FromRevision < expected)
                continue;
            if (step.FromRevision != expected)
                break;

            acc = acc is null ? step.Delta : acc.Compose(step.Delta);
            expected = step.ToRevision;
            if (expected == targetRevision)
            {
                composed = acc;
                return true;
            }
        }

        composed = default!;
        return false;
    }

    private MarkerTree<TPayload> BuildAlignedIntervalTree<TItem, TPayload>(
        ImmutableArray<TItem> items,
        DocumentSnapshot basis,
        DocumentSnapshot current,
        Func<TItem, Interval<ByteOffset>> getSpan,
        Func<TItem, TPayload> getPayload)
    {
        if (items.IsDefaultOrEmpty)
            return MarkerTree<TPayload>.EmptyIntervals;

        bool sameRevision = basis.Version.Revision == current.Version.Revision || basis.Text == current.Text;
        if (sameRevision)
        {
            var entries = new MarkerEntry<TPayload>[items.Length];
            for (int i = 0; i < items.Length; i++)
                entries[i] = new MarkerEntry<TPayload>(ClampInterval(getSpan(items[i]), current.Text), getPayload(items[i]));
            return MarkerTree<TPayload>.BuildIntervals(entries);
        }

        if (TryComposeDeltaSinceLocked(basis.Version.Revision, current.Version.Revision, out ChangeSet delta))
        {
            var entries = new MarkerEntry<TPayload>[items.Length];
            for (int i = 0; i < items.Length; i++)
                entries[i] = new MarkerEntry<TPayload>(ClampInterval(getSpan(items[i]), basis.Text), getPayload(items[i]));
            return MarkerTree<TPayload>.BuildIntervals(entries).Map(delta, current.Text);
        }

        var projected = new MarkerEntry<TPayload>[items.Length];
        for (int i = 0; i < items.Length; i++)
        {
            Interval<ByteOffset> span = ClampInterval(getSpan(items[i]), basis.Text);
            Interval<ByteOffset> resolved = AnchoredInterval.Capture(basis.Buffer, span).Resolve(current.Buffer);
            projected[i] = new MarkerEntry<TPayload>(resolved, getPayload(items[i]));
        }
        return MarkerTree<TPayload>.BuildIntervals(projected);
    }

    private MarkerTree<TPayload> BuildAlignedPointOrIntervalTree<TItem, TPayload>(
        ImmutableArray<TItem> items,
        DocumentSnapshot basis,
        DocumentSnapshot current,
        Func<TItem, Interval<ByteOffset>> getSpan,
        Func<TItem, TPayload> getPayload,
        Func<TPayload, Affinity>? pointAffinity)
    {
        if (items.IsDefaultOrEmpty)
            return MarkerTree<TPayload>.EmptyPoints;

        bool sameRevision = basis.Version.Revision == current.Version.Revision || basis.Text == current.Text;
        if (sameRevision)
        {
            var entries = new MarkerEntry<TPayload>[items.Length];
            for (int i = 0; i < items.Length; i++)
                entries[i] = new MarkerEntry<TPayload>(ClampInterval(getSpan(items[i]), current.Text), getPayload(items[i]));
            return MarkerTree<TPayload>.BuildWithPoints(entries);
        }

        if (TryComposeDeltaSinceLocked(basis.Version.Revision, current.Version.Revision, out ChangeSet delta))
        {
            var entries = new MarkerEntry<TPayload>[items.Length];
            for (int i = 0; i < items.Length; i++)
                entries[i] = new MarkerEntry<TPayload>(ClampInterval(getSpan(items[i]), basis.Text), getPayload(items[i]));
            return MarkerTree<TPayload>.BuildWithPoints(entries).Map(delta, current.Text, pointAffinity);
        }

        var projected = new MarkerEntry<TPayload>[items.Length];
        for (int i = 0; i < items.Length; i++)
        {
            Interval<ByteOffset> span = ClampInterval(getSpan(items[i]), basis.Text);
            TPayload payload = getPayload(items[i]);
            Interval<ByteOffset> resolved;
            if (span.IsEmpty)
            {
                Affinity aff = pointAffinity is not null ? pointAffinity(payload) : Affinity.Forward;
                Anchor a = basis.Buffer.CreateAnchor(span.Start, aff);
                resolved = Interval<ByteOffset>.EmptyAt(current.Buffer.ResolveAnchor(a));
            }
            else
            {
                resolved = AnchoredInterval.Capture(basis.Buffer, span).Resolve(current.Buffer);
            }
            projected[i] = new MarkerEntry<TPayload>(resolved, payload);
        }
        return MarkerTree<TPayload>.BuildWithPoints(projected);
    }

    private static Interval<ByteOffset> ClampInterval(Interval<ByteOffset> span, Rope text)
    {
        ByteOffset s = text.SnapToScalarBoundary(span.Start, Affinity.Backward);
        ByteOffset e = text.SnapToScalarBoundary(span.End, Affinity.Backward);
        return s <= e ? new Interval<ByteOffset>(s, e) : Interval<ByteOffset>.EmptyAt(s);
    }

    private static DocumentTransition CreateNoOpTransition(DocumentSnapshot snap, MutationOrigin origin, bool isHistory = false) =>
        new(
            snap,
            snap,
            ChangeSet.Identity(snap.Text.ByteLength),
            [],
            origin,
            OperationId.Root,
            HasUndoGroup: false,
            SelectionSet.Origin,
            HasRestoredSelections: false,
            IsHistoryNavigation: isHistory);

    private void EnqueueUiEventLocked(PendingUiEvent item, out bool drainInline, out bool schedulePost)
    {
        _uiQueue.Enqueue(item);

        if (IsOnUiThread)
        {
            if (_uiDrainingInline)
            {
                drainInline = false;
                schedulePost = false;
                return;
            }

            _uiDrainingInline = true;
            drainInline = true;
            schedulePost = false;
            return;
        }

        drainInline = false;
        if (_uiDrainScheduled)
        {
            schedulePost = false;
            return;
        }

        _uiDrainScheduled = true;
        schedulePost = true;
    }

    private void DispatchUiQueue(bool drainInline, bool schedulePost)
    {
        if (drainInline)
        {
            DrainUiQueueOnUiThread();
        }
        else if (schedulePost)
        {
            _uiContext!.Post(state =>
            {
                var self = (EditorDocument)state!;
                EditorDocument? prev = t_activeUiDrain;
                t_activeUiDrain = self;
                try
                {
                    lock (self._gate)
                    {
                        self._uiDrainScheduled = false;
                        if (self._disposed || self._uiDrainingInline)
                            return;
                        self._uiDrainingInline = true;
                    }
                    self.DrainUiQueueOnUiThread();
                }
                finally
                {
                    t_activeUiDrain = prev;
                }
            }, this);
        }
    }

    private void DrainUiQueueOnUiThread()
    {
        try
        {
            while (true)
            {
                PendingUiEvent next;
                lock (_gate)
                {
                    if (_uiQueue.Count == 0 || _disposed)
                    {
                        _uiQueue.Clear();
                        _uiDrainingInline = false;
                        return;
                    }

                    next = _uiQueue.Dequeue();
                }

                if (next.Snapshot is not null)
                    _snapshot.Value = next.Snapshot;
                if (next.Transition is not null)
                    _transitions.OnNext(next.Transition);
                if (next.Peers is { } peers)
                    _peers.Value = peers;
            }
        }
        catch
        {
            lock (_gate)
                _uiDrainingInline = false;
            throw;
        }
    }

    private static bool TryGetLayer<TAnnotation, TPayload>(
        ImmutableArray<DecorationLayer<TAnnotation, TPayload>> layers,
        LayerKey<TAnnotation> key,
        out MarkerTree<TPayload> tree)
    {
        foreach (DecorationLayer<TAnnotation, TPayload> entry in layers)
        {
            if (entry.Key == key)
            {
                tree = entry.Tree;
                return true;
            }
        }

        tree = MarkerTree<TPayload>.EmptyIntervals;
        return false;
    }

    private static ImmutableArray<DecorationLayer<TAnnotation, TPayload>> UpsertLayer<TAnnotation, TPayload>(
        ImmutableArray<DecorationLayer<TAnnotation, TPayload>> existing,
        LayerKey<TAnnotation> key,
        MarkerTree<TPayload> tree)
    {
        var list = new List<DecorationLayer<TAnnotation, TPayload>>(existing.Length + 1);
        bool replaced = false;
        foreach (DecorationLayer<TAnnotation, TPayload> entry in existing)
        {
            if (entry.Key.Name == key.Name)
            {
                list.Add(new DecorationLayer<TAnnotation, TPayload>(key, tree));
                replaced = true;
            }
            else
            {
                list.Add(entry);
            }
        }

        if (!replaced)
            list.Add(new DecorationLayer<TAnnotation, TPayload>(key, tree));

        list.Sort(static (a, b) => a.Key.Priority.CompareTo(b.Key.Priority));
        return [.. list];
    }
}
