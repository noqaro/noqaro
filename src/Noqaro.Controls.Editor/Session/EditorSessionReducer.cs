using System.Collections.Immutable;
using System.Runtime.InteropServices;
using System.Text;
using Generator.Equals;
using Noqaro.Text;

namespace Noqaro.Controls.Editor;

/// <summary>
/// Immutable per-view editing state snapshot.
/// </summary>
[Equatable]
public sealed partial record EditorSessionState(
    DocumentSnapshot Document,
    SelectionSet Selections,
    CompositionOverlay Composition,
    TextEditingOptions Options,
    [property: OrderedEquality] ImmutableArray<AnchoredInterval> CollapsedFolds,
    GhostTextState GhostText,
    [property: OrderedEquality] ImmutableArray<AnchoredBlockZone> Blocks,
    [property: OrderedEquality] ImmutableArray<AnchoredLineHighlight> LineHighlights,
    [property: OrderedEquality] ImmutableArray<DiffAlignmentGap> DiffAlignmentGaps,
    [property: OrderedEquality] ImmutableArray<InlineDeletedBlock> InlineDeletedBlocks,
    TabstopState Tabstops,
    ActiveLinkState ActiveLink,
    SearchState Search,
    bool IsReadOnly,
    OperationId ActiveTypingUndoGroup,
    bool HasActiveTypingUndoGroup)
{
    public Rope Text => Document.Text;
    public bool CanUndo => Document.Buffer.CanUndo;
    public bool CanRedo => Document.Buffer.CanRedo;

    public static EditorSessionState CreateInitial(DocumentSnapshot document) => new(
        Document: document,
        Selections: SelectionSet.Origin,
        Composition: CompositionOverlay.None,
        Options: TextEditingOptions.Default,
        CollapsedFolds: [],
        GhostText: GhostTextState.None,
        Blocks: [],
        LineHighlights: [],
        DiffAlignmentGaps: [],
        InlineDeletedBlocks: [],
        Tabstops: TabstopState.None,
        ActiveLink: ActiveLinkState.None,
        Search: SearchState.Closed,
        IsReadOnly: false,
        ActiveTypingUndoGroup: OperationId.Root,
        HasActiveTypingUndoGroup: false);

    public bool TryResolveGhostText(out GhostText resolved)
    {
        if (GhostText.Value is AnchoredGhostText anchored)
        {
            resolved = anchored.Resolve(Document.Buffer);
            return !string.IsNullOrEmpty(resolved.Text);
        }

        resolved = default;
        return false;
    }

    public ImmutableArray<BlockZone> ResolveBlocks()
    {
        if (Blocks.IsEmpty)
            return [];

        var builder = ImmutableArray.CreateBuilder<BlockZone>(Blocks.Length);
        foreach (AnchoredBlockZone item in Blocks)
            builder.Add(item.Resolve(Document.Buffer));
        return builder.MoveToImmutable();
    }

    internal EditorSessionState WithoutCoalescing() =>
        !HasActiveTypingUndoGroup
            ? this
            : this with { ActiveTypingUndoGroup = OperationId.Root, HasActiveTypingUndoGroup = false };

    internal EditorSessionState WithNavigation(SelectionSet nextSelections) =>
        this with
        {
            Selections = nextSelections,
            Composition = CompositionOverlay.None,
            ActiveTypingUndoGroup = OperationId.Root,
            HasActiveTypingUndoGroup = false
        };
}

internal readonly record struct PendingBufferCommit(
    CollaborativeBuffer ExpectedBaseBuffer,
    CollaborativeBuffer NextBuffer,
    ChangeSet VisibleChanges,
    ImmutableArray<CrdtOperation> BroadcastOperations,
    OperationId CommittedUndoGroup,
    bool HasUndoGroup,
    SelectionSet RestoredSelections,
    bool HasRestoredSelections,
    bool IsHistoryNavigation);

internal readonly record struct SessionReduction(
    EditorSessionState State,
    EditorDispatchResult Result,
    PendingBufferCommit? Commit,
    ImmutableArray<EditorUiEffect> UiEffects)
{
    public static SessionReduction NoOp(EditorSessionState state) =>
        new(state, DispatchNoOp.Instance, null, []);

    public static SessionReduction RejectedReadOnly(EditorSessionState state) =>
        new(state, DispatchRejectedReadOnly.Instance, null, []);

    public static SessionReduction Applied(
        EditorSessionState state,
        params ReadOnlySpan<EditorUiEffect> effects) =>
        new(state, DispatchApplied.Instance, null, [.. effects]);
}

internal static class EditorSessionReducer
{
    public static SessionReduction ReduceCommand(
        EditorSessionState state,
        EditorCommand command,
        IDisplayNavigator navigator)
    {
        if (state.IsReadOnly && IsMutatingCommand(command))
            return SessionReduction.RejectedReadOnly(state);

        return command.Value switch
        {
            MoveCaret(var motion, var mode) => ReduceMove(state, motion, mode, navigator),
            DeleteMotion(var motion) => ReduceDelete(state, motion, navigator),
            CutLineOrSelection => ReduceCutLineOrSelection(state),
            InsertText(var text) => ReduceInsert(state, text, allowAutoPair: state.Options.AutoClosePairs, coalesce: true),
            PasteText(var text, var isWholeLine) => ReducePaste(state, text, isWholeLine),
            ApplyChangeSet(var changes, var afterSel) => ReduceApplyChangeSet(state, changes, afterSel),
            ReplaceAnchored(var target, var replacement, var afterSel) => ReduceReplaceAnchored(state, target, replacement, afterSel),
            InsertNewline => ReduceInsertNewline(state),
            IndentSelection(var direction) => ReduceIndent(state, direction),
            SetSelections(var selections) => ReduceSelect(state, selections),
            SelectAllText => SessionReduction.Applied(
                state.WithNavigation(SelectionSet.Single(new SelectionRange(ByteOffset.Zero, state.Text.ByteLength)))),
            AddCaretVertical(var dir) => ReduceAddCaretVertical(state, dir, navigator),
            SelectNextOccurrence => ReduceSelectNextMatch(state),
            ToggleLineComment(var prefix) => ReduceToggleLineComment(
                state,
                prefix.Length > 0 ? prefix : state.Options.LineCommentPrefix),
            MoveSelectedLines(var dir) => ReduceMoveSelectedLines(state, dir),
            DuplicateLines(var dir) => ReduceDuplicateLines(state, dir),
            DeleteLines => ReduceDeleteLines(state),
            InsertLineBoundary(var dir) => ReduceInsertLineBoundary(state, dir),
            JoinLines => ReduceJoinLines(state),
            SetComposition(var comp) => state.Composition == comp
                ? SessionReduction.NoOp(state)
                : SessionReduction.Applied(state with { Composition = comp }),
            CommitComposition(var text) => ReduceInsert(
                state with { Composition = CompositionOverlay.None },
                text,
                allowAutoPair: false,
                coalesce: false),
            UndoEdit => ReduceUndo(state),
            RedoEdit => ReduceRedo(state),
            _ => throw new ArgumentOutOfRangeException(nameof(command))
        };
    }

    public static EditorSessionState SyncExternalSnapshot(EditorSessionState state, DocumentSnapshot snapshot)
    {
        if (ReferenceEquals(state.Document, snapshot))
            return state;

        if (ReferenceEquals(state.Document.Buffer, snapshot.Buffer))
            return state with { Document = snapshot };

        ImmutableArray<AnchoredSelection> captured = state.Selections.CaptureAnchors(state.Document.Buffer);
        SelectionSet resolved = SelectionSet.ResolveAnchors(snapshot.Buffer, captured, state.Selections.PrimaryIndex);
        EditorSessionState updated = state with
        {
            Document = snapshot,
            Selections = resolved,
            ActiveTypingUndoGroup = OperationId.Root,
            HasActiveTypingUndoGroup = false
        };

        return RefreshSearchIfOpen(updated, preserveNearestToCaret: false);
    }

    public static SessionReduction ToggleFoldAtLine(EditorSessionState state, int documentLine)
    {
        Rope text = state.Text;
        if ((uint)documentLine >= (uint)text.LineCount)
            return SessionReduction.NoOp(state);

        Interval<ByteOffset> lineSpan = text.GetLineSpan(documentLine);
        ByteOffset queryEnd = documentLine + 1 < text.LineCount ? lineSpan.End + 1 : lineSpan.End;

        Interval<ByteOffset> targetFold = default;
        bool foundFold = false;
        foreach (var (span, _) in state.Document.FoldRegions.QueryOverlapping(new Interval<ByteOffset>(lineSpan.Start, queryEnd)))
        {
            int startLine = text.ToPosition(span.Start).Line;
            int endLine = text.ToPosition(span.End).Line;
            if (startLine == documentLine && endLine > startLine)
            {
                if (!foundFold || (span.End - span.Start) > (targetFold.End - targetFold.Start))
                {
                    targetFold = span;
                    foundFold = true;
                }
            }
        }

        if (!foundFold)
            return SessionReduction.NoOp(state);

        CollaborativeBuffer buffer = state.Document.Buffer;
        for (int i = 0; i < state.CollapsedFolds.Length; i++)
        {
            Interval<ByteOffset> resolved = state.CollapsedFolds[i].Resolve(buffer);
            if (text.ToPosition(resolved.Start).Line == documentLine)
                return SessionReduction.Applied(state with { CollapsedFolds = state.CollapsedFolds.RemoveAt(i) });
        }

        AnchoredInterval anchored = AnchoredInterval.Capture(buffer, targetFold);
        return SessionReduction.Applied(state with { CollapsedFolds = state.CollapsedFolds.Add(anchored) });
    }

