using System.Buffers;
using System.Collections.Immutable;
using System.Runtime.InteropServices;
using System.Text;
using Noqaro.Text;

namespace Noqaro.Controls.Editor.Display;

internal readonly record struct DisplayRowDescriptor(
    int RowIndex,
    int DocumentLine,
    int SubRowIndex,
    int HangingIndentColumns,
    bool HasWrappedContinuation,
    Interval<ByteOffset> VisibleByteSpan,
    string CollapsedPlaceholder,
    double TopY,
    double TextTopY,
    double BottomY)
{
    public bool IsContinuationRow => SubRowIndex > 0;
    public bool HasCollapsedFold => CollapsedPlaceholder.Length > 0;
    public double HangingIndentPixels(double charAdvanceWidth) => HangingIndentColumns * charAdvanceWidth;
}

internal readonly record struct SubRowSlice(
    Interval<ByteOffset> Span,
    int HangingIndentColumns);

internal sealed record CodeLensInterLine(
    int DocumentLine,
    double TopY,
    double Height,
    int IndentColumns,
    ImmutableArray<CodeLens> Items);

internal sealed record DiffGapInterLine(
    int AfterDocumentLine,
    double TopY,
    double Height,
    int LineCount);

internal sealed record DeletedHunkInterLine(
    int BeforeDocumentLine,
    double TopY,
    double Height,
    ImmutableArray<string> Lines,
    int OriginalStartLine);

internal sealed record GhostTailInterLine(
    int DocumentLine,
    double TopY,
    double Height,
    int BaseIndentColumns,
    ImmutableArray<string> ContinuationLines);

internal sealed record ControlBlockInterLine(
    BlockZone Zone,
    double TopY,
    double EffectiveHeight);

internal union InterLineRow(
    CodeLensInterLine,
    DiffGapInterLine,
    DeletedHunkInterLine,
    GhostTailInterLine,
    ControlBlockInterLine)
{
    public double TopY => Value switch
    {
        CodeLensInterLine c => c.TopY,
        DiffGapInterLine g => g.TopY,
        DeletedHunkInterLine d => d.TopY,
        GhostTailInterLine t => t.TopY,
        ControlBlockInterLine b => b.TopY,
        _ => 0.0
    };

    public double Height => Value switch
    {
        CodeLensInterLine c => c.Height,
        DiffGapInterLine g => g.Height,
        DeletedHunkInterLine d => d.Height,
        GhostTailInterLine t => t.Height,
        ControlBlockInterLine b => b.EffectiveHeight,
        _ => 0.0
    };

    public double BottomY => TopY + Height;
}

internal sealed class WrapSliceCache
{
    private const int MaxEntries = 2048;

    private readonly record struct WrapKey(
        ulong LineHash,
        int ByteLen,
        int MaxColumns,
        int TabSize,
        ulong VirtualSalt);

    private readonly Dictionary<WrapKey, ImmutableArray<SubRowSlice>> _entries = new(64);

    public bool TryGet(
        ulong lineHash,
        int byteLen,
        int maxColumns,
        int tabSize,
        ulong virtualSalt,
        out ImmutableArray<SubRowSlice> slices) =>
        _entries.TryGetValue(new WrapKey(lineHash, byteLen, maxColumns, tabSize, virtualSalt), out slices);

    public void Store(
        ulong lineHash,
        int byteLen,
        int maxColumns,
        int tabSize,
        ulong virtualSalt,
        ImmutableArray<SubRowSlice> slices)
    {
        if (_entries.Count >= MaxEntries)
            _entries.Clear();
        _entries[new WrapKey(lineHash, byteLen, maxColumns, tabSize, virtualSalt)] = slices;
    }

    public void Clear() => _entries.Clear();
}

internal readonly record struct DisplayMapRequest(
    EditorSessionState State,
    double LineHeight,
    int WrapColumns,
    bool ShowCodeLens,
    bool ScrollBeyondLastLine,
    double ViewportHeight,
    IReadOnlyDictionary<string, double>? MeasuredBlockHeights = null,
    WrapSliceCache? WrapCache = null);

internal sealed class DisplayMap : IDisplayNavigator
{
    public const double TopPadding = 4.0;
    public const int FastWrapByteThreshold = 16 * 1024;
    private const int MaxBreakBacktrackColumns = 20;

    private readonly record struct SpecialLineEntry(
        int StartRowIndex,
        int SubRowCount,
        int DocumentLine,
        int NextDocumentLine,
        ImmutableArray<SubRowSlice> SubRows,
        string CollapsedPlaceholder,
        double TopY,
        double TextTopY,
        double BottomY);

    private readonly record struct BreakCandidate(
        ByteOffset BreakByte,
        int ColumnAtBreak,
        byte Priority);

    private readonly Rope _text;
    private readonly ImmutableArray<SpecialLineEntry> _entries;
    private readonly MarkerTree<InlayHintPayload> _inlayHints;
    private readonly GhostText _ghostText;
    private readonly bool _hasGhostText;
    private readonly int _ghostTextLine;
    private readonly int _tabSize;
    private readonly int _compositionLine;
    private readonly ByteOffset _compositionOffset;
    private readonly int _compositionColumns;

    public Rope Text => _text;
    public int RowCount { get; }
    public bool IsEmpty => RowCount == 0;
    public ImmutableArray<InterLineRow> InterLineRows { get; }
    public ImmutableArray<ControlBlockInterLine> ControlBlocks { get; }
    public ImmutableHashSet<int> CollapsedHeaderLines { get; }
    public double TotalHeight { get; }
    public double LineHeight { get; }
    public int WrapColumns { get; }

    private DisplayMap(
        Rope text,
        int rowCount,
        ImmutableArray<SpecialLineEntry> entries,
        ImmutableArray<InterLineRow> interLineRows,
        ImmutableArray<ControlBlockInterLine> controlBlocks,
        ImmutableHashSet<int> collapsedHeaderLines,
        double totalHeight,
        double lineHeight,
        int wrapColumns,
        int tabSize,
        MarkerTree<InlayHintPayload> inlayHints,
        GhostText ghostText,
        bool hasGhostText,
        int ghostTextLine,
        int compositionLine,
        ByteOffset compositionOffset,
        int compositionColumns)
    {
        _text = text;
        RowCount = rowCount;
        _entries = entries;
        InterLineRows = interLineRows;
        ControlBlocks = controlBlocks;
        CollapsedHeaderLines = collapsedHeaderLines;
        TotalHeight = totalHeight;
        LineHeight = lineHeight;
        WrapColumns = wrapColumns;
        _tabSize = Math.Max(1, tabSize);
        _inlayHints = inlayHints;
        _ghostText = ghostText;
        _hasGhostText = hasGhostText;
        _ghostTextLine = ghostTextLine;
        _compositionLine = compositionLine;
        _compositionOffset = compositionOffset;
        _compositionColumns = compositionColumns;
    }

