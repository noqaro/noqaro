using System.Collections.Immutable;
using System.Globalization;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Noqaro.Controls.Editor.Display;
using Noqaro.Controls.Editor.Themes;
using Noqaro.Text;

namespace Noqaro.Controls.Editor;

internal sealed class EditorRenderer
{
    public const double TextHorizontalPadding = 12.0;

    private readonly Dictionary<Color, ImmutableSolidColorBrush> _colorBrushCache = new(16);
    private readonly Dictionary<IBrush, Pen> _penCache = new(24);
    private readonly Dictionary<IBrush, Pen> _dashedPenCache = new(4);

    public void Render(
        DrawingContext context,
        ViewportFrame frame,
        bool isFocused,
        bool caretBlinkVisible,
        CodeLens? hoveredCodeLens,
        List<CodeLensHitBounds> codeLensHitOutput)
    {
        codeLensHitOutput.Clear();
        if (frame.ViewportSize.Width <= 0 || frame.ViewportSize.Height <= 0)
            return;

        RenderBackgroundLayer(context, frame);
        RenderSelectionLayer(context, frame, isFocused);
        RenderTextLayer(context, frame, hoveredCodeLens, codeLensHitOutput);
        RenderCaretLayer(context, frame, isFocused, caretBlinkVisible);
    }

    private void RenderBackgroundLayer(DrawingContext context, ViewportFrame frame)
    {
        EditorPalette palette = frame.Palette;
        Size viewport = frame.ViewportSize;
        double scrollY = frame.ScrollOffset.Y;
        double scrollX = frame.ScrollOffset.X;
        double maxVisibleY = scrollY + viewport.Height;

        context.FillRectangle(palette.Background, new Rect(viewport));

        ImmutableArray<InterLineRow> interLines = frame.Map.InterLineRows;
        for (int idx = frame.Map.FindFirstInterLineAtOrAfterY(scrollY); idx < interLines.Length; idx++)
        {
            InterLineRow inter = interLines[idx];
            if (inter.TopY > maxVisibleY)
                break;

            double top = inter.TopY - scrollY;
            var bandRect = new Rect(0, top, viewport.Width, inter.Height);

            switch (inter.Value)
            {
                case DiffGapInterLine:
                    DrawDiagonalHatch(context, bandRect, GetOrCreatePen(palette.DiffDiagonalHatchBrush, 1.0));
                    break;

                case DeletedHunkInterLine:
                    context.FillRectangle(palette.DiffDeletedLineBackground, bandRect);
                    break;
            }
        }

        EditorSessionState state = frame.State;
        if (!state.LineHighlights.IsEmpty && !frame.VisibleRows.IsEmpty)
        {
            int minDocLine = frame.VisibleRows[0].Descriptor.DocumentLine;
            int maxDocLine = frame.VisibleRows[^1].Descriptor.DocumentLine;

            foreach (AnchoredLineHighlight anchored in state.LineHighlights)
            {
                LineHighlight resolved = anchored.Resolve(state.Document.Buffer);
                if (resolved.DocumentLine < minDocLine || resolved.DocumentLine > maxDocLine)
                    continue;

                var (firstRow, subCount) = frame.Map.GetRowRangeForDocumentLine(resolved.DocumentLine);
                if (subCount <= 0)
                    continue;

                DisplayRowDescriptor rowDesc = frame.Map.GetRow(firstRow);
                double y = rowDesc.TextTopY - scrollY;
                double h = subCount * frame.LineHeight;
                if (y + h >= 0 && y <= viewport.Height)
                    context.FillRectangle(GetOrCreateColorBrush(resolved.Background), new Rect(0, y, viewport.Width, h));
            }
        }

        if (frame.Options.HighlightActiveLine && state.Selections.Primary.IsCaret)
        {
            int activeLine = state.Text.ToPosition(state.Selections.Primary.Head).Line;
            var (firstRow, subCount) = frame.Map.GetRowRangeForDocumentLine(activeLine);
            if (subCount > 0)
            {
                DisplayRowDescriptor firstDesc = frame.Map.GetRow(firstRow);
                double top = firstDesc.TextTopY - scrollY;
                double height = subCount * frame.LineHeight;
                if (top + height >= 0 && top <= viewport.Height)
                    context.FillRectangle(palette.ActiveLineBackground, new Rect(0, top, viewport.Width, height));
            }
        }

        ImmutableArray<int> rulers = frame.Options.Rulers;
        if (!rulers.IsDefaultOrEmpty)
        {
            Pen rulerPen = GetOrCreatePen(palette.RulerBrush, 1.0);
            foreach (int col in rulers)
            {
                if (col <= 0)
                    continue;

                double x = Math.Floor(TextHorizontalPadding - scrollX + (col * frame.CharAdvanceWidth)) + 0.5;
                if (x >= 0 && x <= viewport.Width)
                    context.DrawLine(rulerPen, new Point(x, 0), new Point(x, viewport.Height));
            }
        }
    }