    public static SessionReduction FoldAll(EditorSessionState state)
    {
        if (state.Document.FoldRegions.IsEmpty)
            return SessionReduction.NoOp(state);

        CollaborativeBuffer buffer = state.Document.Buffer;
        Rope text = buffer.Text;
        var allRange = new Interval<ByteOffset>(ByteOffset.Zero, text.ByteLength);
        var folds = ImmutableArray.CreateBuilder<AnchoredInterval>();

        foreach (var (span, _) in state.Document.FoldRegions.QueryOverlapping(allRange))
        {
            if (text.ToPosition(span.End).Line > text.ToPosition(span.Start).Line)
                folds.Add(AnchoredInterval.Capture(buffer, span));
        }

        return SessionReduction.Applied(state with { CollapsedFolds = folds.ToImmutable() });
    }

    public static SessionReduction SetGhostText(
        EditorSessionState state,
        GhostText ghostText,
        DocumentSnapshot basis)
    {
        if (string.IsNullOrEmpty(ghostText.Text))
            return ClearGhostText(state);

        ByteOffset clamped = new(Math.Clamp(ghostText.Offset.Value, 0, basis.Text.ByteLength.Value));
        ByteOffset snapped = basis.Text.SnapToScalarBoundary(clamped, Affinity.Backward);
        GhostTextState next = new AnchoredGhostText(basis.Buffer.CreateAnchor(snapped, Affinity.Backward), ghostText.Text);
        return state.GhostText == next
            ? SessionReduction.NoOp(state)
            : SessionReduction.Applied(state with { GhostText = next });
    }

    public static SessionReduction ClearGhostText(EditorSessionState state) =>
        state.GhostText.Value is NoGhostText
            ? SessionReduction.NoOp(state)
            : SessionReduction.Applied(state with { GhostText = GhostTextState.None });

    public static SessionReduction AcceptGhostText(EditorSessionState state, bool nextWordOnly)
    {
        if (state.IsReadOnly)
            return SessionReduction.RejectedReadOnly(state);

        if (!state.TryResolveGhostText(out GhostText gt))
            return SessionReduction.NoOp(state);

        string acceptedText;
        string remainingText;
        if (!nextWordOnly)
        {
            acceptedText = gt.Text;
            remainingText = string.Empty;
        }
        else
        {
            int prefixChars = MeasureNextGhostWordChars(gt.Text.AsSpan());
            if (prefixChars <= 0)
                return SessionReduction.NoOp(state);

            acceptedText = gt.Text[..prefixChars];
            remainingText = gt.Text[prefixChars..];
        }

        Rope insertPayload = Rope.FromChars(acceptedText);
        ByteOffset targetOffset = state.Text.SnapToScalarBoundary(
            new ByteOffset(Math.Clamp(gt.Offset.Value, 0, state.Text.ByteLength.Value)),
            Affinity.Backward);
        AnchoredInterval target = AnchoredInterval.Capture(
            state.Document.Buffer,
            Interval<ByteOffset>.EmptyAt(targetOffset));

        ByteOffset nextCaret = targetOffset + insertPayload.ByteLength;
        SessionReduction tr = ReduceReplaceAnchored(state, target, insertPayload, SelectionSet.Caret(nextCaret));
        if (tr.Result.Value is not DispatchApplied)
            return tr;

        GhostTextState nextGhost = string.IsNullOrEmpty(remainingText)
            ? GhostTextState.None
            : new AnchoredGhostText(
                tr.State.Document.Buffer.CreateAnchor(nextCaret, Affinity.Backward),
                remainingText);

        return tr with { State = tr.State with { GhostText = nextGhost } };
    }

    public static SessionReduction SetBlocks(EditorSessionState state, VersionedBatch<BlockZone> batch)
    {
        if (batch.IsEmpty)
        {
            return state.Blocks.IsEmpty
                ? SessionReduction.NoOp(state)
                : SessionReduction.Applied(state with { Blocks = [] });
        }

        CollaborativeBuffer basis = batch.Basis.Buffer;
        int maxLine = Math.Max(0, basis.Text.LineCount - 1);
        var anchored = ImmutableArray.CreateBuilder<AnchoredBlockZone>(batch.Items.Length);
        foreach (BlockZone block in batch.Items)
        {
            int line = Math.Clamp(block.AnchorLine, 0, maxLine);
            Anchor lineAnchor = basis.CreateAnchor(basis.Text.GetLineSpan(line).Start, Affinity.Backward);
            anchored.Add(new AnchoredBlockZone(block.Id, lineAnchor, block.Placement, block.Payload, block.HeightMode));
        }

        return SessionReduction.Applied(state with { Blocks = anchored.MoveToImmutable() });
    }

    public static SessionReduction SetLineHighlights(EditorSessionState state, VersionedBatch<LineHighlight> batch)
    {
        if (batch.IsEmpty)
        {
            return state.LineHighlights.IsEmpty
                ? SessionReduction.NoOp(state)
                : SessionReduction.Applied(state with { LineHighlights = [] });
        }

        CollaborativeBuffer basis = batch.Basis.Buffer;
        int maxLine = Math.Max(0, basis.Text.LineCount - 1);
        var anchored = ImmutableArray.CreateBuilder<AnchoredLineHighlight>(batch.Items.Length);
        foreach (LineHighlight h in batch.Items)
        {
            int line = Math.Clamp(h.DocumentLine, 0, maxLine);
            Anchor lineAnchor = basis.CreateAnchor(basis.Text.GetLineSpan(line).Start, Affinity.Backward);
            anchored.Add(new AnchoredLineHighlight(lineAnchor, h.Background));
        }

        return SessionReduction.Applied(state with { LineHighlights = anchored.MoveToImmutable() });
    }

    public static SessionReduction InsertSnippet(
        EditorSessionState state,
        string snippetText,
        Interval<ByteOffset> replaceSpan)
    {
        if (state.IsReadOnly)
            return SessionReduction.RejectedReadOnly(state);

        ParsedSnippet parsed = SnippetParser.Parse(snippetText);
        ByteOffset insertStart = replaceSpan.Start;
        AnchoredInterval anchoredTarget = AnchoredInterval.Capture(state.Document.Buffer, replaceSpan);

        SessionReduction insertTr = ReduceReplaceAnchored(state, anchoredTarget, parsed.ExpandedText, explicitAfterSelections: null);
        if (insertTr.Result.Value is not DispatchApplied)
            return insertTr;

        EditorSessionState nextState = insertTr.State;
        TabstopState tabstops = ActiveTabstops.FromParsedSnippet(nextState.Document.Buffer, parsed, insertStart);
        if (tabstops.Value is not ActiveTabstops active)
            return insertTr;

        SelectionSet firstStopSelections = active.ResolveActiveSelections(nextState.Document.Buffer);
        TabstopState finalSession = active.Groups.Length == 1 && active.Groups[0].Index == 0
            ? TabstopState.None
            : tabstops;

        return insertTr with
        {
            State = nextState with
            {
                Selections = firstStopSelections.SnapTo(nextState.Text),
                Tabstops = finalSession
            }
        };
    }

    public static SessionReduction BeginLinkedEdit(EditorSessionState state, ImmutableArray<Interval<ByteOffset>> spans)
    {
        if (state.IsReadOnly)
            return SessionReduction.RejectedReadOnly(state);

        TabstopState tabstops = ActiveTabstops.FromLinkedSpans(state.Document.Buffer, spans.AsSpan());
        if (tabstops.Value is not ActiveTabstops active)
            return SessionReduction.NoOp(state);

        SelectionSet selections = active.ResolveActiveSelections(state.Document.Buffer).SnapTo(state.Text);
        return SessionReduction.Applied(
            state.WithNavigation(selections) with { Tabstops = tabstops },
            RevealPrimaryCaretEffect.Instance);
    }

    public static SessionReduction StepTabstop(EditorSessionState state, int delta)
    {
        if (state.Tabstops.Value is not ActiveTabstops active)
            return SessionReduction.NoOp(state);

        int nextIdx = active.ActiveGroupIndex + (delta >= 0 ? 1 : -1);
        if (nextIdx < 0)
            return SessionReduction.NoOp(state);

        if (nextIdx >= active.Groups.Length)
            return SessionReduction.Applied(state with { Tabstops = TabstopState.None });

        ActiveTabstops advanced = active.WithActiveGroupExpanded(state.Document.Buffer, nextIdx);
        SelectionSet selections = advanced.ResolveActiveSelections(state.Document.Buffer).SnapTo(state.Text);
        TabstopState finalTabstops = advanced.CurrentGroup.Index == 0 ? TabstopState.None : advanced;

        return SessionReduction.Applied(
            state.WithNavigation(selections) with { Tabstops = finalTabstops },
            RevealPrimaryCaretEffect.Instance);
    }