    public static DisplayMap Build(in DisplayMapRequest req)
    {
        EditorSessionState state = req.State;
        Rope text = state.Text;
        CollaborativeBuffer buffer = state.Document.Buffer;
        int lineCount = text.LineCount;
        double lineHeight = req.LineHeight;
        int effectiveTabSize = Math.Max(1, state.Options.TabSize);
        int effectiveWrapCols = req.WrapColumns > 0 ? Math.Max(8, req.WrapColumns) : 0;
        MarkerTree<InlayHintPayload> effectiveInlays = state.Document.InlayHints;
        MarkerTree<CodeLensPayload> effectiveCodeLenses = req.ShowCodeLens
            ? state.Document.CodeLenses
            : MarkerTree<CodeLensPayload>.EmptyPoints;

        double bottomPadding = req.ScrollBeyondLastLine
            ? Math.Max(lineHeight * 3.0, Math.Max(0.0, req.ViewportHeight - (lineHeight * 2.0)))
            : lineHeight * 0.5;

        var activeFolds = new List<(int StartLine, int EndLine, ByteOffset CutByte, string Placeholder)>(state.CollapsedFolds.Length);
        var collapsedHeaders = ImmutableHashSet.CreateBuilder<int>();

        if (!state.CollapsedFolds.IsEmpty)
        {
            var candidates = new List<(int StartLine, int EndLine, ByteOffset CutByte, string Placeholder)>(state.CollapsedFolds.Length);
            foreach (AnchoredInterval anchored in state.CollapsedFolds)
            {
                Interval<ByteOffset> resolved = anchored.Resolve(buffer);
                if (resolved.IsEmpty)
                    continue;

                int startLine = text.ToPosition(resolved.Start).Line;
                int endLine = text.ToPosition(resolved.End).Line;
                if (endLine <= startLine)
                    continue;

                if (TryFindFoldOnLineWithPlaceholder(text, state.Document.FoldRegions, startLine, out Interval<ByteOffset> liveSpan, out string livePlaceholder))
                {
                    int liveEndLine = text.ToPosition(liveSpan.End).Line;
                    candidates.Add((startLine, liveEndLine, liveSpan.Start, livePlaceholder));
                }
                else
                {
                    candidates.Add((startLine, endLine, resolved.Start, "⋯"));
                }
            }

            candidates.Sort(static (a, b) =>
            {
                int cmp = a.StartLine.CompareTo(b.StartLine);
                return cmp != 0 ? cmp : b.EndLine.CompareTo(a.EndLine);
            });

            int minAllowedLine = 0;
            foreach (var cand in candidates)
            {
                if (cand.StartLine >= minAllowedLine)
                {
                    activeFolds.Add(cand);
                    collapsedHeaders.Add(cand.StartLine);
                    minAllowedLine = cand.EndLine + 1;
                }
            }
        }

        var blocksByLine = new SortedDictionary<int, List<BlockZone>>();
        foreach (AnchoredBlockZone ab in state.Blocks)
        {
            BlockZone resolvedBlock = ab.Resolve(buffer);
            int clampedLine = Math.Clamp(resolvedBlock.AnchorLine, 0, lineCount - 1);
            if (IsLineHiddenInsideFold(activeFolds, clampedLine))
                continue;

            if (!blocksByLine.TryGetValue(clampedLine, out List<BlockZone>? list))
            {
                list = [];
                blocksByLine[clampedLine] = list;
            }
            list.Add(clampedLine == resolvedBlock.AnchorLine ? resolvedBlock : resolvedBlock with { AnchorLine = clampedLine });
        }

        Dictionary<int, List<CodeLens>>? codeLensesByLine = null;
        if (!effectiveCodeLenses.IsEmpty)
        {
            foreach (var (span, payload) in effectiveCodeLenses.QueryOverlapping(new Interval<ByteOffset>(ByteOffset.Zero, text.ByteLength)))
            {
                if (string.IsNullOrEmpty(payload.Title))
                    continue;

                int cLine = text.ToPosition(span.Start).Line;
                if (IsLineHiddenInsideFold(activeFolds, cLine))
                    continue;

                codeLensesByLine ??= [];
                if (!codeLensesByLine.TryGetValue(cLine, out List<CodeLens>? lenses))
                {
                    lenses = [];
                    codeLensesByLine[cLine] = lenses;
                }
                lenses.Add(new CodeLens(span.Start, payload.Title, payload.CommandId, payload.Tag));
            }
        }

        int preDocumentGapLines = 0;
        Dictionary<int, int>? diffGapsAfterLine = null;
        if (!state.DiffAlignmentGaps.IsDefaultOrEmpty)
        {
            foreach (DiffAlignmentGap gap in state.DiffAlignmentGaps)
            {
                if (gap.LineCount <= 0)
                    continue;

                if (gap.AfterDocumentLine < 0)
                {
                    preDocumentGapLines += gap.LineCount;
                }
                else
                {
                    int targetLine = Math.Clamp(gap.AfterDocumentLine, 0, lineCount - 1);
                    if (IsLineHiddenInsideFold(activeFolds, targetLine))
                        continue;

                    diffGapsAfterLine ??= [];
                    diffGapsAfterLine[targetLine] = diffGapsAfterLine.TryGetValue(targetLine, out int existing)
                        ? existing + gap.LineCount
                        : gap.LineCount;
                }
            }
        }

        Dictionary<int, List<InlineDeletedBlock>>? deletedBeforeLine = null;
        List<InlineDeletedBlock>? trailingDeletedBlocks = null;
        if (!state.InlineDeletedBlocks.IsDefaultOrEmpty)
        {
            foreach (InlineDeletedBlock block in state.InlineDeletedBlocks)
            {
                if (block.Lines.IsDefaultOrEmpty)
                    continue;

                if (block.BeforeDocumentLine >= lineCount)
                {
                    (trailingDeletedBlocks ??= []).Add(block);
                }
                else
                {
                    int targetLine = Math.Max(0, block.BeforeDocumentLine);
                    if (IsLineHiddenInsideFold(activeFolds, targetLine))
                        continue;

                    deletedBeforeLine ??= [];
                    if (!deletedBeforeLine.TryGetValue(targetLine, out List<InlineDeletedBlock>? list))
                    {
                        list = [];
                        deletedBeforeLine[targetLine] = list;
                    }
                    list.Add(block);
                }
            }
        }

        int ghostLine = -1;
        bool hasActiveGhost = false;
        GhostText activeGhost = default;
        ImmutableArray<string> ghostContinuationLines = [];
        if (state.TryResolveGhostText(out GhostText gt))
        {
            ByteOffset clampedGhost = text.SnapToScalarBoundary(
                new ByteOffset(Math.Clamp(gt.Offset.Value, 0, text.ByteLength.Value)),
                Affinity.Backward);
            int line = text.ToPosition(clampedGhost).Line;
            if (!IsLineHiddenInsideFold(activeFolds, line))
            {
                ghostLine = line;
                string normalizedText = gt.Text.Contains('\r')
                    ? gt.Text.Replace("\r\n", "\n").Replace('\r', '\n')
                    : gt.Text;
                activeGhost = new GhostText(clampedGhost, normalizedText);
                hasActiveGhost = true;
                int firstNl = normalizedText.IndexOf('\n');
                if (firstNl >= 0)
                    ghostContinuationLines = [.. normalizedText[(firstNl + 1)..].Split('\n')];
            }
        }

        int compLine = -1;
        int compCols = 0;
        ByteOffset primaryCaret = state.Selections.Primary.Head;
        if (state.Composition.Value is ActiveComposition { PreeditText.IsEmpty: false } comp)
        {
            int line = text.ToPosition(primaryCaret).Line;
            if (!IsLineHiddenInsideFold(activeFolds, line))
            {
                compLine = line;
                compCols = MeasureStringDisplayColumns(comp.PreeditText.ToString().AsSpan(), 0, effectiveTabSize);
            }
        }

        var specialLines = new SortedSet<int>();
        var foldsByStart = new Dictionary<int, (int EndLine, ByteOffset CutByte, string Placeholder)>(activeFolds.Count);
        foreach (var f in activeFolds)
        {
            foldsByStart[f.StartLine] = (f.EndLine, f.CutByte, f.Placeholder);
            specialLines.Add(f.StartLine);
        }

        foreach (int bLine in blocksByLine.Keys)
            specialLines.Add(bLine);

        if (codeLensesByLine is not null)
        {
            foreach (int cLine in codeLensesByLine.Keys)
                specialLines.Add(cLine);
        }

        if (preDocumentGapLines > 0)
            specialLines.Add(0);

        if (diffGapsAfterLine is not null)
        {
            foreach (int gLine in diffGapsAfterLine.Keys)
                specialLines.Add(gLine);
        }

        if (deletedBeforeLine is not null)
        {
            foreach (int dLine in deletedBeforeLine.Keys)
                specialLines.Add(dLine);
        }

        if (!ghostContinuationLines.IsEmpty && ghostLine >= 0)
            specialLines.Add(ghostLine);

        if (effectiveWrapCols > 0)
        {
            text.CollectWrapCandidateLines(effectiveWrapCols, effectiveTabSize, specialLines);
            if (!effectiveInlays.IsEmpty)
            {
                foreach (var (span, payload) in effectiveInlays.QueryOverlapping(new Interval<ByteOffset>(ByteOffset.Zero, text.ByteLength)))
                {
                    if (string.IsNullOrEmpty(payload.Text))
                        continue;
                    int aLine = text.ToPosition(span.Start).Line;
                    if (!IsLineHiddenInsideFold(activeFolds, aLine))
                        specialLines.Add(aLine);
                }
            }

            if (ghostLine >= 0)
                specialLines.Add(ghostLine);
            if (compLine >= 0)
                specialLines.Add(compLine);
        }

        if (specialLines.Count == 0 && trailingDeletedBlocks is null)
        {
            double plainHeight = TopPadding + (lineCount * lineHeight) + bottomPadding;
            return new DisplayMap(
                text,
                lineCount,
                [],
                [],
                [],
                [],
                plainHeight,
                lineHeight,
                effectiveWrapCols,
                effectiveTabSize,
                effectiveInlays,
                activeGhost,
                hasActiveGhost,
                ghostLine,
                compLine,
                primaryCaret,
                compCols);
        }

        var entries = ImmutableArray.CreateBuilder<SpecialLineEntry>(specialLines.Count);
        var interLineRows = ImmutableArray.CreateBuilder<InterLineRow>();
        var controlBlocks = ImmutableArray.CreateBuilder<ControlBlockInterLine>(state.Blocks.Length);
        var subRowScratch = new List<SubRowSlice>(8);
        List<InlayHint>? inlayScratch = effectiveInlays.IsEmpty ? null : new List<InlayHint>(4);
        double codeLensHeight = Math.Max(14.0, Math.Round(lineHeight * 0.85));

        int currentDocLine = 0;
        int currentRowIndex = 0;
        double currentY = TopPadding;
        IReadOnlyDictionary<string, double>? measuredHeights = req.MeasuredBlockHeights;

        double ResolveBlockHeight(BlockZone zone) => zone.HeightMode.Value switch
        {
            FixedBlockHeight(var px) => Math.Max(0.0, px),
            AutoBlockHeight(var estimate) =>
                measuredHeights is not null &&
                measuredHeights.TryGetValue(zone.Id, out double measured) &&
                measured > 0.0
                    ? measured
                    : Math.Max(0.0, estimate),
            _ => 48.0
        };

        foreach (int docLine in specialLines)
        {
            if (docLine < currentDocLine || docLine >= lineCount)
                continue;

            bool hasFold = foldsByStart.TryGetValue(docLine, out var fold);
            blocksByLine.TryGetValue(docLine, out List<BlockZone>? lineBlocks);
            List<CodeLens>? lineLenses = null;
            codeLensesByLine?.TryGetValue(docLine, out lineLenses);
            List<InlineDeletedBlock>? lineDeletedBefore = null;
            deletedBeforeLine?.TryGetValue(docLine, out lineDeletedBefore);
            int linePreGap = docLine == 0 ? preDocumentGapLines : 0;
            int linePostGap = 0;
            diffGapsAfterLine?.TryGetValue(docLine, out linePostGap);
            bool hasGhostCont = ghostLine == docLine && !ghostContinuationLines.IsEmpty;

            Interval<ByteOffset> fullLineSpan = text.GetLineSpan(docLine);
            Interval<ByteOffset> visibleSpan = hasFold && fold.CutByte >= fullLineSpan.Start && fold.CutByte <= fullLineSpan.End
                ? new Interval<ByteOffset>(fullLineSpan.Start, fold.CutByte)
                : fullLineSpan;
            string placeholder = hasFold ? fold.Placeholder : string.Empty;

            ImmutableArray<SubRowSlice> wrappedSlices = default;
            int subRowCount;

            if (effectiveWrapCols > 0)
            {
                List<InlayHint>? lineInlays = CollectSpanInlays(text, effectiveInlays, docLine, visibleSpan, inlayScratch);
                bool hasLineGhost = hasActiveGhost && ghostLine == docLine;
                int lineCompCols = compLine == docLine ? compCols : 0;
                bool hasAnyVirtualOnLine = lineInlays is { Count: > 0 } || hasLineGhost || lineCompCols > 0 || placeholder.Length > 0;

                ulong lineHash = ComputeSpanHash(text, visibleSpan);
                int byteLen = visibleSpan.End - visibleSpan.Start;
                if (!hasAnyVirtualOnLine &&
                    req.WrapCache is not null &&
                    req.WrapCache.TryGet(lineHash, byteLen, effectiveWrapCols, effectiveTabSize, 0UL, out ImmutableArray<SubRowSlice> cachedSlices))
                {
                    wrappedSlices = cachedSlices;
                    subRowCount = cachedSlices.Length;
                }
                else
                {
                    subRowScratch.Clear();
                    WrapSingleLine(
                        text,
                        visibleSpan,
                        effectiveWrapCols,
                        effectiveTabSize,
                        lineInlays,
                        hasLineGhost,
                        activeGhost,
                        primaryCaret,
                        lineCompCols,
                        placeholder,
                        subRowScratch);
                    subRowCount = subRowScratch.Count;
                    if (subRowCount > 1 || hasFold)
                        wrappedSlices = [.. subRowScratch];

                    if (!hasAnyVirtualOnLine && req.WrapCache is not null)
                    {
                        req.WrapCache.Store(
                            lineHash,
                            byteLen,
                            effectiveWrapCols,
                            effectiveTabSize,
                            0UL,
                            subRowCount == 1 ? [subRowScratch[0]] : wrappedSlices);
                    }
                }
            }
            else
            {
                subRowCount = 1;
                if (hasFold)
                    wrappedSlices = [new SubRowSlice(visibleSpan, 0)];
            }

            bool hasAnyVirtualHeight =
                hasFold ||
                lineBlocks is not null ||
                lineLenses is not null ||
                lineDeletedBefore is not null ||
                linePreGap > 0 ||
                linePostGap > 0 ||
                hasGhostCont;

            if (subRowCount == 1 && !hasAnyVirtualHeight)
                continue;

            int plainGap = docLine - currentDocLine;
            currentRowIndex += plainGap;
            currentY += plainGap * lineHeight;

            double rowTop = currentY;

            if (linePreGap > 0)
            {
                double h = linePreGap * lineHeight;
                interLineRows.Add(new DiffGapInterLine(-1, currentY, h, linePreGap));
                currentY += h;
            }

            if (lineDeletedBefore is not null)
            {
                foreach (InlineDeletedBlock del in lineDeletedBefore)
                {
                    double h = del.Lines.Length * lineHeight;
                    interLineRows.Add(new DeletedHunkInterLine(docLine, currentY, h, del.Lines, del.OriginalStartLine));
                    currentY += h;
                }
            }

            if (lineBlocks is not null)
            {
                foreach (BlockZone b in lineBlocks)
                {
                    double h = ResolveBlockHeight(b);
                    if (b.Placement == BlockPlacement.AboveLine && h > 0)
                    {
                        var cb = new ControlBlockInterLine(b, currentY, h);
                        controlBlocks.Add(cb);
                        interLineRows.Add(cb);
                        currentY += h;
                    }
                }
            }

            if (lineLenses is { Count: > 0 })
            {
                int indentCols = TextSegmentation.MeasureLeadingIndentColumns(text, fullLineSpan, effectiveTabSize, out _);
                interLineRows.Add(new CodeLensInterLine(docLine, currentY, codeLensHeight, indentCols, [.. lineLenses]));
                currentY += codeLensHeight;
            }

            double textTop = currentY;
            currentY += subRowCount * lineHeight;

            if (hasGhostCont)
            {
                int indentCols = TextSegmentation.MeasureLeadingIndentColumns(text, fullLineSpan, effectiveTabSize, out _);
                double h = ghostContinuationLines.Length * lineHeight;
                interLineRows.Add(new GhostTailInterLine(docLine, currentY, h, indentCols, ghostContinuationLines));
                currentY += h;
            }

            if (linePostGap > 0)
            {
                double h = linePostGap * lineHeight;
                interLineRows.Add(new DiffGapInterLine(docLine, currentY, h, linePostGap));
                currentY += h;
            }

            if (lineBlocks is not null)
            {
                foreach (BlockZone b in lineBlocks)
                {
                    double h = ResolveBlockHeight(b);
                    if (b.Placement == BlockPlacement.BelowLine && h > 0)
                    {
                        var cb = new ControlBlockInterLine(b, currentY, h);
                        controlBlocks.Add(cb);
                        interLineRows.Add(cb);
                        currentY += h;
                    }
                }
            }

            int nextDocLine = hasFold ? Math.Min(lineCount, fold.EndLine + 1) : docLine + 1;
            ImmutableArray<SubRowSlice> storedSlices = subRowCount == 1 && !hasFold
                ? []
                : (wrappedSlices.IsDefault ? [new SubRowSlice(visibleSpan, 0)] : wrappedSlices);

            entries.Add(new SpecialLineEntry(
                StartRowIndex: currentRowIndex,
                SubRowCount: subRowCount,
                DocumentLine: docLine,
                NextDocumentLine: nextDocLine,
                SubRows: storedSlices,
                CollapsedPlaceholder: placeholder,
                TopY: rowTop,
                TextTopY: textTop,
                BottomY: currentY));

            currentRowIndex += subRowCount;
            currentDocLine = nextDocLine;
        }

        int tailPlainLines = Math.Max(0, lineCount - currentDocLine);
        int totalRowCount = currentRowIndex + tailPlainLines;
        currentY += tailPlainLines * lineHeight;

        if (trailingDeletedBlocks is not null)
        {
            foreach (InlineDeletedBlock del in trailingDeletedBlocks)
            {
                double h = del.Lines.Length * lineHeight;
                interLineRows.Add(new DeletedHunkInterLine(lineCount, currentY, h, del.Lines, del.OriginalStartLine));
                currentY += h;
            }
        }

        double totalHeight = currentY + bottomPadding;

        return new DisplayMap(
            text,
            totalRowCount,
            entries.ToImmutable(),
            interLineRows.ToImmutable(),
            controlBlocks.ToImmutable(),
            collapsedHeaders.ToImmutable(),
            totalHeight,
            lineHeight,
            effectiveWrapCols,
            effectiveTabSize,
            effectiveInlays,
            activeGhost,
            hasActiveGhost,
            ghostLine,
            compLine,
            primaryCaret,
            compCols);
    }

