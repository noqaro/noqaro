using System.Collections.Immutable;
using Noqaro.Text;
using R3;

namespace Noqaro.Controls.Editor;

/// <summary>
/// Per-view editor session bound to an <see cref="EditorDocument"/>.
/// </summary>
public sealed class EditorSession : IDisposable
{
    private readonly Lock _gate = new();
    private readonly bool _ownsDocument;
    private readonly ReactiveProperty<EditorSessionState> _state;
    private readonly Subject<EditorUiEffect> _uiEffects = new();
    private readonly CompositeDisposable _subscriptions = new();
    private int _suppressExternalSyncDepth;
    private bool _disposed;

    public Guid Id { get; } = Guid.NewGuid();
    public EditorDocument Document { get; }
    public ReadOnlyReactiveProperty<EditorSessionState> State => _state;
    public EditorSessionState Current => _state.CurrentValue;
    internal Observable<EditorUiEffect> UiEffects => _uiEffects;

    public EditorSession(EditorDocument document, bool ownsDocument = false)
    {
        ArgumentNullException.ThrowIfNull(document);
        Document = document;
        _ownsDocument = ownsDocument;
        _state = new ReactiveProperty<EditorSessionState>(EditorSessionState.CreateInitial(document.Current));

        _subscriptions.Add(document.Snapshot.Subscribe(snapshot =>
        {
            if (Volatile.Read(ref _suppressExternalSyncDepth) > 0 || _disposed)
                return;

            ApplyPureTransform(s => SessionReduction.Applied(EditorSessionReducer.SyncExternalSnapshot(s, snapshot)));
        }));

        _subscriptions.Add(document.CoalesceBreaks.Subscribe(_ =>
        {
            if (!_disposed)
                BreakUndoCoalescing();
        }));

        _subscriptions.Add(document.Transitions.Subscribe(tr =>
        {
            if (Volatile.Read(ref _suppressExternalSyncDepth) > 0 || _disposed)
                return;

            if (tr.IsHistoryNavigation &&
                tr.HasRestoredSelections &&
                (tr.Origin.Value is NoSessionOrigin ||
                 (tr.Origin.Value is EditorSessionOrigin(var sid) && sid == Id)))
            {
                Execute(new SetSelections(tr.RestoredSelections));
            }
        }));
    }

    public static EditorSession Create(
        ReplicaId replicaId,
        Rope? initialText = null,
        LineEnding defaultLineEnding = LineEnding.Lf)
    {
        var document = EditorDocument.Create(replicaId, initialText, defaultLineEnding);
        return new EditorSession(document, ownsDocument: true);
    }

    public static EditorSession CreateEmpty() =>
        Create(new ReplicaId((ulong)Random.Shared.NextInt64(1, long.MaxValue)), Rope.Empty);

    public bool IsReadOnly
    {
        get => _state.CurrentValue.IsReadOnly;
        set => ApplyPureTransform(s => s.IsReadOnly == value
            ? SessionReduction.NoOp(s)
            : SessionReduction.Applied(s with { IsReadOnly = value }));
    }