    private void RenderSelectionLayer(DrawingContext context, ViewportFrame frame, bool isFocused)
    {
        if (frame.VisibleRows.IsEmpty)
            return;

        EditorPalette palette = frame.Palette;
        EditorSessionState state = frame.State;
        Interval<ByteOffset> visibleWindow = new(
            frame.VisibleRows[0].Descriptor.VisibleByteSpan.Start,
            frame.VisibleRows[^1].Descriptor.VisibleByteSpan.End);

        if (state.Search.Value is SearchOpen { Matches.IsEmpty: false } searchOpen)
        {
            Pen activeBorderPen = GetOrCreatePen(palette.ActiveSearchMatchBorder, 1.0);
            int firstIdx = FindFirstIntervalEndingAfter(searchOpen.Matches, visibleWindow.Start);
            for (int i = firstIdx; i < searchOpen.Matches.Length; i++)
            {
                Interval<ByteOffset> match = searchOpen.Matches[i];
                if (match.Start > visibleWindow.End)
                    break;

                bool isActive = i == searchOpen.ActiveMatchIndex;
                DrawByteIntervalRects(
                    context,
                    frame,
                    match,
                    isActive ? palette.ActiveSearchMatchBackground : palette.SearchMatchBackground,
                    isActive ? activeBorderPen : null,
                    cornerRadius: 2.5f,
                    extendNewline: false);
            }
        }

        if (state.Tabstops.Value is ActiveTabstops tabstops)
        {
            Pen tabstopPen = GetOrCreatePen(palette.TabstopBorder, 1.0);
            foreach (AnchoredInterval anchored in tabstops.CurrentGroup.Spans)
            {
                Interval<ByteOffset> span = anchored.Resolve(state.Document.Buffer);
                if (span.End < visibleWindow.Start || span.Start > visibleWindow.End)
                    continue;

                if (span.IsEmpty)
                {
                    if (TryResolvePointBox(frame, span.Start, width: 3.0, out Rect caretBox))
                        context.DrawRectangle(palette.TabstopBackground, tabstopPen, caretBox, 2.0, 2.0);
                }
                else
                {
                    DrawByteIntervalRects(context, frame, span, palette.TabstopBackground, tabstopPen, cornerRadius: 2.0f, extendNewline: false);
                }
            }
        }

        if (!frame.Peers.IsEmpty)
        {
            foreach (PeerPresence peer in frame.Peers)
            {
                Color fill = Color.FromArgb(64, peer.AccentColor.R, peer.AccentColor.G, peer.AccentColor.B);
                IBrush peerFill = GetOrCreateColorBrush(fill);
                foreach (AnchoredSelection anchoredSel in peer.Selections)
                {
                    SelectionRange resolved = anchoredSel.Resolve(state.Document.Buffer);
                    if (!resolved.IsCaret)
                        DrawByteIntervalRects(context, frame, resolved.Span, peerFill, borderPen: null, cornerRadius: 2.0f, extendNewline: true);
                }
            }
        }

        IBrush selectionBrush = isFocused ? palette.SelectionBackground : palette.SelectionUnfocusedBackground;
        foreach (SelectionRange range in state.Selections.Ranges)
        {
            if (range.IsCaret)
                continue;

            DrawByteIntervalRects(context, frame, range.Span, selectionBrush, borderPen: null, cornerRadius: 2.0f, extendNewline: true);
        }

        if (state.Selections.Primary.IsCaret &&
            BracketAnalyzer.TryFindMatchingPair(
                state.Text,
                state.Selections.Primary.Head,
                state.Document.StyleLayers,
                out ByteOffset openBracket,
                out ByteOffset closeBracket))
        {
            Pen bracketPen = GetOrCreatePen(palette.BracketMatchBorder, 1.0);
            DrawByteIntervalRects(
                context,
                frame,
                new Interval<ByteOffset>(openBracket, openBracket + 1),
                palette.BracketMatchBackground,
                bracketPen,
                cornerRadius: 2.0f,
                extendNewline: false);
            DrawByteIntervalRects(
                context,
                frame,
                new Interval<ByteOffset>(closeBracket, closeBracket + 1),
                palette.BracketMatchBackground,
                bracketPen,
                cornerRadius: 2.0f,
                extendNewline: false);
        }
    }