    public int FindFirstInterLineAtOrAfterY(double minY)
    {
        int lo = 0;
        int hi = InterLineRows.Length - 1;
        int result = InterLineRows.Length;

        while (lo <= hi)
        {
            int mid = lo + ((hi - lo) >> 1);
            if (InterLineRows[mid].BottomY >= minY)
            {
                result = mid;
                hi = mid - 1;
            }
            else
            {
                lo = mid + 1;
            }
        }

        return result;
    }

    public SelectionSet BuildColumnSelections(
        int anchorRowIndex,
        int anchorVisualCol,
        int headRowIndex,
        int headVisualCol)
    {
        if (RowCount <= 0)
            return SelectionSet.Caret(ByteOffset.Zero);

        int r1 = Math.Clamp(anchorRowIndex, 0, RowCount - 1);
        int r2 = Math.Clamp(headRowIndex, 0, RowCount - 1);
        int c1 = Math.Max(0, anchorVisualCol);
        int c2 = Math.Max(0, headVisualCol);

        int minRow = Math.Min(r1, r2);
        int maxRow = Math.Max(r1, r2);
        var ranges = new List<SelectionRange>(maxRow - minRow + 1);
        int primaryIdx = 0;

        for (int r = minRow; r <= maxRow; r++)
        {
            DisplayRowDescriptor row = GetRow(r);
            VisualCaret aCaret = ResolveVisualColumnOnRow(row, c1);
            VisualCaret hCaret = ResolveVisualColumnOnRow(row, c2);
            if (r == r2)
                primaryIdx = ranges.Count;

            ranges.Add(new SelectionRange(
                aCaret.Offset,
                hCaret.Offset,
                GoalColumn: c2,
                HeadAffinity: hCaret.HeadAffinity));
        }

        return SelectionSet.Canonicalize(CollectionsMarshal.AsSpan(ranges), primaryIdx);
    }