    public static SessionReduction OpenSearch(EditorSessionState state, bool expandReplace)
    {
        SelectionRange primary = state.Selections.Primary;
        string initialQuery = string.Empty;
        if (!primary.IsCaret)
        {
            string selected = state.Text.DecodeSlice(primary.Span);
            if (!selected.Contains('\n') && selected.Length <= 128)
                initialQuery = selected;
        }

        if (state.Search.Value is SearchOpen existing)
        {
            string query = string.IsNullOrEmpty(initialQuery) ? existing.Query : initialQuery;
            bool expanded = expandReplace || existing.IsReplaceExpanded;
            ImmutableArray<AnchoredInterval> scope = NormalizeSelectionScope(state, existing.Options, existing.SelectionScope);
            return BuildSearchUpdateReduction(state, query, existing.Replacement, existing.Options, expanded, scope, focusSearch: true);
        }

        return BuildSearchUpdateReduction(
            state,
            initialQuery,
            string.Empty,
            SearchOptions.Default,
            expandReplace,
            selectionScope: [],
            focusSearch: true);
    }

    public static SessionReduction UpdateSearch(
        EditorSessionState state,
        string query,
        string replacement,
        SearchOptions options,
        bool isReplaceExpanded)
    {
        SearchOpen current = state.Search.Value as SearchOpen
            ?? new SearchOpen(string.Empty, string.Empty, SearchOptions.Default, false, [], -1, string.Empty, false, []);

        ImmutableArray<AnchoredInterval> nextScope;
        if (!options.SearchInSelection)
            nextScope = [];
        else if (!current.Options.SearchInSelection || current.SelectionScope.IsDefaultOrEmpty)
            nextScope = CaptureSelectionScope(state);
        else
            nextScope = current.SelectionScope;

        return BuildSearchUpdateReduction(state, query, replacement, options, isReplaceExpanded, nextScope, focusSearch: false);
    }

    public static SessionReduction StepSearchMatch(EditorSessionState state, int delta)
    {
        if (state.Search.Value is not SearchOpen { Matches.IsEmpty: false } open)
            return SessionReduction.NoOp(state);

        int count = open.Matches.Length;
        int cur = open.ActiveMatchIndex < 0 ? 0 : open.ActiveMatchIndex;
        int nextIdx = ((cur + (delta >= 0 ? 1 : -1)) % count + count) % count;
        Interval<ByteOffset> match = open.Matches[nextIdx];

        EditorSessionState nextState = state.WithNavigation(SelectionSet.Single(new SelectionRange(match.Start, match.End))) with
        {
            Search = open with { ActiveMatchIndex = nextIdx }
        };

        return SessionReduction.Applied(nextState, new RevealByteSpanEffect(match));
    }

    public static SessionReduction ReplaceCurrentMatch(EditorSessionState state)
    {
        if (state.IsReadOnly)
            return SessionReduction.RejectedReadOnly(state);

        if (state.Search.Value is not SearchOpen { Matches.IsEmpty: false } open)
            return SessionReduction.NoOp(state);

        int idx = Math.Clamp(open.ActiveMatchIndex, 0, open.Matches.Length - 1);
        Interval<ByteOffset> targetSpan = open.Matches[idx];
        Rope replacementRope = SearchEngine.BuildSingleReplacement(
            state.Text,
            targetSpan,
            open.Query,
            open.Replacement,
            open.Options);

        var cs = ChangeSet.Single(state.Text.ByteLength, new Splice(targetSpan.Start, state.Text.Slice(targetSpan), replacementRope));
        ByteOffset postCaret = targetSpan.Start + replacementRope.ByteLength;
        SessionReduction editTr = ReduceApplyChangeSet(state, cs, SelectionSet.Caret(postCaret));
        if (editTr.Result.Value is not DispatchApplied)
            return editTr;

        EditorSessionState afterEdit = editTr.State;
        if (afterEdit.Search.Value is SearchOpen { Matches.IsEmpty: false } nextOpen)
        {
            int nextIdx = SearchEngine.SelectNearestMatchIndex(nextOpen.Matches, postCaret);
            Interval<ByteOffset> nextMatch = nextOpen.Matches[nextIdx];
            afterEdit = afterEdit with
            {
                Selections = SelectionSet.Single(new SelectionRange(nextMatch.Start, nextMatch.End)),
                Search = nextOpen with { ActiveMatchIndex = nextIdx }
            };
            return new SessionReduction(
                afterEdit,
                new DispatchReplaced(1),
                editTr.Commit,
                [new RevealByteSpanEffect(nextMatch)]);
        }

        return editTr with { Result = new DispatchReplaced(1) };
    }

    public static SessionReduction ReplaceAllMatches(EditorSessionState state)
    {
        if (state.IsReadOnly)
            return SessionReduction.RejectedReadOnly(state);

        if (state.Search.Value is not SearchOpen { Matches.IsEmpty: false } open)
            return SessionReduction.NoOp(state);

        ImmutableArray<Rope> replacements = SearchEngine.BuildBatchReplacements(
            state.Text,
            open.Matches,
            open.Query,
            open.Replacement,
            open.Options);

        var splices = new Splice[open.Matches.Length];
        for (int i = 0; i < open.Matches.Length; i++)
        {
            Interval<ByteOffset> m = open.Matches[i];
            splices[i] = new Splice(m.Start, state.Text.Slice(m), replacements[i]);
        }

        int replacedCount = splices.Length;
        var cs = ChangeSet.Create(state.Text.ByteLength, splices);
        SessionReduction editTr = ReduceApplyChangeSet(state, cs, explicitAfterSelections: null);
        if (editTr.Result.Value is not DispatchApplied)
            return editTr;

        return editTr with { Result = new DispatchReplaced(replacedCount) };
    }

    public static SessionReduction ReduceEscape(EditorSessionState state)
    {
        if (state.GhostText.IsActive)
            return SessionReduction.Applied(state with { GhostText = GhostTextState.None });

        if (state.Tabstops.IsActive)
            return SessionReduction.Applied(state with { Tabstops = TabstopState.None });

        if (state.Selections.Count > 1)
            return SessionReduction.Applied(state.WithNavigation(SelectionSet.Single(state.Selections.Primary)));

        if (state.Search.IsOpen)
        {
            return SessionReduction.Applied(
                state with { Search = SearchState.Closed },
                FocusEditorSurfaceEffect.Instance);
        }

        if (!state.Selections.Primary.IsCaret)
        {
            SelectionRange primary = state.Selections.Primary;
            return SessionReduction.Applied(
                state.WithNavigation(SelectionSet.Caret(primary.Head, headAffinity: primary.HeadAffinity)));
        }

        return SessionReduction.NoOp(state);
    }

    private static SessionReduction ReduceSelect(EditorSessionState state, SelectionSet selections)
    {
        SelectionSet canonical = selections.SnapTo(state.Text);
        return canonical == state.Selections && !state.Composition.IsActive
            ? SessionReduction.Applied(state, RevealPrimaryCaretEffect.Instance)
            : SessionReduction.Applied(state.WithNavigation(canonical), RevealPrimaryCaretEffect.Instance);
    }

    private static SessionReduction ReduceMove(
        EditorSessionState state,
        TextMotion motion,
        SelectionMode mode,
        IDisplayNavigator navigator)
    {
        Rope text = state.Text;
        var nextRanges = new SelectionRange[state.Selections.Count];
        for (int i = 0; i < state.Selections.Count; i++)
            nextRanges[i] = MoveSingleRange(text, state.Selections.Ranges[i], motion, mode, navigator);

        SelectionSet canonical = SelectionSet.Canonicalize(nextRanges, state.Selections.PrimaryIndex);
        return SessionReduction.Applied(state.WithNavigation(canonical), RevealPrimaryCaretEffect.Instance);
    }

    private static SelectionRange MoveSingleRange(
        Rope text,
        SelectionRange range,
        TextMotion motion,
        SelectionMode mode,
        IDisplayNavigator navigator) => motion.Value switch
    {
        StepMotion(var dir, var unit) => MoveStep(text, range, dir, unit, mode, navigator),
        VerticalMotion(var vDir, var lineDelta) => MoveVertical(text, range, vDir, lineDelta, mode, navigator),
        _ => throw new ArgumentOutOfRangeException(nameof(motion))
    };

    private static SelectionRange MoveStep(
        Rope text,
        SelectionRange range,
        StepDirection dir,
        TextUnit unit,
        SelectionMode mode,
        IDisplayNavigator navigator)
    {
        if (mode == SelectionMode.Collapse && !range.IsCaret && unit == TextUnit.Grapheme)
            return range.Collapse(dir);

        if (unit == TextUnit.LineBoundary)
        {
            VisualCaret boundary = navigator.StepLineBoundary(text, range.Head, range.HeadAffinity, dir);
            return mode == SelectionMode.Extend
                ? new SelectionRange(range.Anchor, boundary.Offset, SelectionRange.NoGoalColumn, boundary.HeadAffinity)
                : SelectionRange.Caret(boundary.Offset, SelectionRange.NoGoalColumn, boundary.HeadAffinity);
        }

        ByteOffset movedHead = TextSegmentation.Step(text, range.Head, dir, unit);
        return mode == SelectionMode.Extend
            ? new SelectionRange(range.Anchor, movedHead)
            : SelectionRange.Caret(movedHead);
    }

    private static SelectionRange MoveVertical(
        Rope text,
        SelectionRange range,
        VerticalDirection vDir,
        int lineDelta,
        SelectionMode mode,
        IDisplayNavigator navigator)
    {
        int delta = vDir == VerticalDirection.Up ? -Math.Max(1, lineDelta) : Math.Max(1, lineDelta);
        VisualCaret moved = navigator.StepVertical(text, range, delta);
        return mode == SelectionMode.Extend
            ? new SelectionRange(range.Anchor, moved.Offset, moved.GoalColumn, moved.HeadAffinity)
            : SelectionRange.Caret(moved.Offset, moved.GoalColumn, moved.HeadAffinity);
    }

