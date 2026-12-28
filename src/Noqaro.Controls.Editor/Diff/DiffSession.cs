using System.Collections.Immutable;
using Avalonia.Media;
using Noqaro.Text;
using R3;

namespace Noqaro.Controls.Editor;

public enum DiffViewMode : byte
{
    SideBySide = 0,
    Inline = 1
}

/// <summary>
/// Diff comparison session coordinating original and modified <see cref="EditorSession"/> instances.
/// </summary>
public sealed class DiffSession : IDisposable
{
    private static readonly Color DefaultAddedLineColor = Color.FromArgb(56, 41, 107, 61);
    private static readonly Color DefaultDeletedLineColor = Color.FromArgb(56, 128, 44, 54);

    private readonly bool _ownsDocuments;
    private readonly ReactiveProperty<DiffViewMode> _viewMode;
    private readonly ReactiveProperty<bool> _ignoreWhitespace;
    private readonly ReactiveProperty<TextDiffResult> _diffResult;
    private readonly ReactiveProperty<int> _activeHunkIndex = new(-1);
    private readonly CompositeDisposable _subscriptions = new();

    private Color _addedLineColor = DefaultAddedLineColor;
    private Color _deletedLineColor = DefaultDeletedLineColor;
    private bool _disposed;

    public EditorDocument OriginalDocument { get; }
    public EditorDocument ModifiedDocument { get; }
    public EditorSession OriginalSession { get; }
    public EditorSession ModifiedSession { get; }

    public ReadOnlyReactiveProperty<DiffViewMode> ViewMode => _viewMode;
    public ReadOnlyReactiveProperty<bool> IgnoreWhitespace => _ignoreWhitespace;
    public ReadOnlyReactiveProperty<TextDiffResult> DiffResult => _diffResult;
    public ReadOnlyReactiveProperty<int> ActiveHunkIndex => _activeHunkIndex;

    public ImmutableArray<DiffHunk> Hunks => _diffResult.CurrentValue.Hunks;
    public int AddedLineCount => _diffResult.CurrentValue.AddedLineCount;
    public int DeletedLineCount => _diffResult.CurrentValue.DeletedLineCount;

    public DiffSession(
        EditorDocument originalDocument,
        EditorDocument modifiedDocument,
        DiffViewMode initialMode = DiffViewMode.SideBySide,
        bool ignoreWhitespace = false,
        bool ownsDocuments = false)
    {
        ArgumentNullException.ThrowIfNull(originalDocument);
        ArgumentNullException.ThrowIfNull(modifiedDocument);

        OriginalDocument = originalDocument;
        ModifiedDocument = modifiedDocument;
        _ownsDocuments = ownsDocuments;

        OriginalSession = new EditorSession(originalDocument, ownsDocument: false) { IsReadOnly = true };
        ModifiedSession = new EditorSession(modifiedDocument, ownsDocument: false);

        _viewMode = new ReactiveProperty<DiffViewMode>(initialMode);
        _ignoreWhitespace = new ReactiveProperty<bool>(ignoreWhitespace);
        _diffResult = new ReactiveProperty<TextDiffResult>(new TextDiffResult([], 0, 0));

        _subscriptions.Add(OriginalDocument.Snapshot
            .Select(static s => s.Version.Revision)
            .DistinctUntilChanged()
            .Subscribe(_ => RecomputeDiff()));

        _subscriptions.Add(ModifiedDocument.Snapshot
            .Select(static s => s.Version.Revision)
            .DistinctUntilChanged()
            .Subscribe(_ => RecomputeDiff()));

        RecomputeDiff();
    }

    public static DiffSession Create(
        Rope originalText,
        Rope modifiedText,
        DiffViewMode initialMode = DiffViewMode.SideBySide,
        bool ignoreWhitespace = false)
    {
        ArgumentNullException.ThrowIfNull(originalText);
        ArgumentNullException.ThrowIfNull(modifiedText);

        var origDoc = EditorDocument.Create(new ReplicaId(101), originalText);
        var modDoc = EditorDocument.Create(new ReplicaId(102), modifiedText);
        return new DiffSession(origDoc, modDoc, initialMode, ignoreWhitespace, ownsDocuments: true);
    }

    public static DiffSession CreateEmpty() =>
        Create(Rope.Empty, Rope.Empty);

    public void SetViewMode(DiffViewMode mode)
    {
        if (_disposed || _viewMode.Value == mode)
            return;

        _viewMode.Value = mode;
        ApplyDiffDecorations(OriginalDocument.Current, ModifiedDocument.Current, _diffResult.CurrentValue);
    }