    public DisplayRowDescriptor GetRow(int rowIndex)
    {
        if (RowCount <= 0)
            return default;

        int clamped = Math.Clamp(rowIndex, 0, RowCount - 1);
        int cpIdx = FindEntryAtOrBeforeRow(clamped);

        if (cpIdx < 0)
        {
            double top = TopPadding + (clamped * LineHeight);
            return new DisplayRowDescriptor(
                RowIndex: clamped,
                DocumentLine: clamped,
                SubRowIndex: 0,
                HangingIndentColumns: 0,
                HasWrappedContinuation: false,
                VisibleByteSpan: _text.GetLineSpan(clamped),
                CollapsedPlaceholder: string.Empty,
                TopY: top,
                TextTopY: top,
                BottomY: top + LineHeight);
        }

        SpecialLineEntry cp = _entries[cpIdx];
        if (clamped < cp.StartRowIndex + cp.SubRowCount)
        {
            int subIdx = clamped - cp.StartRowIndex;
            bool isLastSub = subIdx == cp.SubRowCount - 1;
            double subTextTop = cp.TextTopY + (subIdx * LineHeight);
            double subTop = subIdx == 0 ? cp.TopY : subTextTop;
            double subBottom = isLastSub ? cp.BottomY : subTextTop + LineHeight;
            SubRowSlice slice = cp.SubRows.IsEmpty
                ? new SubRowSlice(_text.GetLineSpan(cp.DocumentLine), 0)
                : cp.SubRows[subIdx];

            return new DisplayRowDescriptor(
                RowIndex: clamped,
                DocumentLine: cp.DocumentLine,
                SubRowIndex: subIdx,
                HangingIndentColumns: slice.HangingIndentColumns,
                HasWrappedContinuation: !isLastSub,
                VisibleByteSpan: slice.Span,
                CollapsedPlaceholder: isLastSub ? cp.CollapsedPlaceholder : string.Empty,
                TopY: subTop,
                TextTopY: subTextTop,
                BottomY: subBottom);
        }

        int deltaRows = clamped - (cp.StartRowIndex + cp.SubRowCount);
        int docLine = cp.NextDocumentLine + deltaRows;
        double gapTop = cp.BottomY + (deltaRows * LineHeight);
        return new DisplayRowDescriptor(
            RowIndex: clamped,
            DocumentLine: docLine,
            SubRowIndex: 0,
            HangingIndentColumns: 0,
            HasWrappedContinuation: false,
            VisibleByteSpan: _text.GetLineSpan(docLine),
            CollapsedPlaceholder: string.Empty,
            TopY: gapTop,
            TextTopY: gapTop,
            BottomY: gapTop + LineHeight);
    }