    private void RenderTextLayer(
        DrawingContext context,
        ViewportFrame frame,
        CodeLens? hoveredCodeLens,
        List<CodeLensHitBounds> codeLensHitOutput)
    {
        EditorPalette palette = frame.Palette;
        EditorSessionState state = frame.State;
        double scrollX = frame.ScrollOffset.X;
        double scrollY = frame.ScrollOffset.Y;
        int tabSize = Math.Max(1, state.Options.TabSize);

        if (frame.Options.ShowIndentGuides && !frame.VisibleRows.IsEmpty)
        {
            ActiveIndentGuideSpan activeGuide = default;
            bool hasActiveGuide = frame.Options.HighlightActiveIndentGuide &&
                                  BracketAnalyzer.TryFindActiveIndentGuide(
                                      state.Text,
                                      state.Text.ToPosition(state.Selections.Primary.Head).Line,
                                      tabSize,
                                      out activeGuide);

            Pen guidePen = GetOrCreatePen(palette.IndentGuideBrush, 1.0);
            Pen activeGuidePen = GetOrCreatePen(palette.ActiveIndentGuideBrush, 1.0);

            foreach (FormattedVisualRow visualRow in frame.VisibleRows)
            {
                DisplayRowDescriptor desc = visualRow.Descriptor;
                if (desc.IsContinuationRow)
                    continue;

                int indentCols = ResolveIndentGuideColumns(state.Text, desc.DocumentLine, tabSize);
                if (indentCols <= tabSize && !(hasActiveGuide && desc.DocumentLine >= activeGuide.StartDocumentLine && desc.DocumentLine <= activeGuide.EndDocumentLine))
                    continue;

                double top = desc.TextTopY - scrollY;
                double bottom = top + frame.LineHeight;

                for (int col = tabSize; col < indentCols; col += tabSize)
                {
                    bool isActiveCol = hasActiveGuide &&
                                       col == activeGuide.Column &&
                                       desc.DocumentLine >= activeGuide.StartDocumentLine &&
                                       desc.DocumentLine <= activeGuide.EndDocumentLine;
                    double x = Math.Floor(TextHorizontalPadding - scrollX + (col * frame.CharAdvanceWidth)) + 0.5;
                    if (x >= 0 && x <= frame.ViewportSize.Width)
                        context.DrawLine(isActiveCol ? activeGuidePen : guidePen, new Point(x, top), new Point(x, bottom));
                }
            }
        }

        bool showWhitespace = frame.Options.ShowWhitespace;
        Pen compositionPen = GetOrCreateDashedPen(palette.CompositionUnderline);

        foreach (FormattedVisualRow visualRow in frame.VisibleRows)
        {
            DisplayRowDescriptor desc = visualRow.Descriptor;
            double rowOriginX = TextHorizontalPadding - scrollX + desc.HangingIndentPixels(frame.CharAdvanceWidth);
            double rowTopY = desc.TextTopY - scrollY;
            double textOriginY = rowTopY + ((frame.LineHeight - visualRow.TextLine.Height) * 0.5);

            visualRow.TextLine.Draw(context, new Point(rowOriginX, textOriginY));

            if (showWhitespace && visualRow.RawLineText.Length > 0)
                RenderSpaceDots(context, visualRow, rowOriginX, rowTopY, frame.LineHeight, palette.WhitespaceBrush);

            if (!visualRow.Pills.IsEmpty)
            {
                foreach (InlinePillInfo pill in visualRow.Pills)
                {
                    if (pill.Kind == InlinePillKind.Preedit)
                    {
                        double x1 = rowOriginX + visualRow.TextLine.GetDistanceFromCharacterHit(new CharacterHit(pill.TextSourceIndex));
                        double x2 = rowOriginX + visualRow.TextLine.GetDistanceFromCharacterHit(new CharacterHit(pill.TextSourceIndex + pill.TextSourceLength));
                        double uy = Math.Floor(textOriginY + visualRow.TextLine.Baseline + 2.0) + 0.5;
                        if (x2 > x1)
                            context.DrawLine(compositionPen, new Point(x1, uy), new Point(x2, uy));
                    }
                }
            }

            if (!state.Document.DiagnosticLayers.IsEmpty)
                RenderRowDiagnosticSquiggles(context, frame, visualRow, rowOriginX, textOriginY);
        }

        ImmutableArray<InterLineRow> interLines = frame.Map.InterLineRows;
        double maxVisibleY = scrollY + frame.ViewportSize.Height;

        for (int idx = frame.Map.FindFirstInterLineAtOrAfterY(scrollY); idx < interLines.Length; idx++)
        {
            InterLineRow inter = interLines[idx];
            if (inter.TopY > maxVisibleY)
                break;

            switch (inter.Value)
            {
                case CodeLensInterLine codeLensRow:
                    RenderCodeLensRow(context, frame, codeLensRow, hoveredCodeLens, codeLensHitOutput);
                    break;

                case GhostTailInterLine ghostTail:
                    RenderGhostTailRow(context, frame, ghostTail);
                    break;

                case DeletedHunkInterLine deletedHunk:
                    RenderDeletedHunkLines(context, frame, deletedHunk);
                    break;
            }
        }
    }