    private static SessionReduction ReduceDelete(
        EditorSessionState state,
        TextMotion motion,
        IDisplayNavigator navigator)
    {
        Rope text = state.Text;
        var deleteIntervals = new List<Interval<ByteOffset>>(state.Selections.Count);
        bool isBackwardGrapheme = motion.Value is StepMotion(StepDirection.Backward, TextUnit.Grapheme);

        foreach (SelectionRange range in state.Selections.Ranges)
        {
            if (!range.IsCaret)
            {
                deleteIntervals.Add(range.Span);
                continue;
            }

            if (isBackwardGrapheme &&
                state.Options.AutoClosePairs &&
                range.Head.Value > 0 &&
                range.Head < text.ByteLength &&
                text.TryGetByteAt(range.Head - 1, out byte prevB) && prevB < 0x80 &&
                text.TryGetByteAt(range.Head, out byte nextB) && nextB < 0x80 &&
                TryGetClosingPair(state.Options.AutoClosingPairs, (char)prevB, out char expectedClose) &&
                expectedClose == (char)nextB)
            {
                deleteIntervals.Add(new Interval<ByteOffset>(range.Head - 1, range.Head + 1));
                continue;
            }

            ByteOffset target = motion.Value switch
            {
                StepMotion(var dir, TextUnit.LineBoundary) =>
                    navigator.StepLineBoundary(text, range.Head, range.HeadAffinity, dir).Offset,
                StepMotion(var dir, var unit) => TextSegmentation.Step(text, range.Head, dir, unit),
                VerticalMotion(var vDir, var lines) =>
                    MoveSingleRange(text, range, new VerticalMotion(vDir, lines), SelectionMode.Extend, navigator).Head,
                _ => throw new ArgumentOutOfRangeException(nameof(motion))
            };

            ByteOffset min = ByteOffset.Min(range.Head, target);
            ByteOffset max = ByteOffset.Max(range.Head, target);
            if (min < max)
                deleteIntervals.Add(new Interval<ByteOffset>(min, max));
        }

        return ApplyDeleteIntervals(state, deleteIntervals);
    }

    private static SessionReduction ReduceCutLineOrSelection(EditorSessionState state)
    {
        if (!state.Selections.Ranges.All(static r => r.IsCaret))
            return ReduceDelete(state, new StepMotion(StepDirection.Backward, TextUnit.Grapheme), LogicalDisplayNavigator.Instance);

        Rope text = state.Text;
        if (text.IsEmpty)
            return SessionReduction.NoOp(state);

        var lineNumbers = new SortedSet<int>();
        foreach (SelectionRange r in state.Selections.Ranges)
            lineNumbers.Add(text.ToPosition(r.Head).Line);

        var deleteIntervals = new List<Interval<ByteOffset>>(lineNumbers.Count);
        foreach (int line in lineNumbers)
        {
            Interval<ByteOffset> lineSpan = text.GetLineSpan(line);
            if (line + 1 < text.LineCount)
                deleteIntervals.Add(new Interval<ByteOffset>(lineSpan.Start, lineSpan.End + 1));
            else if (line > 0)
                deleteIntervals.Add(new Interval<ByteOffset>(lineSpan.Start - 1, lineSpan.End));
            else if (!lineSpan.IsEmpty)
                deleteIntervals.Add(lineSpan);
        }

        return ApplyDeleteIntervals(state, deleteIntervals);
    }

    private static SessionReduction ApplyDeleteIntervals(EditorSessionState state, List<Interval<ByteOffset>> deleteIntervals)
    {
        if (deleteIntervals.Count == 0)
            return SessionReduction.NoOp(state);

        Rope text = state.Text;
        deleteIntervals.Sort(static (a, b) => a.Start.CompareTo(b.Start));
        var mergedSpans = new List<Interval<ByteOffset>>(deleteIntervals.Count);
        foreach (Interval<ByteOffset> span in deleteIntervals)
        {
            if (mergedSpans.Count > 0 && mergedSpans[^1].End >= span.Start)
                mergedSpans[^1] = mergedSpans[^1].Hull(span);
            else
                mergedSpans.Add(span);
        }

        var splices = new Splice[mergedSpans.Count];
        var nextCarets = new SelectionRange[mergedSpans.Count];
        int deltaAcc = 0;

        for (int i = 0; i < mergedSpans.Count; i++)
        {
            Interval<ByteOffset> span = mergedSpans[i];
            Rope deleted = text.Slice(span);
            splices[i] = new Splice(span.Start, deleted, Rope.Empty);
            nextCarets[i] = SelectionRange.Caret(span.Start + deltaAcc);
            deltaAcc -= deleted.ByteLength.Value;
        }

        var changeSet = ChangeSet.Create(text.ByteLength, splices);
        SelectionSet nextSelections = SelectionSet.Canonicalize(nextCarets, Math.Min(state.Selections.PrimaryIndex, nextCarets.Length - 1));
        return CommitLocalBufferEdit(state, changeSet, nextSelections, coalesceTyping: false);
    }

    private static SessionReduction ReduceApplyChangeSet(
        EditorSessionState state,
        ChangeSet changes,
        SelectionSet? explicitAfterSelections)
    {
        if (changes.SourceLength != state.Text.ByteLength || changes.IsIdentity)
            return SessionReduction.NoOp(state);

        Rope nextText = changes.Apply(state.Text);
        SelectionSet nextSelections = explicitAfterSelections is not null
            ? explicitAfterSelections.SnapTo(nextText)
            : state.Selections.Map(changes, nextText);

        return CommitLocalBufferEdit(state, changes, nextSelections, coalesceTyping: false);
    }

    private static SessionReduction ReduceReplaceAnchored(
        EditorSessionState state,
        AnchoredInterval target,
        Rope replacement,
        SelectionSet? explicitAfterSelections)
    {
        Interval<ByteOffset> resolved = target.Resolve(state.Document.Buffer);
        Rope deleted = state.Text.Slice(resolved);
        if (deleted.IsEmpty && replacement.IsEmpty)
            return SessionReduction.NoOp(state);

        var cs = ChangeSet.Single(state.Text.ByteLength, new Splice(resolved.Start, deleted, replacement));
        SelectionSet afterSel = explicitAfterSelections ?? SelectionSet.Caret(resolved.Start + replacement.ByteLength);
        return ReduceApplyChangeSet(state, cs, afterSel);
    }

    private static SessionReduction ReducePaste(EditorSessionState state, Rope pasted, bool isWholeLine)
    {
        if (pasted.IsEmpty)
            return SessionReduction.NoOp(state);

        Rope text = state.Text;

        if (isWholeLine && state.Selections.IsSingleCaret)
        {
            ByteOffset head = state.Selections.Primary.Head;
            int line = text.ToPosition(head).Line;
            ByteOffset lineStart = text.GetLineSpan(line).Start;
            Rope normalizedLine = pasted.TryGetByteAt(pasted.ByteLength - 1, out byte lastB) && lastB == (byte)'\n'
                ? pasted
                : pasted + Rope.Newline;

            var changeSet = ChangeSet.Single(text.ByteLength, new Splice(lineStart, Rope.Empty, normalizedLine));
            SelectionSet nextSelections = SelectionSet.Caret(head + normalizedLine.ByteLength, state.Selections.Primary.GoalColumn);
            return CommitLocalBufferEdit(state, changeSet, nextSelections, coalesceTyping: false);
        }

        if (!isWholeLine && state.Selections.Count > 1 && pasted.LineCount == state.Selections.Count)
        {
            var splices = new Splice[state.Selections.Count];
            var nextRanges = new SelectionRange[state.Selections.Count];
            int deltaAcc = 0;

            for (int i = 0; i < state.Selections.Count; i++)
            {
                SelectionRange range = state.Selections.Ranges[i];
                Interval<ByteOffset> span = range.Span;
                Rope deleted = text.Slice(span);
                Rope linePiece = pasted.SliceLine(i);

                splices[i] = new Splice(span.Start, deleted, linePiece);
                nextRanges[i] = SelectionRange.Caret(span.Start + deltaAcc + linePiece.ByteLength);
                deltaAcc += linePiece.ByteLength - deleted.ByteLength;
            }

            var changeSet = ChangeSet.Create(text.ByteLength, splices);
            SelectionSet nextSelections = SelectionSet.Canonicalize(nextRanges, state.Selections.PrimaryIndex);
            return CommitLocalBufferEdit(state, changeSet, nextSelections, coalesceTyping: false);
        }

        return ReduceInsert(state, pasted, allowAutoPair: false, coalesce: false);
    }