    public int FindRowAtY(double y)
    {
        if (RowCount <= 0 || y <= TopPadding)
            return 0;

        if (_entries.IsEmpty)
        {
            int r = (int)Math.Floor((y - TopPadding) / LineHeight);
            return Math.Clamp(r, 0, RowCount - 1);
        }

        int lo = 0;
        int hi = _entries.Length - 1;
        int best = -1;

        while (lo <= hi)
        {
            int mid = lo + ((hi - lo) >> 1);
            if (_entries[mid].TopY <= y)
            {
                best = mid;
                lo = mid + 1;
            }
            else
            {
                hi = mid - 1;
            }
        }

        if (best < 0)
        {
            int r = (int)Math.Floor((y - TopPadding) / LineHeight);
            return Math.Clamp(r, 0, RowCount - 1);
        }

        SpecialLineEntry cp = _entries[best];
        if (y < cp.BottomY)
        {
            if (y < cp.TextTopY)
                return cp.StartRowIndex;

            int sub = (int)Math.Floor((y - cp.TextTopY) / LineHeight);
            int clampedSub = Math.Clamp(sub, 0, cp.SubRowCount - 1);
            return cp.StartRowIndex + clampedSub;
        }

        int delta = (int)Math.Floor((y - cp.BottomY) / LineHeight);
        return Math.Clamp(cp.StartRowIndex + cp.SubRowCount + delta, 0, RowCount - 1);
    }

    public (int FirstRowIndex, int SubRowCount) GetRowRangeForDocumentLine(int documentLine)
    {
        if (RowCount <= 0)
            return (0, 0);

        int clampedLine = Math.Clamp(documentLine, 0, _text.LineCount - 1);
        int cpIdx = FindEntryAtOrBeforeLine(clampedLine);

        if (cpIdx < 0)
            return (clampedLine, 1);

        SpecialLineEntry cp = _entries[cpIdx];
        if (clampedLine == cp.DocumentLine)
            return (cp.StartRowIndex, cp.SubRowCount);
        if (clampedLine < cp.NextDocumentLine)
            return (cp.StartRowIndex + cp.SubRowCount - 1, 1);

        return (cp.StartRowIndex + cp.SubRowCount + (clampedLine - cp.NextDocumentLine), 1);
    }

    public DisplayRowDescriptor GetRowForDocumentLine(int documentLine) =>
        GetRow(GetRowRangeForDocumentLine(documentLine).FirstRowIndex);

    public int GetRowIndexForByteOffset(ByteOffset offset, Affinity affinity = Affinity.Forward)
    {
        if (RowCount <= 0)
            return 0;

        ByteOffset clamped = new(Math.Clamp(offset.Value, 0, _text.ByteLength.Value));
        int docLine = _text.ToPosition(clamped).Line;
        var (firstRow, subCount) = GetRowRangeForDocumentLine(docLine);
        if (subCount <= 1)
            return firstRow;

        for (int s = 0; s < subCount; s++)
        {
            DisplayRowDescriptor sub = GetRow(firstRow + s);
            bool isLast = s == subCount - 1;
            Interval<ByteOffset> span = sub.VisibleByteSpan;

            if (clamped < span.End || isLast)
                return sub.RowIndex;

            if (clamped == span.End && affinity == Affinity.Backward)
                return sub.RowIndex;
        }

        return firstRow + subCount - 1;
    }

    public VisualCaret StepVertical(Rope text, SelectionRange range, int visualLineDelta)
    {
        if (RowCount <= 0 || visualLineDelta == 0)
            return new VisualCaret(range.Head, range.GoalColumn, range.HeadAffinity);

        int currentRowIdx = GetRowIndexForByteOffset(range.Head, range.HeadAffinity);
        DisplayRowDescriptor currentRow = GetRow(currentRowIdx);

        int goalVisualCol = range.HasGoalColumn
            ? range.GoalColumn
            : MeasureVisualColumnOnRow(currentRow, range.Head);

        int rawTargetRow = currentRowIdx + visualLineDelta;
        if (visualLineDelta < 0 && rawTargetRow < 0)
            return new VisualCaret(ByteOffset.Zero, goalVisualCol, Affinity.Forward);
        if (visualLineDelta > 0 && rawTargetRow >= RowCount)
            return new VisualCaret(_text.ByteLength, goalVisualCol, Affinity.Forward);

        DisplayRowDescriptor targetRow = GetRow(Math.Clamp(rawTargetRow, 0, RowCount - 1));
        return ResolveVisualColumnOnRow(targetRow, goalVisualCol);
    }

    public VisualCaret StepLineBoundary(Rope text, ByteOffset head, Affinity headAffinity, StepDirection direction)
    {
        if (RowCount <= 0)
            return new VisualCaret(ByteOffset.Zero);

        DisplayRowDescriptor row = GetRow(GetRowIndexForByteOffset(head, headAffinity));
        Interval<ByteOffset> span = row.VisibleByteSpan;

        if (direction == StepDirection.Forward)
        {
            Affinity endAffinity = row.HasWrappedContinuation ? Affinity.Backward : Affinity.Forward;
            return new VisualCaret(span.End, SelectionRange.NoGoalColumn, endAffinity);
        }

        if (row.IsContinuationRow)
            return new VisualCaret(span.Start, SelectionRange.NoGoalColumn, Affinity.Forward);

        TextSegmentation.MeasureLeadingIndentColumns(_text, span, _tabSize, out ByteOffset smartHome);
        ByteOffset target = (head == smartHome && headAffinity == Affinity.Forward) || smartHome == span.End
            ? span.Start
            : smartHome;
        return new VisualCaret(target, SelectionRange.NoGoalColumn, Affinity.Forward);
    }

    internal int MeasureVisualColumnOnRow(DisplayRowDescriptor row, ByteOffset targetOffset)
    {
        Interval<ByteOffset> span = row.VisibleByteSpan;
        ByteOffset clamped = new(Math.Clamp(targetOffset.Value, span.Start.Value, span.End.Value));
        int col = row.HangingIndentColumns;
        if (clamped == span.Start && !_hasGhostText && _inlayHints.IsEmpty && _compositionLine != row.DocumentLine)
            return col;

        List<InlayHint>? inlays = CollectRowInlays(row);
        int inlayIdx = 0;
        bool ghostAdded = false;
        int len = clamped - span.Start;

        byte[]? rented = len > 512 ? ArrayPool<byte>.Shared.Rent(len) : null;
        Span<byte> buf = len == 0
            ? Span<byte>.Empty
            : (rented is not null ? rented.AsSpan(0, len) : stackalloc byte[len]);

        try
        {
            if (len > 0)
                _text.CopyBytes(new Interval<ByteOffset>(span.Start, clamped), buf);

            int pos = 0;
            while (pos < buf.Length)
            {
                AdvanceBoundaryVirtualColumns(row, span.Start + pos, inlays, ref inlayIdx, ref ghostAdded, isCaretProbeHere: false, ref col);

                OperationStatus status = Rune.DecodeFromUtf8(buf[pos..], out Rune rune, out int consumed);
                if (status != OperationStatus.Done || consumed <= 0)
                {
                    col++;
                    pos++;
                    continue;
                }

                col += MeasureRuneColumns(rune, col, _tabSize);
                pos += consumed;
            }

            AdvanceBoundaryVirtualColumns(row, clamped, inlays, ref inlayIdx, ref ghostAdded, isCaretProbeHere: true, ref col);
            return col;
        }
        finally
        {
            if (rented is not null)
                ArrayPool<byte>.Shared.Return(rented);
        }
    }