    public TextEditingOptions EditingOptions
    {
        get => _state.CurrentValue.Options;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            ApplyPureTransform(s => s.Options == value
                ? SessionReduction.NoOp(s)
                : SessionReduction.Applied(s with { Options = value }));
        }
    }

    public EditorDispatchResult Execute(EditorCommand command) =>
        Execute(command, LogicalDisplayNavigator.Instance);

    public EditorDispatchResult Execute(EditorCommand command, IDisplayNavigator navigator)
    {
        ArgumentNullException.ThrowIfNull(navigator);
        return DispatchReduction(s => EditorSessionReducer.ReduceCommand(s, command, navigator));
    }

    public void BreakUndoCoalescing() =>
        ApplyPureTransform(s =>
        {
            EditorSessionState next = s.WithoutCoalescing();
            return ReferenceEquals(s, next) ? SessionReduction.NoOp(s) : SessionReduction.Applied(next);
        });

    public EditorDispatchResult ToggleFoldAtLine(int documentLine) =>
        ApplyPureTransform(s => EditorSessionReducer.ToggleFoldAtLine(s, documentLine));

    public EditorDispatchResult FoldAll() =>
        ApplyPureTransform(EditorSessionReducer.FoldAll);

    public EditorDispatchResult UnfoldAll() =>
        ApplyPureTransform(s => s.CollapsedFolds.IsEmpty
            ? SessionReduction.NoOp(s)
            : SessionReduction.Applied(s with { CollapsedFolds = [] }));

    public EditorDispatchResult SetGhostText(GhostText ghostText) =>
        ApplyPureTransform(s => EditorSessionReducer.SetGhostText(s, ghostText, s.Document));

    public EditorDispatchResult SetGhostText(GhostText ghostText, DocumentSnapshot basis)
    {
        ArgumentNullException.ThrowIfNull(basis);
        if (basis.Version.DocumentId != Document.Id)
            throw new ArgumentException("Basis snapshot belongs to a different EditorDocument.", nameof(basis));
        return ApplyPureTransform(s => EditorSessionReducer.SetGhostText(s, ghostText, basis));
    }

    public EditorDispatchResult ClearGhostText() =>
        ApplyPureTransform(EditorSessionReducer.ClearGhostText);

    public EditorDispatchResult AcceptGhostText() =>
        DispatchReduction(s => EditorSessionReducer.AcceptGhostText(s, nextWordOnly: false));

    public EditorDispatchResult AcceptNextGhostWord() =>
        DispatchReduction(s => EditorSessionReducer.AcceptGhostText(s, nextWordOnly: true));

    public EditorDispatchResult SetBlocks(VersionedBatch<BlockZone> batch)
    {
        ValidateBatchOwner(batch.Basis);
        return ApplyPureTransform(s => EditorSessionReducer.SetBlocks(s, batch));
    }

    public EditorDispatchResult ClearBlocks() =>
        ApplyPureTransform(s => s.Blocks.IsEmpty
            ? SessionReduction.NoOp(s)
            : SessionReduction.Applied(s with { Blocks = [] }));

    public EditorDispatchResult SetLineHighlights(VersionedBatch<LineHighlight> batch)
    {
        ValidateBatchOwner(batch.Basis);
        return ApplyPureTransform(s => EditorSessionReducer.SetLineHighlights(s, batch));
    }

    public EditorDispatchResult ClearLineHighlights() =>
        ApplyPureTransform(s => s.LineHighlights.IsEmpty
            ? SessionReduction.NoOp(s)
            : SessionReduction.Applied(s with { LineHighlights = [] }));

    public EditorDispatchResult SetDiffAlignmentGaps(ImmutableArray<DiffAlignmentGap> gaps)
    {
        ImmutableArray<DiffAlignmentGap> normalized = gaps.IsDefault ? [] : gaps;
        return ApplyPureTransform(s => s.DiffAlignmentGaps.AsSpan().SequenceEqual(normalized.AsSpan())
            ? SessionReduction.NoOp(s)
            : SessionReduction.Applied(s with { DiffAlignmentGaps = normalized }));
    }

    public EditorDispatchResult SetInlineDeletedBlocks(ImmutableArray<InlineDeletedBlock> deletedBlocks)
    {
        ImmutableArray<InlineDeletedBlock> normalized = deletedBlocks.IsDefault ? [] : deletedBlocks;
        return ApplyPureTransform(s => s.InlineDeletedBlocks.AsSpan().SequenceEqual(normalized.AsSpan())
            ? SessionReduction.NoOp(s)
            : SessionReduction.Applied(s with { InlineDeletedBlocks = normalized }));
    }

    public EditorDispatchResult SetActiveLink(Interval<ByteOffset> span) =>
        ApplyPureTransform(s =>
        {
            ActiveLinkState next = span.IsEmpty ? ActiveLinkState.None : new ActiveLinkSpan(span);
            return s.ActiveLink == next ? SessionReduction.NoOp(s) : SessionReduction.Applied(s with { ActiveLink = next });
        });

    public EditorDispatchResult ClearActiveLink() =>
        ApplyPureTransform(s => s.ActiveLink == ActiveLinkState.None
            ? SessionReduction.NoOp(s)
            : SessionReduction.Applied(s with { ActiveLink = ActiveLinkState.None }));

    public EditorDispatchResult InsertSnippet(string snippetText) =>
        DispatchReduction(s => EditorSessionReducer.InsertSnippet(s, snippetText, s.Selections.Primary.Span));

    public EditorDispatchResult InsertSnippet(string snippetText, Interval<ByteOffset> replaceSpan) =>
        DispatchReduction(s => EditorSessionReducer.InsertSnippet(s, snippetText, replaceSpan));

    public EditorDispatchResult BeginLinkedEdit(ImmutableArray<Interval<ByteOffset>> spans) =>
        ApplyPureTransform(s => EditorSessionReducer.BeginLinkedEdit(s, spans));

    public EditorDispatchResult StepTabstop(int delta = 1) =>
        ApplyPureTransform(s => EditorSessionReducer.StepTabstop(s, delta));

    public EditorDispatchResult CancelTabstops() =>
        ApplyPureTransform(s => !s.Tabstops.IsActive
            ? SessionReduction.NoOp(s)
            : SessionReduction.Applied(s with { Tabstops = TabstopState.None }));

    public EditorDispatchResult OpenSearch(bool expandReplace = false) =>
        ApplyPureTransform(s => EditorSessionReducer.OpenSearch(s, expandReplace));

    public EditorDispatchResult CloseSearch() =>
        ApplyPureTransform(s => !s.Search.IsOpen
            ? SessionReduction.NoOp(s)
            : SessionReduction.Applied(s with { Search = SearchState.Closed }, FocusEditorSurfaceEffect.Instance));

    public EditorDispatchResult SetSearchQuery(string query)
    {
        ArgumentNullException.ThrowIfNull(query);
        return ApplyPureTransform(s =>
        {
            var cur = GetOrCreateOpenSearch(s);
            return EditorSessionReducer.UpdateSearch(s, query, cur.Replacement, cur.Options, cur.IsReplaceExpanded);
        });
    }

    public EditorDispatchResult SetSearchReplacement(string replacement)
    {
        ArgumentNullException.ThrowIfNull(replacement);
        return ApplyPureTransform(s =>
        {
            var cur = GetOrCreateOpenSearch(s);
            return EditorSessionReducer.UpdateSearch(s, cur.Query, replacement, cur.Options, cur.IsReplaceExpanded);
        });
    }

    public EditorDispatchResult SetSearchOptions(SearchOptions options) =>
        ApplyPureTransform(s =>
        {
            var cur = GetOrCreateOpenSearch(s);
            return EditorSessionReducer.UpdateSearch(s, cur.Query, cur.Replacement, options, cur.IsReplaceExpanded);
        });

    public EditorDispatchResult SetSearchReplaceExpanded(bool isExpanded) =>
        ApplyPureTransform(s =>
        {
            var cur = GetOrCreateOpenSearch(s);
            return EditorSessionReducer.UpdateSearch(s, cur.Query, cur.Replacement, cur.Options, isExpanded);
        });

    public EditorDispatchResult StepSearchMatch(int delta = 1) =>
        ApplyPureTransform(s => EditorSessionReducer.StepSearchMatch(s, delta));

    public EditorDispatchResult ReplaceCurrentMatch() =>
        DispatchReduction(EditorSessionReducer.ReplaceCurrentMatch);

    public EditorDispatchResult ReplaceAllMatches() =>
        DispatchReduction(EditorSessionReducer.ReplaceAllMatches);

    public EditorDispatchResult Escape() =>
        ApplyPureTransform(EditorSessionReducer.ReduceEscape);

    public EditorDispatchResult MoveLinesUp() => Execute(new MoveSelectedLines(VerticalDirection.Up));
    public EditorDispatchResult MoveLinesDown() => Execute(new MoveSelectedLines(VerticalDirection.Down));
    public EditorDispatchResult DuplicateLinesUp() => Execute(new DuplicateLines(VerticalDirection.Up));
    public EditorDispatchResult DuplicateLinesDown() => Execute(new DuplicateLines(VerticalDirection.Down));
    public EditorDispatchResult DeleteSelectedLines() => Execute(DeleteLines.Instance);
    public EditorDispatchResult InsertLineAbove() => Execute(new InsertLineBoundary(VerticalDirection.Up));
    public EditorDispatchResult InsertLineBelow() => Execute(new InsertLineBoundary(VerticalDirection.Down));
    public EditorDispatchResult JoinSelectedLines() => Execute(JoinLines.Instance);

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _subscriptions.Dispose();
        _uiEffects.Dispose();
        _state.Dispose();
        if (_ownsDocument)
            Document.Dispose();
    }

    private static SearchOpen GetOrCreateOpenSearch(EditorSessionState state) =>
        state.Search.Value as SearchOpen
        ?? new SearchOpen(string.Empty, string.Empty, SearchOptions.Default, false, [], -1, string.Empty, false, []);

    private void ValidateBatchOwner(DocumentSnapshot? basis)
    {
        if (basis is null)
            throw new ArgumentException("VersionedBatch must be constructed via snapshot.Bind(...).", nameof(basis));
        if (basis.Version.DocumentId != Document.Id)
            throw new ArgumentException("VersionedBatch belongs to a different EditorDocument.", nameof(basis));
    }

    private EditorDispatchResult ApplyPureTransform(Func<EditorSessionState, SessionReduction> reduce) =>
        DispatchReduction(reduce);

    private EditorDispatchResult DispatchReduction(Func<EditorSessionState, SessionReduction> reduce)
    {
        if (_disposed)
            return DispatchNoOp.Instance;

        SessionReduction tr;
        lock (_gate)
        {
            EditorSessionState current = _state.CurrentValue;
            tr = reduce(current);
            if (tr.Commit is null && _state.CurrentValue != tr.State)
                _state.Value = tr.State;
        }

        if (tr.Commit is { } commit)
        {
            DocumentTransition committed;
            Interlocked.Increment(ref _suppressExternalSyncDepth);
            try
            {
                committed = Document.CommitSessionMutation(
                    commit.ExpectedBaseBuffer,
                    commit.NextBuffer,
                    commit.VisibleChanges,
                    commit.BroadcastOperations,
                    commit.CommittedUndoGroup,
                    commit.HasUndoGroup,
                    commit.RestoredSelections,
                    commit.HasRestoredSelections,
                    commit.IsHistoryNavigation,
                    Id);
            }
            finally
            {
                Interlocked.Decrement(ref _suppressExternalSyncDepth);
            }

            lock (_gate)
            {
                EditorSessionState nextState = ReferenceEquals(committed.Current.Buffer, tr.State.Document.Buffer)
                    ? tr.State with { Document = committed.Current }
                    : EditorSessionReducer.SyncExternalSnapshot(tr.State, committed.Current);

                if (_state.CurrentValue != nextState)
                    _state.Value = nextState;
            }
        }

        foreach (EditorUiEffect fx in tr.UiEffects)
            _uiEffects.OnNext(fx);

        return tr.Result;
    }
}