    private static SessionReduction ReduceInsert(
        EditorSessionState state,
        Rope inserted,
        bool allowAutoPair,
        bool coalesce)
    {
        if (inserted.IsEmpty && state.Selections.Ranges.All(static r => r.IsCaret))
            return SessionReduction.NoOp(state);

        Rope text = state.Text;
        string pairs = state.Options.AutoClosingPairs;
        bool isSingleAscii = inserted.ByteLength.Value == 1 && inserted.TryGetByteAt(ByteOffset.Zero, out byte insByte) && insByte < 0x80;
        char singleChar = isSingleAscii ? (char)inserted.ToUtf8Array()[0] : '\0';
        bool hasClosingPair = allowAutoPair && isSingleAscii && TryGetClosingPair(pairs, singleChar, out char matchedClose);
        char closingChar = hasClosingPair && TryGetClosingPair(pairs, singleChar, out char c) ? c : '\0';

        var splices = new List<Splice>(state.Selections.Count);
        var nextRanges = new SelectionRange[state.Selections.Count];
        int deltaAcc = 0;

        for (int i = 0; i < state.Selections.Count; i++)
        {
            SelectionRange range = state.Selections.Ranges[i];
            Interval<ByteOffset> span = range.Span;
            Rope deleted = text.Slice(span);

            if (allowAutoPair &&
                isSingleAscii &&
                IsClosingPairChar(pairs, singleChar) &&
                range.IsCaret &&
                span.Start < text.ByteLength &&
                text.TryGetByteAt(span.Start, out byte byteAtCaret) &&
                byteAtCaret == (byte)singleChar)
            {
                nextRanges[i] = SelectionRange.Caret(span.Start + deltaAcc + 1);
            }
            else if (hasClosingPair && !range.IsCaret && state.Options.AutoSurroundSelection)
            {
                Rope closeRope = Rope.FromChars([closingChar]);
                Rope wrapped = inserted + deleted + closeRope;
                splices.Add(new Splice(span.Start, deleted, wrapped));

                ByteOffset innerStart = span.Start + deltaAcc + inserted.ByteLength;
                ByteOffset innerEnd = innerStart + deleted.ByteLength;
                nextRanges[i] = range.IsReversed
                    ? new SelectionRange(innerEnd, innerStart)
                    : new SelectionRange(innerStart, innerEnd);
                deltaAcc += wrapped.ByteLength - deleted.ByteLength;
            }
            else if (hasClosingPair &&
                     range.IsCaret &&
                     ShouldAutoCloseAtCaret(text, state.Document.StyleLayers, span.Start, singleChar, closingChar))
            {
                Rope pair = inserted + Rope.FromChars([closingChar]);
                splices.Add(new Splice(span.Start, Rope.Empty, pair));
                nextRanges[i] = SelectionRange.Caret(span.Start + deltaAcc + inserted.ByteLength);
                deltaAcc += pair.ByteLength.Value;
            }
            else
            {
                splices.Add(new Splice(span.Start, deleted, inserted));
                nextRanges[i] = SelectionRange.Caret(span.Start + deltaAcc + inserted.ByteLength);
                deltaAcc += inserted.ByteLength - deleted.ByteLength;
            }
        }

        SelectionSet finalSelections = SelectionSet.Canonicalize(nextRanges, state.Selections.PrimaryIndex);
        if (splices.Count == 0)
            return SessionReduction.Applied(state.WithNavigation(finalSelections), RevealPrimaryCaretEffect.Instance);

        var changeSet = ChangeSet.Create(text.ByteLength, CollectionsMarshal.AsSpan(splices));
        bool shouldCoalesce = coalesce &&
                              inserted.Summary.Lines == 0 &&
                              !inserted.TryFindNext(" "u8, ByteOffset.Zero, wrapAround: false, out _);

        return CommitLocalBufferEdit(state, changeSet, finalSelections, shouldCoalesce);
    }

    private static SessionReduction ReduceInsertNewline(EditorSessionState state)
    {
        Rope text = state.Text;
        string indentUnit = state.Options.InsertSpaces
            ? new string(' ', Math.Max(1, state.Options.TabSize))
            : "\t";

        var splices = new Splice[state.Selections.Count];
        var nextRanges = new SelectionRange[state.Selections.Count];
        int deltaAcc = 0;

        for (int i = 0; i < state.Selections.Count; i++)
        {
            SelectionRange range = state.Selections.Ranges[i];
            Interval<ByteOffset> span = range.Span;
            Rope deleted = text.Slice(span);

            int startLine = text.ToPosition(span.Start).Line;
            string leadingIndent = ExtractLeadingWhitespace(text, startLine);

            bool prevIsOpenBlock = state.Options.SmartEnter &&
                                   span.Start.Value > 0 &&
                                   text.TryGetByteAt(span.Start - 1, out byte prevCh) &&
                                   prevCh < 0x80 &&
                                   IsOpeningBlockChar(state.Options.IndentBlockPairs, (char)prevCh, out char expectedBlockClose);
            char blockClose = prevIsOpenBlock && text.TryGetByteAt(span.Start - 1, out byte pCh) && IsOpeningBlockChar(state.Options.IndentBlockPairs, (char)pCh, out char bc)
                ? bc
                : '\0';

            bool nextMatchesCloseBlock = prevIsOpenBlock &&
                                         span.End < text.ByteLength &&
                                         text.TryGetByteAt(span.End, out byte nextCh) &&
                                         nextCh == (byte)blockClose;

            Rope inserted;
            int caretOffsetInsideInsert;
            if (nextMatchesCloseBlock)
            {
                string innerLine = "\n" + leadingIndent + indentUnit;
                string closingLine = "\n" + leadingIndent;
                inserted = Rope.FromChars(innerLine + closingLine);
                caretOffsetInsideInsert = Encoding.UTF8.GetByteCount(innerLine);
            }
            else
            {
                string extra = prevIsOpenBlock ? indentUnit : string.Empty;
                inserted = Rope.FromChars("\n" + leadingIndent + extra);
                caretOffsetInsideInsert = inserted.ByteLength.Value;
            }

            splices[i] = new Splice(span.Start, deleted, inserted);
            nextRanges[i] = SelectionRange.Caret(span.Start + deltaAcc + caretOffsetInsideInsert);
            deltaAcc += inserted.ByteLength - deleted.ByteLength;
        }

        var changeSet = ChangeSet.Create(text.ByteLength, splices);
        SelectionSet finalSelections = SelectionSet.Canonicalize(nextRanges, state.Selections.PrimaryIndex);
        return CommitLocalBufferEdit(state, changeSet, finalSelections, coalesceTyping: false);
    }

    private static SessionReduction ReduceIndent(EditorSessionState state, StepDirection direction)
    {
        Rope text = state.Text;
        int tabSize = Math.Max(1, state.Options.TabSize);
        string indentStr = state.Options.InsertSpaces ? new string(' ', tabSize) : "\t";
        Rope indentRope = Rope.FromChars(indentStr);

        if (direction == StepDirection.Forward &&
            state.Selections.Ranges.All(r => r.IsCaret || text.ToPosition(r.Start).Line == text.ToPosition(r.End).Line))
        {
            return ReduceInsert(state, indentRope, allowAutoPair: false, coalesce: false);
        }

        var targetLines = new SortedSet<int>();
        foreach (SelectionRange range in state.Selections.Ranges)
        {
            int sLine = text.ToPosition(range.Start).Line;
            int eLine = text.ToPosition(range.End).Line;
            if (!range.IsCaret && eLine > sLine && text.ToPosition(range.End).Column == 0)
                eLine--;

            for (int line = sLine; line <= eLine; line++)
                targetLines.Add(line);
        }

        var splices = new List<Splice>(targetLines.Count);
        foreach (int line in targetLines)
        {
            Interval<ByteOffset> lineSpan = text.GetLineSpan(line);
            if (direction == StepDirection.Forward)
            {
                if (!lineSpan.IsEmpty || targetLines.Count == 1)
                    splices.Add(new Splice(lineSpan.Start, Rope.Empty, indentRope));
            }
            else
            {
                int removeBytes = CountOutdentBytes(text, lineSpan, tabSize);
                if (removeBytes > 0)
                {
                    var delSpan = new Interval<ByteOffset>(lineSpan.Start, lineSpan.Start + removeBytes);
                    splices.Add(new Splice(lineSpan.Start, text.Slice(delSpan), Rope.Empty));
                }
            }
        }

        if (splices.Count == 0)
            return SessionReduction.NoOp(state);

        var changeSet = ChangeSet.Create(text.ByteLength, CollectionsMarshal.AsSpan(splices));
        Rope nextText = changeSet.Apply(text);
        SelectionSet nextSelections = state.Selections.Map(changeSet, nextText);
        return CommitLocalBufferEdit(state, changeSet, nextSelections, coalesceTyping: false);
    }

    private static SessionReduction ReduceAddCaretVertical(
        EditorSessionState state,
        VerticalDirection direction,
        IDisplayNavigator navigator)
    {
        Rope text = state.Text;
        SelectionRange anchorCaret = direction == VerticalDirection.Up
            ? state.Selections.Ranges[0]
            : state.Selections.Ranges[^1];

        int delta = direction == VerticalDirection.Up ? -1 : 1;
        VisualCaret moved = navigator.StepVertical(text, anchorCaret, delta);
        if (moved.Offset == anchorCaret.Head && moved.HeadAffinity == anchorCaret.HeadAffinity)
            return SessionReduction.NoOp(state);

        SelectionRange added = SelectionRange.Caret(moved.Offset, moved.GoalColumn, moved.HeadAffinity);
        var combined = new SelectionRange[state.Selections.Count + 1];
        state.Selections.Ranges.CopyTo(combined, 0);
        combined[^1] = added;

        SelectionSet canonical = SelectionSet.Canonicalize(combined, primaryIndex: combined.Length - 1);
        return SessionReduction.Applied(state.WithNavigation(canonical), RevealPrimaryCaretEffect.Instance);
    }