    public void SetIgnoreWhitespace(bool ignore)
    {
        if (_disposed || _ignoreWhitespace.Value == ignore)
            return;

        _ignoreWhitespace.Value = ignore;
        RecomputeDiff();
    }

    internal void SetThemeLineColors(Color addedLineColor, Color deletedLineColor)
    {
        if (_addedLineColor == addedLineColor && _deletedLineColor == deletedLineColor)
            return;

        _addedLineColor = addedLineColor;
        _deletedLineColor = deletedLineColor;
        ApplyDiffDecorations(OriginalDocument.Current, ModifiedDocument.Current, _diffResult.CurrentValue);
    }

    public bool NavigateNextHunk() => StepHunk(+1);
    public bool NavigatePreviousHunk() => StepHunk(-1);

    public bool RevertHunkAtCaret()
    {
        int idx = ResolveTargetHunkIndex();
        return idx >= 0 && RevertHunk(idx);
    }

    public bool RevertHunk(int hunkIndex)
    {
        ImmutableArray<DiffHunk> hunks = Hunks;
        if (_disposed || ModifiedSession.IsReadOnly || (uint)hunkIndex >= (uint)hunks.Length)
            return false;

        DiffHunk hunk = hunks[hunkIndex];
        Rope origText = OriginalDocument.Current.Text;
        Rope modText = ModifiedDocument.Current.Text;

        Interval<ByteOffset> origSpan = GetLineRangeByteSpan(origText, hunk.OriginalStartLine, hunk.OriginalLineCount);
        Interval<ByteOffset> modSpan = GetLineRangeByteSpan(modText, hunk.ModifiedStartLine, hunk.ModifiedLineCount);

        Rope replacement = origText.Slice(origSpan);
        Rope deleted = modText.Slice(modSpan);

        // Adjust trailing newline when reverting an addition/deletion at EOF without trailing newline
        if (hunk.OriginalLineCount == 0 && modSpan.End == modText.ByteLength && modSpan.Start.Value > 0 && hunk.ModifiedStartLine > 0)
        {
            Interval<ByteOffset> prevLine = modText.GetLineSpan(hunk.ModifiedStartLine - 1);
            modSpan = new Interval<ByteOffset>(prevLine.End, modText.ByteLength);
            deleted = modText.Slice(modSpan);
        }
        else if (hunk.ModifiedLineCount == 0 && hunk.ModifiedStartLine >= modText.LineCount && modText.ByteLength.Value > 0)
        {
            string nl = ModifiedDocument.Current.Buffer.DefaultLineEnding.AsString();
            if (!modText.ToString().EndsWith('\n'))
                replacement = Rope.Concat(Rope.FromChars(nl), replacement);
        }

        ChangeSet cs = ChangeSet.Single(modText.ByteLength, new Splice(modSpan.Start, deleted, replacement));
        ModifiedSession.Execute(new ApplyChangeSet(cs, SelectionSet.Caret(modSpan.Start)));
        return true;
    }

    public bool AcceptHunkAtCaret()
    {
        int idx = ResolveTargetHunkIndex();
        return idx >= 0 && AcceptHunk(idx);
    }

    public bool AcceptHunk(int hunkIndex)
    {
        ImmutableArray<DiffHunk> hunks = Hunks;
        if (_disposed || (uint)hunkIndex >= (uint)hunks.Length)
            return false;

        DiffHunk hunk = hunks[hunkIndex];
        Rope origText = OriginalDocument.Current.Text;
        Rope modText = ModifiedDocument.Current.Text;

        Interval<ByteOffset> origSpan = GetLineRangeByteSpan(origText, hunk.OriginalStartLine, hunk.OriginalLineCount);
        Interval<ByteOffset> modSpan = GetLineRangeByteSpan(modText, hunk.ModifiedStartLine, hunk.ModifiedLineCount);

        Rope replacement = modText.Slice(modSpan);
        Rope deleted = origText.Slice(origSpan);

        if (hunk.ModifiedLineCount == 0 && origSpan.End == origText.ByteLength && origSpan.Start.Value > 0 && hunk.OriginalStartLine > 0)
        {
            Interval<ByteOffset> prevLine = origText.GetLineSpan(hunk.OriginalStartLine - 1);
            origSpan = new Interval<ByteOffset>(prevLine.End, origText.ByteLength);
            deleted = origText.Slice(origSpan);
        }
        else if (hunk.OriginalLineCount == 0 && hunk.OriginalStartLine >= origText.LineCount && origText.ByteLength.Value > 0)
        {
            string nl = OriginalDocument.Current.Buffer.DefaultLineEnding.AsString();
            if (!origText.ToString().EndsWith('\n'))
                replacement = Rope.Concat(Rope.FromChars(nl), replacement);
        }

        ChangeSet cs = ChangeSet.Single(origText.ByteLength, new Splice(origSpan.Start, deleted, replacement));
        OriginalDocument.Edit(cs);
        return true;
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _subscriptions.Dispose();
        OriginalSession.Dispose();
        ModifiedSession.Dispose();
        _viewMode.Dispose();
        _ignoreWhitespace.Dispose();
        _diffResult.Dispose();
        _activeHunkIndex.Dispose();

        if (_ownsDocuments)
        {
            OriginalDocument.Dispose();
            ModifiedDocument.Dispose();
        }
    }