    private void RenderCaretLayer(
        DrawingContext context,
        ViewportFrame frame,
        bool isFocused,
        bool caretBlinkVisible)
    {
        EditorSessionState state = frame.State;

        if (!frame.Peers.IsEmpty)
        {
            double tagFontSize = Math.Max(10.0, Math.Round(frame.FontSize * 0.78, 1));
            foreach (PeerPresence peer in frame.Peers)
            {
                IBrush accentBrush = GetOrCreateColorBrush(peer.AccentColor);
                for (int i = 0; i < peer.Selections.Length; i++)
                {
                    SelectionRange range = peer.Selections[i].Resolve(state.Document.Buffer);
                    if (!TryResolveCaretPosition(frame, range.Head, range.HeadAffinity, isPrimaryWithPreedit: false, out Point caretTop))
                        continue;

                    context.FillRectangle(accentBrush, new Rect(caretTop.X, caretTop.Y, 2.0, frame.LineHeight));

                    if (i == 0 && !string.IsNullOrEmpty(peer.DisplayName))
                    {
                        var label = new FormattedText(
                            peer.DisplayName,
                            CultureInfo.InvariantCulture,
                            FlowDirection.LeftToRight,
                            frame.Typeface,
                            tagFontSize,
                            Brushes.White);
                        double tagW = label.WidthIncludingTrailingWhitespace + 8.0;
                        double tagH = label.Height + 2.0;
                        double tagY = caretTop.Y >= tagH ? caretTop.Y - tagH : caretTop.Y + frame.LineHeight;
                        context.FillRectangle(accentBrush, new Rect(caretTop.X, tagY, tagW, tagH), 3.0f);
                        context.DrawText(label, new Point(caretTop.X + 4.0, tagY + 1.0));
                    }
                }
            }
        }

        if (!isFocused || !caretBlinkVisible)
            return;

        bool hasPreedit = state.Composition.IsActive;
        int primaryIdx = state.Selections.PrimaryIndex;
        ImmutableArray<SelectionRange> ranges = state.Selections.Ranges;

        for (int i = 0; i < ranges.Length; i++)
        {
            SelectionRange range = ranges[i];
            bool isPrimary = i == primaryIdx;
            if (!TryResolveCaretPosition(frame, range.Head, range.HeadAffinity, isPrimary && hasPreedit, out Point pt))
                continue;

            double width = isPrimary ? 2.0 : 1.5;
            context.FillRectangle(frame.Palette.CaretBrush, new Rect(Math.Round(pt.X), pt.Y, width, frame.LineHeight));
        }
    }