    internal VisualCaret ResolveVisualColumnOnRow(DisplayRowDescriptor row, int targetVisualCol)
    {
        Interval<ByteOffset> span = row.VisibleByteSpan;
        int col = row.HangingIndentColumns;
        if (targetVisualCol <= col || span.IsEmpty)
            return new VisualCaret(span.Start, targetVisualCol, Affinity.Forward);

        List<InlayHint>? inlays = CollectRowInlays(row);
        int inlayIdx = 0;
        bool ghostAdded = false;
        int byteLen = span.End - span.Start;

        if (byteLen > FastWrapByteThreshold && inlays is null && _ghostTextLine != row.DocumentLine)
        {
            int approxDelta = Math.Min(byteLen, Math.Max(0, targetVisualCol - col));
            ByteOffset snapped = _text.SnapToScalarBoundary(span.Start + approxDelta, Affinity.Backward);
            Affinity aff = row.HasWrappedContinuation && snapped == span.End ? Affinity.Backward : Affinity.Forward;
            return new VisualCaret(snapped, targetVisualCol, aff);
        }

        byte[]? rented = byteLen > 1024 ? ArrayPool<byte>.Shared.Rent(byteLen) : null;
        Span<byte> buf = rented is not null ? rented.AsSpan(0, byteLen) : stackalloc byte[byteLen];

        try
        {
            _text.CopyBytes(span, buf);
            int pos = 0;

            while (pos < buf.Length)
            {
                ByteOffset atByte = span.Start + pos;
                int beforeVirtualCol = col;
                AdvanceBoundaryVirtualColumns(row, atByte, inlays, ref inlayIdx, ref ghostAdded, isCaretProbeHere: false, ref col);
                if (col >= targetVisualCol)
                    return new VisualCaret(atByte, targetVisualCol, Affinity.Forward);

                OperationStatus status = Rune.DecodeFromUtf8(buf[pos..], out Rune rune, out int consumed);
                if (status != OperationStatus.Done || consumed <= 0)
                    consumed = 1;

                int runeWidth = status == OperationStatus.Done ? MeasureRuneColumns(rune, col, _tabSize) : 1;
                if (col + runeWidth > targetVisualCol)
                {
                    bool closerToNext = (targetVisualCol - beforeVirtualCol) > ((col + runeWidth) - targetVisualCol);
                    ByteOffset chosen = closerToNext ? span.Start + pos + consumed : atByte;
                    Affinity chosenAff = row.HasWrappedContinuation && chosen == span.End
                        ? Affinity.Backward
                        : Affinity.Forward;
                    return new VisualCaret(chosen, targetVisualCol, chosenAff);
                }

                col += runeWidth;
                pos += consumed;
            }

            Affinity endAff = row.HasWrappedContinuation ? Affinity.Backward : Affinity.Forward;
            return new VisualCaret(span.End, targetVisualCol, endAff);
        }
        finally
        {
            if (rented is not null)
                ArrayPool<byte>.Shared.Return(rented);
        }
    }

    private void AdvanceBoundaryVirtualColumns(
        DisplayRowDescriptor row,
        ByteOffset atByte,
        List<InlayHint>? inlays,
        ref int inlayIdx,
        ref bool ghostAdded,
        bool isCaretProbeHere,
        ref int col)
    {
        if (inlays is not null)
        {
            for (int k = inlayIdx; k < inlays.Count && inlays[k].Offset == atByte; k++)
            {
                if (inlays[k].Affinity == Affinity.Forward)
                    col += MeasureInlayPillColumns(inlays[k].Text);
            }
        }

        if (isCaretProbeHere)
            return;

        if (_compositionColumns > 0 &&
            _compositionLine == row.DocumentLine &&
            _compositionOffset == atByte &&
            !(row.IsContinuationRow && atByte == row.VisibleByteSpan.Start))
        {
            col += _compositionColumns;
        }

        if (inlays is not null)
        {
            while (inlayIdx < inlays.Count && inlays[inlayIdx].Offset == atByte)
            {
                InlayHint item = inlays[inlayIdx++];
                if (item.Affinity == Affinity.Backward)
                    col += MeasureInlayPillColumns(item.Text);
            }
        }

        if (!ghostAdded &&
            _hasGhostText &&
            _ghostTextLine == row.DocumentLine &&
            _ghostText.Offset == atByte &&
            !(row.IsContinuationRow && atByte == row.VisibleByteSpan.Start))
        {
            ghostAdded = true;
            col += MeasureGhostInlineFirstLineColumns(_ghostText.Text, col, _tabSize);
        }
    }

    private List<InlayHint>? CollectRowInlays(DisplayRowDescriptor row)
    {
        if (_inlayHints.IsEmpty)
            return null;

        Interval<ByteOffset> span = row.VisibleByteSpan;
        List<InlayHint>? list = null;
        foreach (var (hintSpan, payload) in _inlayHints.QueryOverlapping(span))
        {
            ByteOffset offset = hintSpan.Start;
            if (string.IsNullOrEmpty(payload.Text) ||
                offset < span.Start ||
                offset > span.End ||
                _text.ToPosition(offset).Line != row.DocumentLine)
            {
                continue;
            }

            if (row.IsContinuationRow && offset == span.Start && payload.Affinity == Affinity.Backward)
                continue;
            if (row.HasWrappedContinuation && offset == span.End && payload.Affinity == Affinity.Forward)
                continue;

            (list ??= []).Add(new InlayHint(offset, payload.Text, payload.Affinity, payload.Tag));
        }

        return list;
    }

    private static List<InlayHint>? CollectSpanInlays(
        Rope text,
        MarkerTree<InlayHintPayload> tree,
        int docLine,
        Interval<ByteOffset> visibleSpan,
        List<InlayHint>? scratch)
    {
        if (tree.IsEmpty || scratch is null)
            return null;

        scratch.Clear();
        foreach (var (hintSpan, payload) in tree.QueryOverlapping(visibleSpan))
        {
            ByteOffset offset = hintSpan.Start;
            if (!string.IsNullOrEmpty(payload.Text) &&
                offset >= visibleSpan.Start &&
                offset <= visibleSpan.End &&
                text.ToPosition(offset).Line == docLine)
            {
                scratch.Add(new InlayHint(offset, payload.Text, payload.Affinity, payload.Tag));
            }
        }

        return scratch.Count > 0 ? scratch : null;
    }