    private bool StepHunk(int delta)
    {
        ImmutableArray<DiffHunk> hunks = Hunks;
        if (hunks.IsEmpty)
            return false;

        int caretLine = ModifiedSession.Current.Text.ToPosition(ModifiedSession.Current.Selections.Primary.Head).Line;
        int targetIdx;

        if (delta > 0)
        {
            targetIdx = 0;
            for (int i = 0; i < hunks.Length; i++)
            {
                if (hunks[i].ModifiedStartLine > caretLine)
                {
                    targetIdx = i;
                    break;
                }
            }
        }
        else
        {
            targetIdx = hunks.Length - 1;
            for (int i = hunks.Length - 1; i >= 0; i--)
            {
                if (hunks[i].ModifiedStartLine < caretLine)
                {
                    targetIdx = i;
                    break;
                }
            }
        }

        _activeHunkIndex.Value = targetIdx;
        DiffHunk chosen = hunks[targetIdx];

        int modLine = Math.Clamp(chosen.ModifiedStartLine, 0, Math.Max(0, ModifiedSession.Current.Text.LineCount - 1));
        ByteOffset modTarget = ModifiedSession.Current.Text.GetLineSpan(modLine).Start;
        ModifiedSession.Execute(new SetSelections(SelectionSet.Caret(modTarget)));

        int origLine = Math.Clamp(chosen.OriginalStartLine, 0, Math.Max(0, OriginalSession.Current.Text.LineCount - 1));
        ByteOffset origTarget = OriginalSession.Current.Text.GetLineSpan(origLine).Start;
        OriginalSession.Execute(new SetSelections(SelectionSet.Caret(origTarget)));
        return true;
    }

    private int ResolveTargetHunkIndex()
    {
        ImmutableArray<DiffHunk> hunks = Hunks;
        if (hunks.IsEmpty)
            return -1;

        int caretLine = ModifiedSession.Current.Text.ToPosition(ModifiedSession.Current.Selections.Primary.Head).Line;
        for (int i = 0; i < hunks.Length; i++)
        {
            DiffHunk h = hunks[i];
            int endLine = Math.Max(h.ModifiedStartLine, h.ModifiedStartLine + h.ModifiedLineCount - 1);
            if (caretLine >= h.ModifiedStartLine && caretLine <= endLine)
                return i;
        }

        if ((uint)_activeHunkIndex.CurrentValue < (uint)hunks.Length)
            return _activeHunkIndex.CurrentValue;

        int bestIdx = 0;
        int bestDist = int.MaxValue;
        for (int i = 0; i < hunks.Length; i++)
        {
            int dist = Math.Abs(hunks[i].ModifiedStartLine - caretLine);
            if (dist < bestDist)
            {
                bestDist = dist;
                bestIdx = i;
            }
        }

        return bestIdx;
    }

    private void RecomputeDiff()
    {
        if (_disposed)
            return;

        DocumentSnapshot origSnap = OriginalDocument.Current;
        DocumentSnapshot modSnap = ModifiedDocument.Current;
        TextDiffResult computed = TextDiff.Compute(
            origSnap.Text,
            modSnap.Text,
            new TextDiffOptions(IgnoreTrimWhitespace: _ignoreWhitespace.CurrentValue));

        _diffResult.Value = computed;
        if (_activeHunkIndex.Value >= computed.Hunks.Length)
            _activeHunkIndex.Value = computed.Hunks.Length - 1;

        ApplyDiffDecorations(origSnap, modSnap, computed);
    }