    private void RenderRowDiagnosticSquiggles(
        DrawingContext context,
        ViewportFrame frame,
        FormattedVisualRow visualRow,
        double rowOriginX,
        double textOriginY)
    {
        Interval<ByteOffset> rowSpan = visualRow.Descriptor.VisibleByteSpan;
        Interval<ByteOffset> querySpan = new(rowSpan.Start, rowSpan.End + 1);
        double waveY = textOriginY + visualRow.TextLine.Baseline + 2.0;

        foreach (DecorationLayer<DiagnosticSpan, DiagnosticPayload> layer in frame.State.Document.DiagnosticLayers)
        {
            if (layer.Tree.IsEmpty)
                continue;

            foreach (var (diagSpan, payload) in layer.Tree.QueryOverlapping(querySpan))
            {
                double x1;
                double x2;

                if (diagSpan.IsEmpty)
                {
                    if (diagSpan.Start < rowSpan.Start || diagSpan.Start > rowSpan.End)
                        continue;

                    x1 = rowOriginX + visualRow.ByteOffsetToX(diagSpan.Start);
                    x2 = x1 + Math.Max(6.0, frame.CharAdvanceWidth);
                }
                else
                {
                    if (!diagSpan.TryIntersect(rowSpan, out Interval<ByteOffset> overlap) || overlap.IsEmpty)
                        continue;

                    x1 = rowOriginX + visualRow.ByteOffsetToX(overlap.Start);
                    x2 = rowOriginX + visualRow.ByteOffsetToX(overlap.End);
                    if (x2 - x1 < 4.0)
                        x2 = x1 + Math.Max(6.0, frame.CharAdvanceWidth);
                }

                Pen pen = GetOrCreatePen(frame.Palette.ResolveDiagnosticBrush(payload.Severity), 1.15);
                DrawZigZagWave(context, pen, x1, x2, waveY);
            }
        }
    }

    private static void DrawZigZagWave(DrawingContext context, Pen pen, double x1, double x2, double y)
    {
        const double step = 3.0;
        const double amp = 1.6;
        if (x2 <= x1)
            return;

        var geo = new StreamGeometry();
        using (StreamGeometryContext g = geo.Open())
        {
            g.BeginFigure(new Point(x1, y), isFilled: false);
            bool up = true;
            for (double x = x1 + step; x <= x2 + 0.5; x += step)
            {
                double clampedX = Math.Min(x, x2);
                g.LineTo(new Point(clampedX, up ? y - amp : y + amp));
                up = !up;
            }
            g.EndFigure(isClosed: false);
        }

        context.DrawGeometry(null, pen, geo);
    }