    private static void WrapSingleLine(
        Rope text,
        Interval<ByteOffset> visibleSpan,
        int wrapLimitColumns,
        int tabSize,
        List<InlayHint>? inlays,
        bool hasGhost,
        GhostText ghost,
        ByteOffset compositionOffset,
        int compositionColumns,
        string foldPlaceholder,
        List<SubRowSlice> output)
    {
        int byteLen = visibleSpan.End - visibleSpan.Start;
        bool hasVirtuals = inlays is { Count: > 0 } || hasGhost || compositionColumns > 0 || foldPlaceholder.Length > 0;
        if (byteLen == 0 && !hasVirtuals)
        {
            output.Add(new SubRowSlice(visibleSpan, 0));
            return;
        }

        if (byteLen > FastWrapByteThreshold && !hasVirtuals)
        {
            WrapHugeLineFast(text, visibleSpan, wrapLimitColumns, output);
            return;
        }

        int leadingIndent = TextSegmentation.MeasureLeadingIndentColumns(text, visibleSpan, tabSize, out ByteOffset indentEndOffset);
        int maxAllowedHanging = Math.Max(0, wrapLimitColumns / 2);
        int hangingIndent = leadingIndent + 2 <= maxAllowedHanging ? leadingIndent + 2 : 0;

        byte[]? rented = byteLen > 1024 ? ArrayPool<byte>.Shared.Rent(byteLen) : null;
        Span<byte> buf = byteLen == 0
            ? Span<byte>.Empty
            : (rented is not null ? rented.AsSpan(0, byteLen) : stackalloc byte[byteLen]);

        try
        {
            if (byteLen > 0)
                text.CopyBytes(visibleSpan, buf);

            ByteOffset subRowStart = visibleSpan.Start;
            int currentHanging = 0;
            int col = 0;
            int pos = 0;
            int inlayCursor = 0;
            bool ghostConsumed = false;
            bool compConsumed = compositionColumns <= 0;
            BreakCandidate bestPrimaryBreak = default;
            BreakCandidate bestFallbackBreak = default;

            void CommitBreak(ByteOffset breakAt)
            {
                output.Add(new SubRowSlice(new Interval<ByteOffset>(subRowStart, breakAt), currentHanging));
                subRowStart = breakAt;
                currentHanging = hangingIndent;
                bestPrimaryBreak = default;
                bestFallbackBreak = default;
            }

            bool TryPickBreak(int currentCol, ByteOffset maxByte, out ByteOffset chosenByte)
            {
                if (bestPrimaryBreak.Priority > 0 &&
                    bestPrimaryBreak.BreakByte > subRowStart &&
                    bestPrimaryBreak.BreakByte <= maxByte &&
                    (currentCol - bestPrimaryBreak.ColumnAtBreak) <= MaxBreakBacktrackColumns)
                {
                    chosenByte = bestPrimaryBreak.BreakByte;
                    return true;
                }

                if (bestFallbackBreak.Priority > 0 &&
                    bestFallbackBreak.BreakByte > subRowStart &&
                    bestFallbackBreak.BreakByte <= maxByte &&
                    (currentCol - bestFallbackBreak.ColumnAtBreak) <= MaxBreakBacktrackColumns)
                {
                    chosenByte = bestFallbackBreak.BreakByte;
                    return true;
                }

                chosenByte = default;
                return false;
            }

            while (pos < buf.Length)
            {
                ByteOffset atByte = visibleSpan.Start + pos;

                int boundaryVirtualWidth = MeasurePendingVirtualColumnsAt(
                    atByte,
                    inlays,
                    ref inlayCursor,
                    hasGhost,
                    ghost,
                    ref ghostConsumed,
                    compositionOffset,
                    compositionColumns,
                    ref compConsumed,
                    col,
                    tabSize);

                if (boundaryVirtualWidth > 0)
                {
                    if (atByte > subRowStart && col + boundaryVirtualWidth > wrapLimitColumns)
                    {
                        CommitBreak(atByte);
                        col = currentHanging + boundaryVirtualWidth;
                    }
                    else
                    {
                        col += boundaryVirtualWidth;
                    }
                }

                OperationStatus status = Rune.DecodeFromUtf8(buf[pos..], out Rune rune, out int consumed);
                if (status != OperationStatus.Done || consumed <= 0)
                {
                    rune = new Rune('?');
                    consumed = 1;
                }

                int runeWidth = MeasureRuneColumns(rune, col, tabSize);

                if (atByte > subRowStart && col + runeWidth > wrapLimitColumns)
                {
                    if (TryPickBreak(col, atByte, out ByteOffset breakByte))
                    {
                        CommitBreak(breakByte);
                        pos = breakByte - visibleSpan.Start;
                        col = currentHanging;

                        if (inlays is not null)
                        {
                            inlayCursor = 0;
                            while (inlayCursor < inlays.Count && inlays[inlayCursor].Offset < breakByte)
                                inlayCursor++;
                        }
                        if (hasGhost && ghost.Offset >= breakByte)
                            ghostConsumed = false;
                        if (compositionColumns > 0 && compositionOffset >= breakByte)
                            compConsumed = false;
                        continue;
                    }

                    CommitBreak(atByte);
                    col = currentHanging;
                    runeWidth = MeasureRuneColumns(rune, col, tabSize);
                }

                col += runeWidth;
                pos += consumed;
                ByteOffset afterRune = visibleSpan.Start + pos;

                if (afterRune > indentEndOffset)
                {
                    byte breakPri = ClassifyBreakAfter(rune);
                    if (breakPri >= 2)
                        bestPrimaryBreak = new BreakCandidate(afterRune, col, breakPri);
                    else if (breakPri == 1)
                        bestFallbackBreak = new BreakCandidate(afterRune, col, breakPri);
                }
            }

            int endVirtualCols = MeasurePendingVirtualColumnsAt(
                visibleSpan.End,
                inlays,
                ref inlayCursor,
                hasGhost,
                ghost,
                ref ghostConsumed,
                compositionOffset,
                compositionColumns,
                ref compConsumed,
                col,
                tabSize);

            if (foldPlaceholder.Length > 0)
                endVirtualCols += MeasureInlayPillColumns(foldPlaceholder);

            if (endVirtualCols > 0 &&
                visibleSpan.End > subRowStart &&
                col + endVirtualCols > wrapLimitColumns)
            {
                if (TryPickBreak(col, visibleSpan.End - 1, out ByteOffset virtualBreak))
                {
                    CommitBreak(virtualBreak);
                }
                else
                {
                    ByteOffset prevGrapheme = text.PreviousGraphemeBoundary(visibleSpan.End);
                    if (prevGrapheme > subRowStart)
                        CommitBreak(prevGrapheme);
                }
            }

            output.Add(new SubRowSlice(new Interval<ByteOffset>(subRowStart, visibleSpan.End), currentHanging));
        }
        finally
        {
            if (rented is not null)
                ArrayPool<byte>.Shared.Return(rented);
        }
    }

    private static void WrapHugeLineFast(
        Rope text,
        Interval<ByteOffset> visibleSpan,
        int wrapLimitColumns,
        List<SubRowSlice> output)
    {
        int step = Math.Max(8, wrapLimitColumns);
        ByteOffset cursor = visibleSpan.Start;

        while (cursor < visibleSpan.End)
        {
            int remaining = visibleSpan.End - cursor;
            if (remaining <= step)
            {
                output.Add(new SubRowSlice(new Interval<ByteOffset>(cursor, visibleSpan.End), 0));
                return;
            }

            ByteOffset next = text.SnapToScalarBoundary(cursor + step, Affinity.Backward);
            if (next <= cursor)
                next = text.SnapToScalarBoundary(cursor + Math.Min(remaining, 4), Affinity.Forward);

            output.Add(new SubRowSlice(new Interval<ByteOffset>(cursor, next), 0));
            cursor = next;
        }
    }