    private void ApplyDiffDecorations(
        DocumentSnapshot origSnap,
        DocumentSnapshot modSnap,
        TextDiffResult diff)
    {
        bool sideBySide = _viewMode.CurrentValue == DiffViewMode.SideBySide;

        var origLineHighlights = ImmutableArray.CreateBuilder<LineHighlight>();
        var modLineHighlights = ImmutableArray.CreateBuilder<LineHighlight>();
        var origWordSpans = ImmutableArray.CreateBuilder<StyleSpan>();
        var modWordSpans = ImmutableArray.CreateBuilder<StyleSpan>();
        var origGaps = ImmutableArray.CreateBuilder<DiffAlignmentGap>();
        var modGaps = ImmutableArray.CreateBuilder<DiffAlignmentGap>();
        var inlineDeleted = ImmutableArray.CreateBuilder<InlineDeletedBlock>();

        foreach (DiffHunk hunk in diff.Hunks)
        {
            for (int i = 0; i < hunk.OriginalLineCount; i++)
            {
                int line = hunk.OriginalStartLine + i;
                if (line < origSnap.Text.LineCount)
                    origLineHighlights.Add(new LineHighlight(line, _deletedLineColor));
            }

            for (int i = 0; i < hunk.ModifiedLineCount; i++)
            {
                int line = hunk.ModifiedStartLine + i;
                if (line < modSnap.Text.LineCount)
                    modLineHighlights.Add(new LineHighlight(line, _addedLineColor));
            }

            foreach (Interval<ByteOffset> span in hunk.OriginalWordChanges)
            {
                if (!span.IsEmpty)
                    origWordSpans.Add(new StyleSpan(span, StyleClassId.DiffDeletedWord));
            }

            foreach (Interval<ByteOffset> span in hunk.ModifiedWordChanges)
            {
                if (!span.IsEmpty)
                    modWordSpans.Add(new StyleSpan(span, StyleClassId.DiffAddedWord));
            }

            if (sideBySide)
            {
                if (hunk.ModifiedLineCount > hunk.OriginalLineCount)
                {
                    int gapLines = hunk.ModifiedLineCount - hunk.OriginalLineCount;
                    int afterOrigLine = hunk.OriginalStartLine + hunk.OriginalLineCount - 1;
                    origGaps.Add(new DiffAlignmentGap(afterOrigLine, gapLines));
                }
                else if (hunk.OriginalLineCount > hunk.ModifiedLineCount)
                {
                    int gapLines = hunk.OriginalLineCount - hunk.ModifiedLineCount;
                    int afterModLine = hunk.ModifiedStartLine + hunk.ModifiedLineCount - 1;
                    modGaps.Add(new DiffAlignmentGap(afterModLine, gapLines));
                }
            }
            else if (hunk.OriginalLineCount > 0)
            {
                var deletedLines = ImmutableArray.CreateBuilder<string>(hunk.OriginalLineCount);
                for (int i = 0; i < hunk.OriginalLineCount; i++)
                {
                    int origLine = hunk.OriginalStartLine + i;
                    if (origLine < origSnap.Text.LineCount)
                        deletedLines.Add(origSnap.Text.DecodeSlice(origSnap.Text.GetLineSpan(origLine)));
                }

                if (deletedLines.Count > 0)
                {
                    inlineDeleted.Add(new InlineDeletedBlock(
                        BeforeDocumentLine: hunk.ModifiedStartLine,
                        Lines: deletedLines.MoveToImmutable(),
                        OriginalStartLine: hunk.OriginalStartLine));
                }
            }
        }

        OriginalSession.SetLineHighlights(origSnap.Bind(origLineHighlights.ToImmutable()));
        ModifiedSession.SetLineHighlights(modSnap.Bind(modLineHighlights.ToImmutable()));

        OriginalDocument.SetStyleLayer(LayerKey<StyleSpan>.DiffWordHighlights, origSnap.Bind(origWordSpans.ToImmutable()));
        ModifiedDocument.SetStyleLayer(LayerKey<StyleSpan>.DiffWordHighlights, modSnap.Bind(modWordSpans.ToImmutable()));

        OriginalSession.SetDiffAlignmentGaps(sideBySide ? origGaps.ToImmutable() : []);
        ModifiedSession.SetDiffAlignmentGaps(sideBySide ? modGaps.ToImmutable() : []);
        ModifiedSession.SetInlineDeletedBlocks(sideBySide ? [] : inlineDeleted.ToImmutable());
    }

    private static Interval<ByteOffset> GetLineRangeByteSpan(Rope text, int startLine, int lineCount)
    {
        if (lineCount <= 0 || text.IsEmpty || startLine >= text.LineCount)
        {
            ByteOffset at = startLine >= text.LineCount
                ? text.ByteLength
                : text.GetLineSpan(Math.Max(0, startLine)).Start;
            return new Interval<ByteOffset>(at, at);
        }

        int clampedStart = Math.Clamp(startLine, 0, text.LineCount - 1);
        int endExclusiveLine = clampedStart + lineCount;
        ByteOffset startByte = text.GetLineSpan(clampedStart).Start;
        ByteOffset endByte = endExclusiveLine < text.LineCount
            ? text.GetLineSpan(endExclusiveLine).Start
            : text.ByteLength;
        return new Interval<ByteOffset>(startByte, endByte);
    }
}