    private void RenderSpaceDots(
        DrawingContext context,
        FormattedVisualRow visualRow,
        double rowOriginX,
        double rowTopY,
        double lineHeight,
        IBrush brush)
    {
        string raw = visualRow.RawLineText;
        double cy = rowTopY + (lineHeight * 0.5);
        int relByte = 0;

        for (int i = 0; i < raw.Length; i++)
        {
            char ch = raw[i];
            if (ch == ' ')
            {
                ByteOffset spaceByte = visualRow.Descriptor.VisibleByteSpan.Start + relByte;
                double xLeft = visualRow.ByteOffsetToX(spaceByte);
                double xRight = visualRow.ByteOffsetToX(spaceByte + 1);
                double cx = rowOriginX + ((xLeft + xRight) * 0.5);
                context.DrawEllipse(brush, null, new Point(cx, cy), 1.25, 1.25);
                relByte += 1;
            }
            else if (char.IsHighSurrogate(ch) && i + 1 < raw.Length && char.IsLowSurrogate(raw[i + 1]))
            {
                relByte += 4;
                i++;
            }
            else
            {
                relByte += ch < 0x80 ? 1 : (ch < 0x800 ? 2 : 3);
            }
        }
    }

    private void RenderCodeLensRow(
        DrawingContext context,
        ViewportFrame frame,
        CodeLensInterLine row,
        CodeLens? hoveredCodeLens,
        List<CodeLensHitBounds> hitOutput)
    {
        double fontSize = Math.Max(10.0, Math.Round(frame.FontSize * 0.85, 1));
        double x = TextHorizontalPadding - frame.ScrollOffset.X + (row.IndentColumns * frame.CharAdvanceWidth);
        double topY = row.TopY - frame.ScrollOffset.Y;

        for (int i = 0; i < row.Items.Length; i++)
        {
            if (i > 0)
            {
                var sep = new FormattedText(
                    "  |  ",
                    CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight,
                    frame.Typeface,
                    fontSize,
                    frame.Palette.GutterForeground);
                double sepY = topY + ((row.Height - sep.Height) * 0.5);
                context.DrawText(sep, new Point(x, sepY));
                x += sep.WidthIncludingTrailingWhitespace;
            }

            CodeLens item = row.Items[i];
            bool isHovered = hoveredCodeLens is { } h && h == item;
            IBrush brush = isHovered ? frame.Palette.CodeLensHoverForeground : frame.Palette.CodeLensForeground;
            var formatted = new FormattedText(
                item.Title,
                CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                frame.Typeface,
                fontSize,
                brush);

            double textY = topY + ((row.Height - formatted.Height) * 0.5);
            double w = formatted.WidthIncludingTrailingWhitespace;
            context.DrawText(formatted, new Point(x, textY));
            hitOutput.Add(new CodeLensHitBounds(new Rect(x, topY, Math.Max(8.0, w), row.Height), item));
            x += w;
        }
    }

    private static void RenderGhostTailRow(
        DrawingContext context,
        ViewportFrame frame,
        GhostTailInterLine ghostTail)
    {
        var italicFace = new Typeface(frame.Typeface.FontFamily, FontStyle.Italic, frame.Typeface.Weight);
        double baseX = TextHorizontalPadding - frame.ScrollOffset.X;
        double topY = ghostTail.TopY - frame.ScrollOffset.Y;

        for (int i = 0; i < ghostTail.ContinuationLines.Length; i++)
        {
            string lineText = ghostTail.ContinuationLines[i].Replace("\t", new string(' ', Math.Max(1, frame.State.Options.TabSize)));
            if (lineText.Length == 0)
                continue;

            double y = topY + (i * frame.LineHeight);
            if (y + frame.LineHeight < 0 || y > frame.ViewportSize.Height)
                continue;

            var ft = new FormattedText(
                lineText,
                CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                italicFace,
                frame.FontSize,
                frame.Palette.GhostTextForeground);
            context.DrawText(ft, new Point(baseX, y + ((frame.LineHeight - ft.Height) * 0.5)));
        }
    }