    private static int MeasurePendingVirtualColumnsAt(
        ByteOffset atByte,
        List<InlayHint>? inlays,
        ref int inlayCursor,
        bool hasGhost,
        GhostText ghost,
        ref bool ghostConsumed,
        ByteOffset compOffset,
        int compCols,
        ref bool compConsumed,
        int currentCol,
        int tabSize)
    {
        int added = 0;

        if (inlays is not null)
        {
            while (inlayCursor < inlays.Count && inlays[inlayCursor].Offset == atByte)
            {
                added += MeasureInlayPillColumns(inlays[inlayCursor].Text);
                inlayCursor++;
            }
        }

        if (!compConsumed && compOffset == atByte)
        {
            compConsumed = true;
            added += compCols;
        }

        if (!ghostConsumed && hasGhost && ghost.Offset == atByte)
        {
            ghostConsumed = true;
            added += MeasureGhostInlineFirstLineColumns(ghost.Text, currentCol + added, tabSize);
        }

        return added;
    }

    private static int MeasureInlayPillColumns(string text) =>
        MeasureStringDisplayColumns(text.AsSpan(), 0, 4) + 2;

    private static int MeasureGhostInlineFirstLineColumns(string ghostText, int startCol, int tabSize)
    {
        int nl = ghostText.IndexOf('\n');
        ReadOnlySpan<char> firstLine = nl >= 0 ? ghostText.AsSpan(0, nl) : ghostText.AsSpan();
        return MeasureStringDisplayColumns(firstLine, startCol, tabSize);
    }

    internal static int MeasureStringDisplayColumns(ReadOnlySpan<char> chars, int startCol, int tabSize)
    {
        int col = startCol;
        int i = 0;
        while (i < chars.Length)
        {
            OperationStatus status = Rune.DecodeFromUtf16(chars[i..], out Rune rune, out int consumed);
            if (status != OperationStatus.Done || consumed <= 0)
            {
                col++;
                i++;
                continue;
            }

            col += MeasureRuneColumns(rune, col, tabSize);
            i += consumed;
        }

        return col - startCol;
    }

    internal static int MeasureRuneColumns(Rune rune, int currentCol, int tabSize)
    {
        int v = rune.Value;
        if (v == '\t')
            return tabSize - (currentCol % tabSize);
        if (v < 0x80)
            return 1;
        if (Rune.GetUnicodeCategory(rune) is System.Globalization.UnicodeCategory.NonSpacingMark or
            System.Globalization.UnicodeCategory.EnclosingMark or
            System.Globalization.UnicodeCategory.Format)
        {
            return 0;
        }

        return IsWideEastAsianOrEmoji(v) ? 2 : 1;
    }

    private static bool IsWideEastAsianOrEmoji(int cp) =>
        (cp >= 0x1100 && cp <= 0x115F) ||
        (cp >= 0x2E80 && cp <= 0x303E) ||
        (cp >= 0x3040 && cp <= 0x33BF) ||
        (cp >= 0x3400 && cp <= 0x4DBF) ||
        (cp >= 0x4E00 && cp <= 0xA4CF) ||
        (cp >= 0xAC00 && cp <= 0xD7A3) ||
        (cp >= 0xF900 && cp <= 0xFAFF) ||
        (cp >= 0xFE10 && cp <= 0xFE6F) ||
        (cp >= 0xFF01 && cp <= 0xFF60) ||
        (cp >= 0xFFE0 && cp <= 0xFFE6) ||
        (cp >= 0x1F300 && cp <= 0x1FAFF) ||
        (cp >= 0x20000 && cp <= 0x3FFFD);

    private static byte ClassifyBreakAfter(Rune rune)
    {
        int v = rune.Value;
        if (v is ' ' or '\t')
            return 2;
        if (IsWideEastAsianOrEmoji(v))
            return 2;
        if (v is ',' or ';' or ')' or ']' or '}' or '/' or '\\' or '-' or '+' or '=' or '|' or '&' or ':' or '.')
            return 1;
        return 0;
    }

    private static ulong ComputeSpanHash(Rope text, Interval<ByteOffset> span)
    {
        const ulong OffsetBasis = 14695981039346656037UL;
        const ulong Prime = 1099511628211UL;
        int remaining = span.End - span.Start;
        if (remaining <= 0)
            return 0UL;

        ulong hash = OffsetBasis;
        int cursor = span.Start.Value;
        while (remaining > 0)
        {
            var (chunkStart, chunkBytes) = text.ReadChunkAt(new ByteOffset(cursor));
            if (chunkBytes.IsEmpty)
                break;

            int localStart = cursor - chunkStart.Value;
            int take = Math.Min(remaining, chunkBytes.Length - localStart);
            ReadOnlySpan<byte> slice = chunkBytes.Span.Slice(localStart, take);
            for (int i = 0; i < slice.Length; i++)
            {
                hash ^= slice[i];
                hash *= Prime;
            }
            cursor += take;
            remaining -= take;
        }
        return hash;
    }

    private int FindEntryAtOrBeforeRow(int rowIndex)
    {
        if (_entries.IsEmpty)
            return -1;

        int lo = 0;
        int hi = _entries.Length - 1;
        int best = -1;

        while (lo <= hi)
        {
            int mid = lo + ((hi - lo) >> 1);
            if (_entries[mid].StartRowIndex <= rowIndex)
            {
                best = mid;
                lo = mid + 1;
            }
            else
            {
                hi = mid - 1;
            }
        }

        return best;
    }

    private int FindEntryAtOrBeforeLine(int docLine)
    {
        if (_entries.IsEmpty)
            return -1;

        int lo = 0;
        int hi = _entries.Length - 1;
        int best = -1;

        while (lo <= hi)
        {
            int mid = lo + ((hi - lo) >> 1);
            if (_entries[mid].DocumentLine <= docLine)
            {
                best = mid;
                lo = mid + 1;
            }
            else
            {
                hi = mid - 1;
            }
        }

        return best;
    }

    private static bool TryFindFoldOnLineWithPlaceholder(
        Rope text,
        MarkerTree<FoldPayload> foldRegions,
        int line,
        out Interval<ByteOffset> bestSpan,
        out string bestPlaceholder)
    {
        bestSpan = default;
        bestPlaceholder = string.Empty;
        if (foldRegions.IsEmpty || (uint)line >= (uint)text.LineCount)
            return false;

        Interval<ByteOffset> lineSpan = text.GetLineSpan(line);
        ByteOffset queryEnd = line + 1 < text.LineCount ? lineSpan.End + 1 : lineSpan.End;
        bool found = false;

        foreach (var (span, payload) in foldRegions.QueryOverlapping(new Interval<ByteOffset>(lineSpan.Start, queryEnd)))
        {
            int sLine = text.ToPosition(span.Start).Line;
            int eLine = text.ToPosition(span.End).Line;
            if (sLine == line && eLine > line)
            {
                if (!found || (span.End - span.Start) > (bestSpan.End - bestSpan.Start))
                {
                    bestSpan = span;
                    bestPlaceholder = string.IsNullOrEmpty(payload.Placeholder) ? "⋯" : payload.Placeholder;
                    found = true;
                }
            }
        }

        return found;
    }

    private static bool IsLineHiddenInsideFold(
        List<(int StartLine, int EndLine, ByteOffset CutByte, string Placeholder)> sortedDisjointFolds,
        int line)
    {
        int lo = 0;
        int hi = sortedDisjointFolds.Count - 1;
        while (lo <= hi)
        {
            int mid = lo + ((hi - lo) >> 1);
            var f = sortedDisjointFolds[mid];
            if (line <= f.StartLine)
                hi = mid - 1;
            else if (line > f.EndLine)
                lo = mid + 1;
            else
                return true;
        }
        return false;
    }
}