    private static SessionReduction ReduceSelectNextMatch(EditorSessionState state)
    {
        Rope text = state.Text;
        SelectionRange primary = state.Selections.Primary;

        if (primary.IsCaret)
        {
            Interval<ByteOffset> word = TextSegmentation.WordAt(text, primary.Head);
            if (word.IsEmpty)
                return SessionReduction.NoOp(state);

            var expanded = new SelectionRange[state.Selections.Count];
            state.Selections.Ranges.CopyTo(expanded, 0);
            expanded[state.Selections.PrimaryIndex] = new SelectionRange(word.Start, word.End);
            SelectionSet canonical = SelectionSet.Canonicalize(expanded, state.Selections.PrimaryIndex);
            return SessionReduction.Applied(state.WithNavigation(canonical), RevealPrimaryCaretEffect.Instance);
        }

        byte[] needle = text.Slice(primary.Span).ToUtf8Array();
        ByteOffset searchStart = state.Selections.Ranges[^1].End;

        if (!text.TryFindNext(needle, searchStart, wrapAround: true, out Interval<ByteOffset> match))
            return SessionReduction.NoOp(state);

        foreach (SelectionRange existing in state.Selections.Ranges)
        {
            if (existing.Span == match)
                return SessionReduction.NoOp(state);
        }

        var nextRanges = new SelectionRange[state.Selections.Count + 1];
        state.Selections.Ranges.CopyTo(nextRanges, 0);
        nextRanges[^1] = primary.IsReversed
            ? new SelectionRange(match.End, match.Start)
            : new SelectionRange(match.Start, match.End);

        SelectionSet nextSelections = SelectionSet.Canonicalize(nextRanges, primaryIndex: nextRanges.Length - 1);
        return SessionReduction.Applied(state.WithNavigation(nextSelections), RevealPrimaryCaretEffect.Instance);
    }

    private static SessionReduction ReduceToggleLineComment(EditorSessionState state, string prefix)
    {
        if (string.IsNullOrEmpty(prefix))
            return SessionReduction.NoOp(state);

        Rope text = state.Text;
        var lines = new SortedSet<int>();
        foreach (SelectionRange r in state.Selections.Ranges)
        {
            int s = text.ToPosition(r.Start).Line;
            int e = text.ToPosition(r.End).Line;
            if (!r.IsCaret && e > s && text.ToPosition(r.End).Column == 0)
                e--;
            for (int l = s; l <= e; l++)
                lines.Add(l);
        }

        bool allCommented = true;
        int minIndentBytes = int.MaxValue;
        var nonBlankLines = new List<int>(lines.Count);

        foreach (int line in lines)
        {
            string lineStr = text.DecodeSlice(text.GetLineSpan(line));
            int ws = 0;
            while (ws < lineStr.Length && (lineStr[ws] == ' ' || lineStr[ws] == '\t'))
                ws++;

            if (ws == lineStr.Length)
                continue;

            nonBlankLines.Add(line);
            minIndentBytes = Math.Min(minIndentBytes, ws);
            if (!lineStr.AsSpan(ws).StartsWith(prefix, StringComparison.Ordinal))
                allCommented = false;
        }

        if (nonBlankLines.Count == 0)
            return SessionReduction.NoOp(state);

        var splices = new List<Splice>(nonBlankLines.Count);
        Rope commentInsert = Rope.FromChars(prefix + " ");

        foreach (int line in nonBlankLines)
        {
            Interval<ByteOffset> lineSpan = text.GetLineSpan(line);
            string lineStr = text.DecodeSlice(lineSpan);
            if (allCommented)
            {
                int ws = 0;
                while (ws < lineStr.Length && (lineStr[ws] == ' ' || lineStr[ws] == '\t'))
                    ws++;

                int removeLen = prefix.Length;
                if (ws + removeLen < lineStr.Length && lineStr[ws + removeLen] == ' ')
                    removeLen++;

                ByteOffset delStart = lineSpan.Start + ws;
                var delSpan = new Interval<ByteOffset>(delStart, delStart + removeLen);
                splices.Add(new Splice(delStart, text.Slice(delSpan), Rope.Empty));
            }
            else
            {
                ByteOffset insPos = lineSpan.Start + minIndentBytes;
                splices.Add(new Splice(insPos, Rope.Empty, commentInsert));
            }
        }

        var changeSet = ChangeSet.Create(text.ByteLength, CollectionsMarshal.AsSpan(splices));
        Rope nextText = changeSet.Apply(text);
        SelectionSet nextSelections = state.Selections.Map(changeSet, nextText);
        return CommitLocalBufferEdit(state, changeSet, nextSelections, coalesceTyping: false);
    }

    private static SessionReduction ReduceMoveSelectedLines(EditorSessionState state, VerticalDirection direction)
    {
        Rope text = state.Text;
        var (firstLine, lastLine) = GetEnclosingLineRange(text, state.Selections);

        if (direction == VerticalDirection.Up)
        {
            if (firstLine <= 0)
                return SessionReduction.NoOp(state);

            Interval<ByteOffset> aboveSpan = text.GetLineSpan(firstLine - 1);
            ByteOffset blockStart = text.GetLineSpan(firstLine).Start;
            ByteOffset blockEnd = text.GetLineSpan(lastLine).End;

            Rope aboveLine = text.Slice(aboveSpan);
            Rope movingBlock = text.Slice(new Interval<ByteOffset>(blockStart, blockEnd));
            var fullSpan = new Interval<ByteOffset>(aboveSpan.Start, blockEnd);
            Rope replaced = movingBlock + Rope.Newline + aboveLine;

            var cs = ChangeSet.Single(text.ByteLength, new Splice(fullSpan.Start, text.Slice(fullSpan), replaced));
            int shiftDelta = -(aboveLine.ByteLength.Value + 1);
            return CommitShiftedLineEdit(state, cs, shiftDelta);
        }
        else
        {
            if (lastLine >= text.LineCount - 1)
                return SessionReduction.NoOp(state);

            ByteOffset blockStart = text.GetLineSpan(firstLine).Start;
            ByteOffset blockEnd = text.GetLineSpan(lastLine).End;
            Interval<ByteOffset> belowSpan = text.GetLineSpan(lastLine + 1);

            Rope movingBlock = text.Slice(new Interval<ByteOffset>(blockStart, blockEnd));
            Rope belowLine = text.Slice(belowSpan);
            var fullSpan = new Interval<ByteOffset>(blockStart, belowSpan.End);
            Rope replaced = belowLine + Rope.Newline + movingBlock;

            var cs = ChangeSet.Single(text.ByteLength, new Splice(fullSpan.Start, text.Slice(fullSpan), replaced));
            int shiftDelta = belowLine.ByteLength.Value + 1;
            return CommitShiftedLineEdit(state, cs, shiftDelta);
        }
    }

    private static SessionReduction ReduceDuplicateLines(EditorSessionState state, VerticalDirection direction)
    {
        Rope text = state.Text;
        var (firstLine, lastLine) = GetEnclosingLineRange(text, state.Selections);
        ByteOffset blockStart = text.GetLineSpan(firstLine).Start;
        ByteOffset blockEnd = text.GetLineSpan(lastLine).End;
        Rope block = text.Slice(new Interval<ByteOffset>(blockStart, blockEnd));

        Rope inserted = Rope.Newline + block;
        var cs = ChangeSet.Single(text.ByteLength, new Splice(blockEnd, Rope.Empty, inserted));
        int shiftDelta = direction == VerticalDirection.Down ? inserted.ByteLength.Value : 0;
        return CommitShiftedLineEdit(state, cs, shiftDelta);
    }

    private static SessionReduction ReduceDeleteLines(EditorSessionState state)
    {
        Rope text = state.Text;
        if (text.IsEmpty)
            return SessionReduction.NoOp(state);

        var (firstLine, lastLine) = GetEnclosingLineRange(text, state.Selections);
        ByteOffset start = text.GetLineSpan(firstLine).Start;
        ByteOffset end = text.GetLineSpan(lastLine).End;

        Interval<ByteOffset> delSpan;
        if (lastLine + 1 < text.LineCount)
            delSpan = new Interval<ByteOffset>(start, end + 1);
        else if (firstLine > 0)
            delSpan = new Interval<ByteOffset>(start - 1, end);
        else
            delSpan = new Interval<ByteOffset>(start, end);

        if (delSpan.IsEmpty)
            return SessionReduction.NoOp(state);

        int goalCol = state.Selections.Primary.HasGoalColumn
            ? state.Selections.Primary.GoalColumn
            : text.ToPosition(state.Selections.Primary.Head).Column;

        var cs = ChangeSet.Single(text.ByteLength, new Splice(delSpan.Start, text.Slice(delSpan), Rope.Empty));
        Rope nextText = cs.Apply(text);
        int targetLine = Math.Clamp(firstLine, 0, Math.Max(0, nextText.LineCount - 1));
        ByteOffset nextCaret = nextText.ToByteOffset(new TextPosition(targetLine, goalCol));
        return CommitLocalBufferEdit(state, cs, SelectionSet.Caret(nextCaret, goalCol), coalesceTyping: false);
    }