    private static void RenderDeletedHunkLines(
        DrawingContext context,
        ViewportFrame frame,
        DeletedHunkInterLine deletedHunk)
    {
        double baseX = TextHorizontalPadding - frame.ScrollOffset.X;
        double topY = deletedHunk.TopY - frame.ScrollOffset.Y;
        int tabSize = Math.Max(1, frame.State.Options.TabSize);

        for (int i = 0; i < deletedHunk.Lines.Length; i++)
        {
            double y = topY + (i * frame.LineHeight);
            if (y + frame.LineHeight < 0 || y > frame.ViewportSize.Height)
                continue;

            string expanded = ExpandTabs(deletedHunk.Lines[i], tabSize);
            if (expanded.Length == 0)
                continue;

            var ft = new FormattedText(
                expanded,
                CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                frame.Typeface,
                frame.FontSize,
                frame.Palette.Foreground);
            context.DrawText(ft, new Point(baseX, y + ((frame.LineHeight - ft.Height) * 0.5)));
        }
    }

    private static string ExpandTabs(string text, int tabSize)
    {
        if (!text.Contains('\t'))
            return text;

        var sb = new System.Text.StringBuilder(text.Length + 8);
        int col = 0;
        foreach (char ch in text)
        {
            if (ch == '\t')
            {
                int spaces = tabSize - (col % tabSize);
                sb.Append(' ', spaces);
                col += spaces;
            }
            else
            {
                sb.Append(ch);
                col++;
            }
        }
        return sb.ToString();
    }

    private static void DrawByteIntervalRects(
        DrawingContext context,
        ViewportFrame frame,
        Interval<ByteOffset> span,
        IBrush fillBrush,
        Pen? borderPen,
        float cornerRadius,
        bool extendNewline)
    {
        if (span.IsEmpty || frame.VisibleRows.IsEmpty)
            return;

        double scrollX = frame.ScrollOffset.X;
        double scrollY = frame.ScrollOffset.Y;

        foreach (FormattedVisualRow visualRow in frame.VisibleRows)
        {
            DisplayRowDescriptor desc = visualRow.Descriptor;
            Interval<ByteOffset> rowSpan = desc.VisibleByteSpan;

            if (span.End < rowSpan.Start || span.Start > rowSpan.End)
                continue;
            if (span.End == rowSpan.Start)
                continue;
            if (span.Start == rowSpan.End && (!extendNewline || desc.HasWrappedContinuation || span.End <= rowSpan.End))
                continue;

            ByteOffset segStart = span.Start > rowSpan.Start ? span.Start : rowSpan.Start;
            ByteOffset segEnd = span.End < rowSpan.End ? span.End : rowSpan.End;

            double rowOriginX = TextHorizontalPadding - scrollX + desc.HangingIndentPixels(frame.CharAdvanceWidth);
            double x1 = rowOriginX + visualRow.ByteOffsetToX(segStart);
            double x2 = rowOriginX + visualRow.ByteOffsetToX(segEnd);

            if (extendNewline && !desc.HasWrappedContinuation && span.End > rowSpan.End)
                x2 += frame.CharAdvanceWidth * 0.65;

            if (x2 <= x1)
                continue;

            var rect = new Rect(x1, desc.TextTopY - scrollY, x2 - x1, frame.LineHeight);
            if (borderPen is not null)
                context.DrawRectangle(fillBrush, borderPen, rect, cornerRadius, cornerRadius);
            else
                context.FillRectangle(fillBrush, rect, cornerRadius);
        }
    }

    private static bool TryResolvePointBox(ViewportFrame frame, ByteOffset offset, double width, out Rect box)
    {
        if (TryResolveCaretPosition(frame, offset, Affinity.Forward, isPrimaryWithPreedit: false, out Point pt))
        {
            box = new Rect(pt.X, pt.Y, width, frame.LineHeight);
            return true;
        }

        box = default;
        return false;
    }