    private static SessionReduction ReduceInsertLineBoundary(EditorSessionState state, VerticalDirection direction)
    {
        Rope text = state.Text;
        int primaryLine = text.ToPosition(state.Selections.Primary.Head).Line;
        string indent = ExtractLeadingWhitespace(text, primaryLine);
        Interval<ByteOffset> lineSpan = text.GetLineSpan(primaryLine);

        ChangeSet cs;
        ByteOffset nextCaret;
        if (direction == VerticalDirection.Up)
        {
            Rope payload = Rope.FromChars(indent + "\n");
            cs = ChangeSet.Single(text.ByteLength, new Splice(lineSpan.Start, Rope.Empty, payload));
            nextCaret = lineSpan.Start + Encoding.UTF8.GetByteCount(indent);
        }
        else
        {
            Rope payload = Rope.FromChars("\n" + indent);
            cs = ChangeSet.Single(text.ByteLength, new Splice(lineSpan.End, Rope.Empty, payload));
            nextCaret = lineSpan.End + payload.ByteLength;
        }

        return CommitLocalBufferEdit(state, cs, SelectionSet.Caret(nextCaret), coalesceTyping: false);
    }

    private static SessionReduction ReduceJoinLines(EditorSessionState state)
    {
        Rope text = state.Text;
        if (text.LineCount < 2)
            return SessionReduction.NoOp(state);

        var (firstLine, lastLine) = GetEnclosingLineRange(text, state.Selections);
        int joinEndLine = lastLine > firstLine ? lastLine : Math.Min(text.LineCount - 1, firstLine + 1);
        if (joinEndLine <= firstLine)
            return SessionReduction.NoOp(state);

        var splices = new List<Splice>(joinEndLine - firstLine);
        for (int line = firstLine; line < joinEndLine; line++)
        {
            Interval<ByteOffset> curSpan = text.GetLineSpan(line);
            Interval<ByteOffset> nextSpan = text.GetLineSpan(line + 1);

            ByteOffset delStart = curSpan.End;
            while (delStart > curSpan.Start &&
                   text.TryGetByteAt(delStart - 1, out byte trailWs) &&
                   (trailWs == (byte)' ' || trailWs == (byte)'\t'))
            {
                delStart = delStart - 1;
            }

            ByteOffset delEnd = nextSpan.Start;
            while (delEnd < nextSpan.End &&
                   text.TryGetByteAt(delEnd, out byte leadWs) &&
                   (leadWs == (byte)' ' || leadWs == (byte)'\t'))
            {
                delEnd = delEnd + 1;
            }

            bool needSpace = delStart > curSpan.Start && delEnd < nextSpan.End;
            Rope sep = needSpace ? Rope.FromUtf8(" "u8) : Rope.Empty;
            var joinSpan = new Interval<ByteOffset>(delStart, delEnd);
            splices.Add(new Splice(delStart, text.Slice(joinSpan), sep));
        }

        var cs = ChangeSet.Create(text.ByteLength, CollectionsMarshal.AsSpan(splices));
        Rope nextText = cs.Apply(text);
        SelectionSet nextSelections = state.Selections.Map(cs, nextText);
        return CommitLocalBufferEdit(state, cs, nextSelections, coalesceTyping: false);
    }

    private static SessionReduction ReduceUndo(EditorSessionState state)
    {
        CollaborativeBuffer baseBuffer = state.Document.Buffer;
        BufferEditResult undoResult = baseBuffer.Undo();
        if (undoResult.BroadcastOperations.IsEmpty)
            return SessionReduction.NoOp(state);

        SelectionSet restoredSelections = undoResult.HasRestoredSelections
            ? undoResult.RestoredSelections
            : state.Selections.Map(undoResult.VisibleChanges, undoResult.Buffer.Text);

        return FinalizeBufferMutation(
            state,
            baseBuffer,
            undoResult,
            restoredSelections,
            coalesceTyping: false,
            isHistoryNavigation: true);
    }

    private static SessionReduction ReduceRedo(EditorSessionState state)
    {
        CollaborativeBuffer baseBuffer = state.Document.Buffer;
        BufferEditResult redoResult = baseBuffer.Redo();
        if (redoResult.BroadcastOperations.IsEmpty)
            return SessionReduction.NoOp(state);

        SelectionSet restoredSelections = redoResult.HasRestoredSelections
            ? redoResult.RestoredSelections
            : state.Selections.Map(redoResult.VisibleChanges, redoResult.Buffer.Text);

        return FinalizeBufferMutation(
            state,
            baseBuffer,
            redoResult,
            restoredSelections,
            coalesceTyping: false,
            isHistoryNavigation: true);
    }

    private static SessionReduction CommitShiftedLineEdit(EditorSessionState state, ChangeSet cs, int shiftDelta)
    {
        var shiftedRanges = new SelectionRange[state.Selections.Count];
        for (int i = 0; i < state.Selections.Count; i++)
        {
            SelectionRange r = state.Selections.Ranges[i];
            shiftedRanges[i] = new SelectionRange(r.Anchor + shiftDelta, r.Head + shiftDelta, r.GoalColumn, r.HeadAffinity);
        }

        SelectionSet nextSelections = SelectionSet.Canonicalize(shiftedRanges, state.Selections.PrimaryIndex);
        return CommitLocalBufferEdit(state, cs, nextSelections, coalesceTyping: false);
    }

    private static SessionReduction CommitLocalBufferEdit(
        EditorSessionState state,
        ChangeSet changeSet,
        SelectionSet nextSelections,
        bool coalesceTyping)
    {
        CollaborativeBuffer baseBuffer = state.Document.Buffer;
        BufferEditResult editResult = coalesceTyping && state.HasActiveTypingUndoGroup
            ? baseBuffer.EditWithSelections(changeSet, state.ActiveTypingUndoGroup, state.Selections, nextSelections)
            : baseBuffer.EditWithSelections(changeSet, state.Selections, nextSelections);

        return FinalizeBufferMutation(
            state,
            baseBuffer,
            editResult,
            nextSelections,
            coalesceTyping,
            isHistoryNavigation: false);
    }

    private static SessionReduction FinalizeBufferMutation(
        EditorSessionState state,
        CollaborativeBuffer baseBuffer,
        BufferEditResult editResult,
        SelectionSet nextSelections,
        bool coalesceTyping,
        bool isHistoryNavigation)
    {
        if (editResult.VisibleChanges.IsIdentity && editResult.BroadcastOperations.IsEmpty)
            return SessionReduction.Applied(state.WithNavigation(nextSelections), RevealPrimaryCaretEffect.Instance);

        DocumentVersion provisionalVersion = state.Document.Version with
        {
            Revision = state.Document.Version.Revision + 1
        };
        DocumentSnapshot provisionalDoc = state.Document.AdvanceText(
            provisionalVersion,
            editResult.Buffer,
            editResult.VisibleChanges);

        TabstopState nextTabstops = state.Tabstops;
        if (nextTabstops.Value is ActiveTabstops activeStops &&
            !activeStops.ContainsSelections(editResult.Buffer, nextSelections))
        {
            nextTabstops = TabstopState.None;
        }

        EditorSessionState nextState = state with
        {
            Document = provisionalDoc,
            Selections = nextSelections,
            Composition = CompositionOverlay.None,
            GhostText = GhostTextState.None,
            Tabstops = nextTabstops,
            ActiveLink = ActiveLinkState.None,
            ActiveTypingUndoGroup = coalesceTyping && editResult.HasUndoGroup ? editResult.CommittedUndoGroup : OperationId.Root,
            HasActiveTypingUndoGroup = coalesceTyping && editResult.HasUndoGroup
        };

        nextState = RefreshSearchIfOpen(nextState, preserveNearestToCaret: false);

        var commit = new PendingBufferCommit(
            baseBuffer,
            editResult.Buffer,
            editResult.VisibleChanges,
            editResult.BroadcastOperations,
            editResult.CommittedUndoGroup,
            editResult.HasUndoGroup,
            editResult.RestoredSelections,
            editResult.HasRestoredSelections,
            isHistoryNavigation);

        return new SessionReduction(
            nextState,
            DispatchApplied.Instance,
            commit,
            [RevealPrimaryCaretEffect.Instance]);
    }

    private static SessionReduction BuildSearchUpdateReduction(
        EditorSessionState state,
        string query,
        string replacement,
        SearchOptions options,
        bool isReplaceExpanded,
        ImmutableArray<AnchoredInterval> selectionScope,
        bool focusSearch)
    {
        var (updated, hasReveal, revealSpan) = ComputeSearchState(
            state,
            query,
            replacement,
            options,
            isReplaceExpanded,
            selectionScope,
            preserveNearestToCaret: true);

        if (focusSearch)
        {
            return hasReveal
                ? SessionReduction.Applied(updated, new RevealByteSpanEffect(revealSpan), FocusSearchInputEffect.Instance)
                : SessionReduction.Applied(updated, FocusSearchInputEffect.Instance);
        }

        return hasReveal
            ? SessionReduction.Applied(updated, new RevealByteSpanEffect(revealSpan))
            : SessionReduction.Applied(updated);
    }

    private static EditorSessionState RefreshSearchIfOpen(EditorSessionState state, bool preserveNearestToCaret)
    {
        if (state.Search.Value is not SearchOpen open)
            return state;

        var (updated, _, _) = ComputeSearchState(
            state,
            open.Query,
            open.Replacement,
            open.Options,
            open.IsReplaceExpanded,
            open.SelectionScope,
            preserveNearestToCaret);
        return updated;
    }

    private static (EditorSessionState State, bool HasReveal, Interval<ByteOffset> RevealSpan) ComputeSearchState(
        EditorSessionState state,
        string query,
        string replacement,
        SearchOptions options,
        bool isReplaceExpanded,
        ImmutableArray<AnchoredInterval> selectionScope,
        bool preserveNearestToCaret)
    {
        ImmutableArray<Interval<ByteOffset>> resolvedScopes = ResolveSelectionScopes(state.Document.Buffer, selectionScope);
        var (matches, regexError, limitReached) = SearchEngine.FindMatches(state.Text, query, options, resolvedScopes);

        int activeIdx = -1;
        bool hasReveal = false;
        Interval<ByteOffset> revealSpan = default;

        if (!matches.IsEmpty)
        {
            if (preserveNearestToCaret)
            {
                activeIdx = SearchEngine.SelectNearestMatchIndex(matches, state.Selections.Primary.Start);
                revealSpan = matches[activeIdx];
                hasReveal = true;
            }
            else
            {
                int prevIdx = state.Search.Value is SearchOpen prev ? prev.ActiveMatchIndex : 0;
                activeIdx = Math.Clamp(prevIdx < 0 ? 0 : prevIdx, 0, matches.Length - 1);
            }
        }

        var nextSearch = new SearchOpen(
            query,
            replacement,
            options,
            isReplaceExpanded,
            matches,
            activeIdx,
            regexError,
            limitReached,
            selectionScope);

        return (state with { Search = nextSearch }, hasReveal, revealSpan);
    }

    private static ImmutableArray<AnchoredInterval> CaptureSelectionScope(EditorSessionState state)
    {
        var builder = ImmutableArray.CreateBuilder<AnchoredInterval>();
        foreach (SelectionRange r in state.Selections.Ranges)
        {
            if (!r.IsCaret)
                builder.Add(AnchoredInterval.Capture(state.Document.Buffer, r.Span, Affinity.Backward, Affinity.Forward));
        }
        return builder.ToImmutable();
    }

    private static ImmutableArray<AnchoredInterval> NormalizeSelectionScope(
        EditorSessionState state,
        SearchOptions options,
        ImmutableArray<AnchoredInterval> existing)
    {
        if (!options.SearchInSelection)
            return [];

        ImmutableArray<AnchoredInterval> fresh = CaptureSelectionScope(state);
        return !fresh.IsEmpty ? fresh : (existing.IsDefault ? [] : existing);
    }

    private static ImmutableArray<Interval<ByteOffset>> ResolveSelectionScopes(
        CollaborativeBuffer buffer,
        ImmutableArray<AnchoredInterval> anchored)
    {
        if (anchored.IsDefaultOrEmpty)
            return [];

        var builder = ImmutableArray.CreateBuilder<Interval<ByteOffset>>(anchored.Length);
        foreach (AnchoredInterval item in anchored)
        {
            Interval<ByteOffset> resolved = item.Resolve(buffer);
            if (!resolved.IsEmpty)
                builder.Add(resolved);
        }
        return builder.ToImmutable();
    }

    private static bool IsMutatingCommand(EditorCommand command) => command.Value switch
    {
        DeleteMotion or CutLineOrSelection or InsertText or PasteText or ApplyChangeSet or ReplaceAnchored or
        InsertNewline or IndentSelection or ToggleLineComment or MoveSelectedLines or DuplicateLines or
        DeleteLines or InsertLineBoundary or JoinLines or CommitComposition or UndoEdit or RedoEdit => true,
        _ => false
    };

    private static bool ShouldAutoCloseAtCaret(
        Rope text,
        ImmutableArray<DecorationLayer<StyleSpan, StylePayload>> styleLayers,
        ByteOffset offset,
        char open,
        char close)
    {
        // Suppress auto-closing pairs inside strings or comments when syntax layers are available.
        if (offset.Value > 0 && IsInsideStringOrComment(offset - 1, styleLayers))
        {
            if (IsInsideStringOrComment(offset, styleLayers))
                return false;

            if (IsInsideComment(offset - 1, styleLayers) &&
                offset == text.GetLineSpan(text.ToPosition(offset).Line).End &&
                !(offset.Value >= 2 &&
                  text.TryGetByteAt(offset - 2, out byte c1) &&
                  text.TryGetByteAt(offset - 1, out byte c2) &&
                  c1 == (byte)'*' &&
                  c2 == (byte)'/'))
            {
                return false;
            }
        }

        if (open == close &&
            offset.Value > 0 &&
            text.TryGetByteAt(offset - 1, out byte prev) &&
            prev < 0x80 &&
            (char.IsLetterOrDigit((char)prev) || prev == (byte)'_' || prev == (byte)open))
        {
            return false;
        }

        if (offset >= text.ByteLength)
            return true;

        if (!text.TryGetByteAt(offset, out byte next) || next >= 0x80)
            return false;

        char nextCh = (char)next;
        return char.IsWhiteSpace(nextCh) || nextCh is ')' or ']' or '}' or ',' or ';' or ':' or '>';
    }

    private static bool IsInsideStringOrComment(
        ByteOffset offset,
        ImmutableArray<DecorationLayer<StyleSpan, StylePayload>> styleLayers)
    {
        foreach (DecorationLayer<StyleSpan, StylePayload> layer in styleLayers)
        {
            foreach (var (_, info) in layer.Tree.QueryPoint(offset))
            {
                if (info.StyleClass == StyleClassId.String || info.StyleClass == StyleClassId.Comment)
                    return true;
            }
        }
        return false;
    }

    private static bool IsInsideComment(
        ByteOffset offset,
        ImmutableArray<DecorationLayer<StyleSpan, StylePayload>> styleLayers)
    {
        foreach (DecorationLayer<StyleSpan, StylePayload> layer in styleLayers)
        {
            foreach (var (_, info) in layer.Tree.QueryPoint(offset))
            {
                if (info.StyleClass == StyleClassId.Comment)
                    return true;
            }
        }
        return false;
    }

    private static bool TryGetClosingPair(string pairs, char open, out char close)
    {
        for (int i = 0; i + 1 < pairs.Length; i += 2)
        {
            if (pairs[i] == open)
            {
                close = pairs[i + 1];
                return true;
            }
        }
        close = '\0';
        return false;
    }

    private static bool IsClosingPairChar(string pairs, char candidate)
    {
        for (int i = 1; i < pairs.Length; i += 2)
        {
            if (pairs[i] == candidate)
                return true;
        }
        return false;
    }

    private static bool IsOpeningBlockChar(string blockPairs, char open, out char close)
    {
        for (int i = 0; i + 1 < blockPairs.Length; i += 2)
        {
            if (blockPairs[i] == open)
            {
                close = blockPairs[i + 1];
                return true;
            }
        }
        close = '\0';
        return false;
    }

    private static (int FirstLine, int LastLine) GetEnclosingLineRange(Rope text, SelectionSet selections)
    {
        int first = text.ToPosition(selections.Ranges[0].Start).Line;
        SelectionRange lastRange = selections.Ranges[^1];
        int last = text.ToPosition(lastRange.End).Line;
        if (!lastRange.IsCaret && last > first && text.ToPosition(lastRange.End).Column == 0)
            last--;
        return (first, last);
    }

    private static string ExtractLeadingWhitespace(Rope text, int line)
    {
        string lineText = text.DecodeSlice(text.GetLineSpan(line));
        int wsLen = 0;
        while (wsLen < lineText.Length && (lineText[wsLen] == ' ' || lineText[wsLen] == '\t'))
            wsLen++;
        return wsLen == 0 ? string.Empty : lineText[..wsLen];
    }

    private static int CountOutdentBytes(Rope text, Interval<ByteOffset> lineSpan, int tabSize)
    {
        int maxProbe = Math.Min(lineSpan.End - lineSpan.Start, tabSize);
        if (maxProbe == 0)
            return 0;

        Span<byte> prefix = stackalloc byte[maxProbe];
        text.CopyBytes(new Interval<ByteOffset>(lineSpan.Start, lineSpan.Start + maxProbe), prefix);
        if (prefix[0] == (byte)'\t')
            return 1;

        int spaces = 0;
        while (spaces < prefix.Length && prefix[spaces] == (byte)' ')
            spaces++;
        return spaces;
    }

    private static int MeasureNextGhostWordChars(ReadOnlySpan<char> text)
    {
        if (text.IsEmpty)
            return 0;

        int i = 0;
        while (i < text.Length && char.IsWhiteSpace(text[i]))
        {
            char ws = text[i++];
            if (ws == '\n')
            {
                while (i < text.Length && (text[i] == ' ' || text[i] == '\t'))
                    i++;
                break;
            }
        }

        if (i >= text.Length)
            return text.Length;

        if (IsIdentifierChar(text[i]))
        {
            while (i < text.Length && IsIdentifierChar(text[i]))
                i++;
            return i;
        }

        if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            return i + 2;

        i++;
        while (i < text.Length &&
               !char.IsWhiteSpace(text[i]) &&
               !IsIdentifierChar(text[i]) &&
               !IsSingleDelimiter(text[i - 1]) &&
               !IsSingleDelimiter(text[i]))
        {
            i++;
        }

        return i;

        static bool IsIdentifierChar(char c) => char.IsLetterOrDigit(c) || c == '_';
        static bool IsSingleDelimiter(char c) => c is '(' or ')' or '[' or ']' or '{' or '}' or ';' or ',' or '.';
    }
}