    internal static bool TryResolveCaretPosition(
        ViewportFrame frame,
        ByteOffset offset,
        Affinity affinity,
        bool isPrimaryWithPreedit,
        out Point viewportTopLeft)
    {
        int rowIdx = frame.Map.GetRowIndexForByteOffset(offset, affinity);
        if (frame.TryGetVisibleRow(rowIdx, out FormattedVisualRow visibleRow))
        {
            DisplayRowDescriptor desc = visibleRow.Descriptor;
            double rowOriginX = TextHorizontalPadding - frame.ScrollOffset.X + desc.HangingIndentPixels(frame.CharAdvanceWidth);
            double localX = isPrimaryWithPreedit
                ? visibleRow.PrimaryCaretToX(offset, hasPreeditOnRow: true)
                : visibleRow.ByteOffsetToX(offset);
            viewportTopLeft = new Point(rowOriginX + localX, desc.TextTopY - frame.ScrollOffset.Y);
            return true;
        }

        viewportTopLeft = default;
        return false;
    }

    private static int ResolveIndentGuideColumns(Rope text, int docLine, int tabSize)
    {
        if (BracketAnalyzer.TryMeasureNonBlankIndent(text, docLine, tabSize, out int directIndent))
            return directIndent;

        // Blank line inherits minimum surrounding block indentation so indent guides don't break across empty lines.
        int prev = -1;
        for (int l = docLine - 1, n = 0; l >= 0 && n < 24; l--, n++)
        {
            if (BracketAnalyzer.TryMeasureNonBlankIndent(text, l, tabSize, out int ind))
            {
                prev = ind;
                break;
            }
        }

        int next = -1;
        for (int l = docLine + 1, n = 0; l < text.LineCount && n < 24; l++, n++)
        {
            if (BracketAnalyzer.TryMeasureNonBlankIndent(text, l, tabSize, out int ind))
            {
                next = ind;
                break;
            }
        }

        return prev > 0 && next > 0 ? Math.Min(prev, next) : 0;
    }

    private static int FindFirstIntervalEndingAfter(ImmutableArray<Interval<ByteOffset>> sorted, ByteOffset minEnd)
    {
        int lo = 0;
        int hi = sorted.Length - 1;
        int ans = sorted.Length;
        while (lo <= hi)
        {
            int mid = lo + ((hi - lo) >> 1);
            if (sorted[mid].End >= minEnd)
            {
                ans = mid;
                hi = mid - 1;
            }
            else
            {
                lo = mid + 1;
            }
        }
        return ans;
    }

    private static void DrawDiagonalHatch(DrawingContext context, Rect rect, Pen pen)
    {
        if (rect.Width <= 0 || rect.Height <= 0)
            return;

        using (context.PushClip(rect))
        {
            const double spacing = 8.0;
            double startX = -rect.Height;
            for (double x = startX; x < rect.Width + rect.Height; x += spacing)
            {
                context.DrawLine(
                    pen,
                    new Point(rect.Left + x, rect.Bottom),
                    new Point(rect.Left + x + rect.Height, rect.Top));
            }
        }
    }

    private ImmutableSolidColorBrush GetOrCreateColorBrush(Color color)
    {
        if (!_colorBrushCache.TryGetValue(color, out ImmutableSolidColorBrush? brush))
        {
            brush = new ImmutableSolidColorBrush(color);
            _colorBrushCache[color] = brush;
        }
        return brush;
    }

    private Pen GetOrCreatePen(IBrush brush, double thickness)
    {
        if (!_penCache.TryGetValue(brush, out Pen? pen))
        {
            pen = new Pen(brush, thickness);
            _penCache[brush] = pen;
        }
        return pen;
    }

    private Pen GetOrCreateDashedPen(IBrush brush)
    {
        if (!_dashedPenCache.TryGetValue(brush, out Pen? pen))
        {
            pen = new Pen(brush, 1.35, new DashStyle([2.5, 2.0], 0));
            _dashedPenCache[brush] = pen;
        }
        return pen;
    }
}
