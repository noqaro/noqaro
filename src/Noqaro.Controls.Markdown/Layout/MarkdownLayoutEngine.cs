using Avalonia;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Noqaro.Controls.Markdown.State;

namespace Noqaro.Controls.Markdown.Layout;

internal sealed class MarkdownLayoutEngine
{
    public BlockVisualLayout MeasureBlock(
        MdBlock block,
        double availableWidth,
        MarkdownPalette palette,
        MarkdownLabels labels,
        IMarkdownSyntaxHighlighter highlighter,
        IMarkdownIconProvider? iconProvider,
        MarkdownImageCache imageCache,
        IMarkdownResourceResolver? resourceResolver,
        MarkdownState state,
        int themeVersion,
        Action onAsyncMediaUpdated,
        CancellationToken attachmentToken)
    {
        double width = Math.Max(60, availableWidth);
        var paint = new List<PaintItem>();
        var regions = new List<TextRegion>();
        var hotspots = new List<HotspotRegion>();
        var hScrolls = new List<HorizontalScrollRegion>();
        var subAnchors = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);

        var ctx = new MarkdownLayoutContext(
            palette,
            labels,
            highlighter,
            iconProvider,
            imageCache,
            resourceResolver,
            state,
            onAsyncMediaUpdated,
            attachmentToken,
            paint,
            regions,
            hotspots,
            hScrolls,
            subAnchors);

        double height = LayoutBlock(block, 0, 0, width, 0, in ctx);

        return new BlockVisualLayout
        {
            Block = block,
            Width = width,
            ThemeVersion = themeVersion,
            LayoutStateHash = state.ComputeBlockLayoutStateHash(block),
            Height = height,
            PaintItems = paint,
            TextRegions = regions,
            Hotspots = hotspots,
            HorizontalScrollRegions = hScrolls,
            SubAnchorOffsets = subAnchors,
        };
    }

    private double LayoutBlock(MdBlock block, double x, double y, double width, int listDepth, in MarkdownLayoutContext ctx) =>
        block switch
        {
            MdHeadingBlock h => LayoutHeading(h, x, y, width, in ctx),
            MdParagraphBlock p => LayoutParagraph(p, x, y, width, in ctx),
            MdCodeBlock c => LayoutCodeBlock(c, x, y, width, in ctx),
            MdQuoteBlock q => LayoutQuote(q, x, y, width, in ctx),
            MdListBlock l => LayoutList(l, x, y, width, listDepth, in ctx),
            MdAdmonitionBlock a => LayoutAdmonition(a, x, y, width, in ctx),
            MdTabGroupBlock t => LayoutTabGroup(t, x, y, width, in ctx),
            MdCardGridBlock cg => LayoutCardGrid(cg, x, y, width, in ctx),
            MdMathBlock m => LayoutMathBlock(m, x, y, width, in ctx),
            MdTableBlock tbl => LayoutTable(tbl, x, y, width, in ctx),
            MdDefinitionListBlock dl => LayoutDefinitionList(dl, x, y, width, in ctx),
            MdTocBlock toc => LayoutToc(toc, x, y, width, in ctx),
            MdFootnoteSectionBlock fn => LayoutFootnotes(fn, x, y, width, in ctx),
            MdImageBlock img => LayoutImage(img, x, y, width, in ctx),
            MdThematicBreakBlock => LayoutThematicBreak(x, y, width, in ctx),
            _ => 0,
        };

    private static double LayoutHeading(MdHeadingBlock heading, double x, double y, double width, in MarkdownLayoutContext ctx)
    {
        var palette = ctx.Palette;
        var (fontSize, lineHeight, topPad, bottomPad) = heading.Level switch
        {
            1 => (28.0, 35.0, 4.0, 4.0),
            2 => (20.5, 27.5, 18.0, 2.0),
            3 => (16.5, 23.0, 12.0, 0.0),
            4 => (14.5, 21.0, 8.0, 0.0),
            _ => (13.5, 19.5, 6.0, 0.0),
        };

        FontWeight weight = heading.Level == 1 ? FontWeight.Bold : FontWeight.SemiBold;
        var layout = MarkdownTextLayoutBuilder.BuildRichText(
            heading.Text,
            in ctx,
            Math.Max(40, width - 24),
            fontSize,
            lineHeight,
            weight,
            palette.HeadingForeground);

        var origin = new Point(x, y + topPad);
        var bounds = new Rect(origin, new Size(layout.WidthIncludingTrailingWhitespace, layout.Height));
        ctx.Paint.Add(new TextPaint(origin, layout, heading.Text));
        ctx.Regions.Add(new TextRegion(origin, bounds, layout, heading.Text.PlainText, heading.Text));

        if (!string.IsNullOrEmpty(heading.AnchorId))
        {
            double anchorX = Math.Min(x + width - 20, x + layout.WidthIncludingTrailingWhitespace + 8);
            ctx.Hotspots.Add(new HotspotRegion(
                new Rect(anchorX, y + topPad + (layout.Height - 20) / 2, 20, 20),
                HotspotKind.HeadingAnchorCopy,
                heading.BlockId,
                heading.AnchorId));
        }

        return topPad + layout.Height + bottomPad;
    }

    private static double LayoutParagraph(MdParagraphBlock paragraph, double x, double y, double width, in MarkdownLayoutContext ctx)
    {
        if (paragraph.Text.IsEmpty)
            return 0;

        var layout = MarkdownTextLayoutBuilder.BuildRichText(paragraph.Text, in ctx, width);
        var origin = new Point(x, y);
        ctx.Paint.Add(new TextPaint(origin, layout, paragraph.Text));
        ctx.Regions.Add(new TextRegion(origin, new Rect(origin, new Size(width, layout.Height)), layout, paragraph.Text.PlainText, paragraph.Text));
        return layout.Height;
    }

    private static double LayoutCodeBlock(MdCodeBlock code, double x, double y, double width, in MarkdownLayoutContext ctx)
    {
        var palette = ctx.Palette;
        var labels = ctx.Labels;
        var state = ctx.State;

        const double headerHeight = 36;
        const double paddingX = 16;
        const double paddingY = 12;
        const double radius = 10;
        double codeFontSize = 13.0;
        double codeLineHeight = 21.5;

        string[] lines = code.Code.Length == 0 ? [string.Empty] : code.Code.Split('\n');
        bool showLineNumbers = code.StartLineNumber.HasValue;
        int startLine = code.StartLineNumber ?? 1;
        double gutterWidth = showLineNumbers
            ? Math.Max(36, (startLine + lines.Length).ToString().Length * 8 + 20)
            : 0;

        var codeLayout = MarkdownTextLayoutBuilder.BuildCodeText(
            code.Code,
            code.Language,
            palette,
            ctx.Highlighter,
            codeFontSize,
            codeLineHeight);

        double viewportW = Math.Max(16, width - gutterWidth - 4);
        double leftCodePad = showLineNumbers ? 10 : paddingX;
        double contentW = codeLayout.WidthIncludingTrailingWhitespace + leftCodePad + paddingX + (code.Annotations.IsEmpty ? 0 : 32);
        bool hasHScroll = contentW > viewportW + 2;
        double scrollBarBand = hasHScroll ? 14 : 0;

        double bodyHeight = lines.Length * codeLineHeight + paddingY * 2 + scrollBarBand;
        double totalHeight = headerHeight + bodyHeight;
        int outerBgIndex = ctx.Paint.Count;

        var headerRect = new Rect(x + 1, y + 1, Math.Max(0, width - 2), headerHeight - 1);
        ctx.Paint.Add(new RoundedRectPaint(headerRect, new CornerRadius(radius - 1, radius - 1, 0, 0), palette.CodeBlockHeaderBackground));
        ctx.Paint.Add(new LinePaint(new Point(x + 1, y + headerHeight), new Point(x + width - 1, y + headerHeight), palette.CodeBlockBorder, 1.0));

        double cursorX = x + paddingX;
        if (!string.IsNullOrWhiteSpace(code.Title))
        {
            var titleTl = MarkdownTextLayoutBuilder.BuildPlainText(
                code.Title,
                palette.MonoFont,
                12.0,
                16,
                palette.SecondaryForeground,
                FontWeight.SemiBold,
                Math.Max(40, width - 140));
            ctx.Paint.Add(new TextPaint(new Point(cursorX, y + (headerHeight - titleTl.Height) / 2), titleTl));
            cursorX += titleTl.WidthIncludingTrailingWhitespace + 8;
        }

        if (!string.IsNullOrWhiteSpace(code.Language))
        {
            string langText = code.Language.ToUpperInvariant();
            var langTl = MarkdownTextLayoutBuilder.BuildPlainText(
                langText,
                palette.MonoFont,
                10.5,
                14,
                palette.MutedForeground,
                FontWeight.SemiBold);
            double pillW = langTl.WidthIncludingTrailingWhitespace + 12;
            double pillH = 18;
            var pillRect = new Rect(cursorX, y + (headerHeight - pillH) / 2, pillW, pillH);
            ctx.Paint.Add(new RoundedRectPaint(pillRect, 4, palette.SurfaceHoverBrush));
            ctx.Paint.Add(new TextPaint(new Point(pillRect.X + 6, pillRect.Y + (pillH - langTl.Height) / 2), langTl));
        }

        bool isCopied = state.CopiedCodeBlockId == code.BlockId;
        string copyLabel = isCopied ? $"✓ {labels.Copied}" : labels.Copy;
        var copyLayout = MarkdownTextLayoutBuilder.BuildPlainText(
            copyLabel,
            palette.BodyFont,
            12.0,
            16,
            isCopied ? palette.TipPalette.TitleForeground : palette.MutedForeground,
            FontWeight.Medium);

        double btnW = copyLayout.WidthIncludingTrailingWhitespace + 16;
        double btnH = 24;
        var btnRect = new Rect(x + width - btnW - 10, y + (headerHeight - btnH) / 2, btnW, btnH);
        ctx.Paint.Add(new TextPaint(new Point(btnRect.X + 8, btnRect.Y + (btnH - copyLayout.Height) / 2), copyLayout));
        ctx.Hotspots.Add(new HotspotRegion(btnRect, HotspotKind.CodeCopy, code.BlockId, code.Code));

        double codeStartY = y + headerHeight + paddingY;
        double codeStartX = x + gutterWidth + leftCodePad;
        double textAreaH = Math.Max(16, bodyHeight - scrollBarBand);
        var codeClip = new Rect(x + gutterWidth + 2, y + headerHeight, viewportW, textAreaH);

        if (!code.HighlightedLines.IsEmpty)
        {
            for (int i = 0; i < lines.Length; i++)
            {
                if (code.HighlightedLines.Contains(i + 1))
                {
                    double ly = codeStartY + i * codeLineHeight;
                    ctx.Paint.Add(new RoundedRectPaint(new Rect(x + 1, ly, Math.Max(0, width - 2), codeLineHeight), 0, palette.CodeLineHighlightBackground));
                    ctx.Paint.Add(new RoundedRectPaint(new Rect(x + 1, ly, 3.0, codeLineHeight), 0, palette.CodeLineHighlightAccent));
                }
            }
        }

        if (showLineNumbers)
        {
            for (int i = 0; i < lines.Length; i++)
            {
                var numLayout = MarkdownTextLayoutBuilder.BuildPlainText(
                    (startLine + i).ToString(),
                    palette.MonoFont,
                    12.0,
                    codeLineHeight,
                    palette.CodeLineNumberForeground);
                double numX = x + gutterWidth - numLayout.WidthIncludingTrailingWhitespace - 10;
                ctx.Paint.Add(new TextPaint(new Point(numX, codeStartY + i * codeLineHeight), numLayout));
            }
        }

        var codeOrigin = new Point(codeStartX, codeStartY);
        ctx.Paint.Add(new TextPaint(codeOrigin, codeLayout, null, codeClip, IsCode: true, IsHorizontallyScrollable: hasHScroll));
        ctx.Regions.Add(new TextRegion(codeOrigin, codeClip, codeLayout, code.Code, null, IsCode: true, IsHorizontallyScrollable: hasHScroll));

        if (hasHScroll)
        {
            double trackX = x + gutterWidth + 10;
            double trackY = y + headerHeight + bodyHeight - 10;
            double trackW = Math.Max(20, viewportW - 18);
            ctx.HScrolls.Add(new HorizontalScrollRegion(
                code.BlockId,
                new Rect(x + gutterWidth + 2, y + headerHeight, viewportW, bodyHeight),
                new Rect(trackX, trackY, trackW, 5),
                new Rect(trackX, trackY - 4, trackW, 13),
                contentW));
        }

        if (!code.Annotations.IsEmpty)
        {
            foreach (var ann in code.Annotations)
            {
                if ((uint)ann.LineIndex >= (uint)lines.Length)
                    continue;

                double lineY = codeStartY + ann.LineIndex * codeLineHeight + codeLineHeight / 2;
                double badgeX = codeStartX + MeasureSingleLineWidth(lines[ann.LineIndex], palette.MonoFont, codeFontSize) + 20;
                bool isActive = state.ActiveAnnotation == (code.BlockId, ann.Number);
                ctx.Paint.Add(new AnnotationBadgePaint(new Point(badgeX, lineY), 9.0, ann.Number, isActive, codeClip, hasHScroll));
                ctx.Hotspots.Add(new HotspotRegion(
                    new Rect(badgeX - 11, lineY - 11, 22, 22),
                    HotspotKind.CodeAnnotation,
                    code.BlockId,
                    ann.Content.PlainText,
                    ann.Number,
                    IsHorizontallyScrollable: hasHScroll));
            }

            if (state.ActiveAnnotation is { BlockId: var activeBid, AnnotationNumber: var activeNum } && activeBid == code.BlockId)
            {
                var activeAnn = code.Annotations.FirstOrDefault(a => a.Number == activeNum);
                if (activeAnn is not null)
                {
                    var annLayout = MarkdownTextLayoutBuilder.BuildRichText(
                        activeAnn.Content,
                        in ctx,
                        Math.Max(80, width - 64),
                        13.5,
                        21.0);
                    double popH = Math.Max(40, annLayout.Height + 22);
                    var popRect = new Rect(x + 12, y + totalHeight, Math.Max(80, width - 24), popH);
                    ctx.Paint.Add(new RoundedRectPaint(popRect, 7, palette.PopoverBackground, palette.PopoverBorder, 1.0));
                    ctx.Paint.Add(new AnnotationBadgePaint(new Point(popRect.X + 20, popRect.Y + 20), 9.0, activeAnn.Number, true));
                    var popOrigin = new Point(popRect.X + 38, popRect.Y + 11);
                    ctx.Paint.Add(new TextPaint(popOrigin, annLayout, activeAnn.Content));
                    ctx.Regions.Add(new TextRegion(popOrigin, new Rect(popOrigin, new Size(annLayout.Width, annLayout.Height)), annLayout, activeAnn.Content.PlainText, activeAnn.Content));
                    totalHeight += popH + 12;
                }
            }
        }

        ctx.Paint.Insert(outerBgIndex, new RoundedRectPaint(new Rect(x, y, width, totalHeight), radius, palette.CodeBlockBackground, palette.CodeBlockBorder, 1.0));
        return totalHeight;
    }

    private double LayoutQuote(MdQuoteBlock quote, double x, double y, double width, in MarkdownLayoutContext ctx)
    {
        const double padLeft = 18;
        const double padY = 4;
        double curY = y + padY;
        double innerW = Math.Max(40, width - padLeft - 4);

        int barIndex = ctx.Paint.Count;
        for (int i = 0; i < quote.Children.Length; i++)
        {
            if (i > 0)
                curY += 8;
            curY += LayoutBlock(quote.Children[i], x + padLeft, curY, innerW, 0, in ctx);
        }

        double totalHeight = Math.Max(22, curY - y + padY);
        ctx.Paint.Insert(barIndex, new RoundedRectPaint(new Rect(x, y, 3.0, totalHeight), 1.5, ctx.Palette.QuoteBorder));
        return totalHeight;
    }

    private double LayoutList(MdListBlock list, double x, double y, double width, int listDepth, in MarkdownLayoutContext ctx)
    {
        var palette = ctx.Palette;
        double indent = listDepth > 0 ? 18 : 0;
        double markerCol = list.IsOrdered ? 28 : 22;
        double curY = y;
        double itemW = Math.Max(40, width - indent - markerCol);

        for (int i = 0; i < list.Items.Length; i++)
        {
            if (i > 0)
                curY += 8;

            var item = list.Items[i];
            double itemStartY = curY;

            if (item.TaskChecked.HasValue)
            {
                ctx.Paint.Add(new CheckboxPaint(new Rect(x + indent + 1, itemStartY + 4.5, 15, 15), item.TaskChecked.Value));
            }
            else if (list.IsOrdered)
            {
                string stepText = item.Marker.TrimEnd('.');
                ctx.Paint.Add(new StepBadgePaint(new Rect(x + indent, itemStartY + 2, 20, 20), stepText));
            }
            else
            {
                ctx.Paint.Add(new BulletPaint(new Point(x + indent + 8, itemStartY + palette.LineHeight / 2), listDepth, palette.MutedForeground));
            }

            for (int c = 0; c < item.Children.Length; c++)
            {
                if (c > 0)
                    curY += 6;
                curY += LayoutBlock(item.Children[c], x + indent + markerCol, curY, itemW, listDepth + 1, in ctx);
            }

            if (curY - itemStartY < palette.LineHeight)
                curY = itemStartY + palette.LineHeight;
        }

        return curY - y;
    }

    private double LayoutAdmonition(MdAdmonitionBlock adm, double x, double y, double width, in MarkdownLayoutContext ctx)
    {
        var palette = ctx.Palette;
        var admPalette = palette.GetAdmonitionPalette(adm.Kind);
        bool expanded = ctx.State.IsAdmonitionExpanded(adm);
        const double headerH = 40;
        const double padRight = 18;
        const double padBottom = 14;
        const double bodyLeft = 42;

        int bgIndex = ctx.Paint.Count;

        string titleText = string.IsNullOrWhiteSpace(adm.CustomTitle)
            ? ctx.Labels.GetAdmonitionTitle(adm.Kind)
            : adm.CustomTitle;

        ctx.Paint.Add(new AdmonitionIconPaint(new Point(x + 24, y + headerH / 2), adm.Kind, admPalette.TitleForeground));

        var titleLayout = MarkdownTextLayoutBuilder.BuildPlainText(
            titleText,
            palette.BodyFont,
            13.5,
            20,
            admPalette.TitleForeground,
            FontWeight.SemiBold,
            Math.Max(40, width - bodyLeft - 36));
        ctx.Paint.Add(new TextPaint(new Point(x + bodyLeft, y + (headerH - titleLayout.Height) / 2), titleLayout));

        if (adm.IsCollapsible)
        {
            ctx.Paint.Add(new ChevronPaint(new Point(x + width - 20, y + headerH / 2), expanded, admPalette.TitleForeground));
            ctx.Hotspots.Add(new HotspotRegion(new Rect(x, y, width, headerH), HotspotKind.AdmonitionToggle, adm.BlockId, string.Empty));
        }

        double curY = y + headerH;
        if (expanded && !adm.Children.IsEmpty)
        {
            double innerW = Math.Max(40, width - bodyLeft - padRight);
            for (int i = 0; i < adm.Children.Length; i++)
            {
                if (i > 0)
                    curY += 8;
                curY += LayoutBlock(adm.Children[i], x + bodyLeft, curY, innerW, 0, in ctx);
            }
            curY += padBottom;
        }

        double totalH = Math.Max(headerH, curY - y);
        ctx.Paint.Insert(bgIndex, new RoundedRectPaint(new Rect(x, y, width, totalH), palette.CornerRadius, admPalette.Background));
        ctx.Paint.Insert(bgIndex + 1, new RoundedRectPaint(new Rect(x, y, 3.5, totalH), 2, admPalette.Accent));
        return totalH;
    }

    private double LayoutTabGroup(MdTabGroupBlock group, double x, double y, double width, in MarkdownLayoutContext ctx)
    {
        if (group.Tabs.IsEmpty)
            return 0;

        var palette = ctx.Palette;
        const double tabBarH = 38;
        int activeIdx = ctx.State.GetSelectedTabIndex(group);

        double tabX = x;
        for (int i = 0; i < group.Tabs.Length; i++)
        {
            bool isActive = i == activeIdx;
            var tabLayout = MarkdownTextLayoutBuilder.BuildPlainText(
                group.Tabs[i].Title,
                palette.BodyFont,
                13.5,
                20,
                isActive ? palette.HeadingForeground : palette.SecondaryForeground,
                isActive ? FontWeight.SemiBold : FontWeight.Medium);

            double tabW = tabLayout.WidthIncludingTrailingWhitespace + 26;
            var tabRect = new Rect(tabX, y, tabW, tabBarH);
            ctx.Paint.Add(new TextPaint(new Point(tabX + 13, y + (tabBarH - tabLayout.Height) / 2 - 1), tabLayout));

            if (isActive)
                ctx.Paint.Add(new RoundedRectPaint(new Rect(tabX + 6, y + tabBarH - 2.5, tabW - 12, 2.5), 1.25, palette.TabActiveIndicator));

            ctx.Hotspots.Add(new HotspotRegion(tabRect, HotspotKind.TabSelect, group.BlockId, group.Tabs[i].Title, i));
            tabX += tabW + 4;
        }

        ctx.Paint.Add(new LinePaint(new Point(x, y + tabBarH), new Point(x + width, y + tabBarH), palette.DividerBrush, 1.0));

        double curY = y + tabBarH + 14;
        var activeTab = group.Tabs[activeIdx];
        for (int i = 0; i < activeTab.Children.Length; i++)
        {
            if (i > 0)
                curY += 10;
            curY += LayoutBlock(activeTab.Children[i], x, curY, width, 0, in ctx);
        }

        return curY - y;
    }

    private static double LayoutTable(MdTableBlock table, double x, double y, double width, in MarkdownLayoutContext ctx)
    {
        int colCount = table.Alignments.Length;
        if (colCount == 0 || table.Rows.IsEmpty)
            return 0;

        var palette = ctx.Palette;
        const double cellPadX = 16;
        const double cellPadY = 10;

        double[] colWidths = SolveTableColumnWidths(table, width, cellPadX, palette, ctx.IconProvider, ctx.ImageCache, ctx.ResourceResolver, ctx.OnAsyncMediaUpdated, ctx.CancellationToken);
        double tableW = 0;
        for (int c = 0; c < colCount; c++)
            tableW += colWidths[c];

        bool hasHScroll = tableW > width + 1;
        double scrollBarBand = hasHScroll ? 14 : 0;

        int bgIndex = ctx.Paint.Count;
        double curY = y;

        var measuredRows = new (MdTableRow Row, TextLayout[] Layouts, double RowH)[table.Rows.Length];
        for (int r = 0; r < table.Rows.Length; r++)
        {
            var row = table.Rows[r];
            var cellLayouts = new TextLayout[colCount];
            double rowH = 0;

            for (int c = 0; c < colCount; c++)
            {
                var cell = c < row.Cells.Length ? row.Cells[c].Content : MdRichText.Empty;
                var align = table.Alignments[c] switch
                {
                    MdTableAlignment.Center => TextAlignment.Center,
                    MdTableAlignment.Right => TextAlignment.Right,
                    _ => TextAlignment.Left,
                };

                var tl = MarkdownTextLayoutBuilder.BuildRichText(
                    cell,
                    in ctx,
                    Math.Max(32, colWidths[c] - cellPadX * 2),
                    row.IsHeader ? 12.5 : 13.8,
                    row.IsHeader ? 18.0 : 21.5,
                    row.IsHeader ? FontWeight.SemiBold : FontWeight.Normal,
                    row.IsHeader ? palette.SecondaryForeground : palette.Foreground,
                    alignment: align);

                cellLayouts[c] = tl;
                rowH = Math.Max(rowH, tl.Height + cellPadY * 2);
            }

            measuredRows[r] = (row, cellLayouts, rowH);
            curY += rowH;
        }

        double totalH = curY - y + scrollBarBand;
        double frameW = Math.Min(width, tableW);
        var clipRect = hasHScroll ? new Rect(x + 1, y + 1, Math.Max(0, frameW - 2), Math.Max(0, totalH - 2)) : (Rect?)null;

        double rowY = y;
        for (int r = 0; r < measuredRows.Length; r++)
        {
            var (row, cellLayouts, rowH) = measuredRows[r];

            if (row.IsHeader)
                ctx.Paint.Add(new RoundedRectPaint(new Rect(x + 1, rowY + 1, Math.Max(0, tableW - 2), rowH - 1), new CornerRadius(palette.CornerRadius - 1, palette.CornerRadius - 1, 0, 0), palette.TableHeaderBackground, ClipRect: clipRect, IsHorizontallyScrollable: hasHScroll));

            if (r > 0)
                ctx.Paint.Add(new LinePaint(new Point(x + 1, rowY), new Point(x + tableW - 1, rowY), palette.TableBorder, 1.0, clipRect, hasHScroll));

            double colX = x;
            for (int c = 0; c < colCount; c++)
            {
                var origin = new Point(colX + cellPadX, rowY + (rowH - cellLayouts[c].Height) / 2);
                var cellContent = c < row.Cells.Length ? row.Cells[c].Content : MdRichText.Empty;
                ctx.Paint.Add(new TextPaint(origin, cellLayouts[c], cellContent, clipRect, IsHorizontallyScrollable: hasHScroll));
                ctx.Regions.Add(new TextRegion(origin, new Rect(origin, new Size(colWidths[c] - cellPadX * 2, cellLayouts[c].Height)), cellLayouts[c], cellContent.PlainText, cellContent, IsHorizontallyScrollable: hasHScroll));
                colX += colWidths[c];
            }

            rowY += rowH;
        }

        if (hasHScroll)
        {
            double trackX = x + 10;
            double trackY = y + totalH - 10;
            double trackW = Math.Max(20, frameW - 20);
            ctx.HScrolls.Add(new HorizontalScrollRegion(
                table.BlockId,
                new Rect(x, y, frameW, totalH),
                new Rect(trackX, trackY, trackW, 5),
                new Rect(trackX, trackY - 4, trackW, 13),
                tableW));
        }

        ctx.Paint.Insert(bgIndex, new RoundedRectPaint(new Rect(x, y, frameW, totalH), palette.CornerRadius, null, palette.TableBorder, 1.0));
        return totalH;
    }

    internal static double[] SolveTableColumnWidths(
        MdTableBlock table,
        double availableWidth,
        double cellPadX,
        MarkdownPalette palette,
        IMarkdownIconProvider? iconProvider,
        MarkdownImageCache? imageCache = null,
        IMarkdownResourceResolver? resourceResolver = null,
        Action? onAsyncMediaUpdated = null,
        CancellationToken ct = default)
    {
        int colCount = table.Alignments.Length;
        var minW = new double[colCount];
        var maxW = new double[colCount];

        for (int c = 0; c < colCount; c++)
        {
            minW[c] = 68;
            maxW[c] = 68;
        }

        for (int r = 0; r < table.Rows.Length; r++)
        {
            var row = table.Rows[r];
            double fontSize = row.IsHeader ? 12.5 : 13.8;
            double lineHeight = row.IsHeader ? 18.0 : 21.5;
            FontWeight weight = row.IsHeader ? FontWeight.SemiBold : FontWeight.Normal;

            for (int c = 0; c < Math.Min(colCount, row.Cells.Length); c++)
            {
                var cell = row.Cells[c].Content;
                if (cell.IsEmpty)
                    continue;

                using var singleLine = MarkdownTextLayoutBuilder.BuildRichText(
                    cell,
                    palette,
                    double.PositiveInfinity,
                    iconProvider,
                    imageCache,
                    resourceResolver,
                    onAsyncMediaUpdated,
                    ct,
                    fontSize,
                    lineHeight,
                    weight,
                    wrapping: TextWrapping.NoWrap);

                double cellMax = singleLine.WidthIncludingTrailingWhitespace + cellPadX * 2 + 2;
                if (cellMax > maxW[c])
                    maxW[c] = cellMax;

                double tokenMin = EstimateMinCellWidth(cell, fontSize, palette) + cellPadX * 2 + 2;
                double clampedMin = Math.Min(cellMax, Math.Max(68, tokenMin));
                if (clampedMin > minW[c])
                    minW[c] = clampedMin;
            }
        }

        double sumMin = 0;
        double sumMax = 0;
        for (int c = 0; c < colCount; c++)
        {
            sumMin += minW[c];
            sumMax += maxW[c];
        }

        var result = new double[colCount];

        if (sumMax <= availableWidth)
        {
            double extra = availableWidth - sumMax;
            for (int c = 0; c < colCount; c++)
                result[c] = maxW[c] + extra * (maxW[c] / Math.Max(1, sumMax));
            return result;
        }

        if (sumMin <= availableWidth)
        {
            double remaining = availableWidth - sumMin;
            double totalFlex = Math.Max(1, sumMax - sumMin);
            for (int c = 0; c < colCount; c++)
                result[c] = minW[c] + remaining * ((maxW[c] - minW[c]) / totalFlex);
            return result;
        }

        for (int c = 0; c < colCount; c++)
            result[c] = minW[c];
        return result;
    }

    private static double EstimateMinCellWidth(MdRichText cell, double fontSize, MarkdownPalette palette)
    {
        double longest = 0;
        foreach (var atom in cell.Atoms)
        {
            string? atomText = atom switch
            {
                MdCodeAtom code => code.Code,
                MdKeycapAtom keycap => keycap.KeyLabel,
                _ => null,
            };

            if (atomText is not null)
            {
                using var tl = MarkdownTextLayoutBuilder.BuildPlainText(atomText, palette.MonoFont, Math.Max(11, fontSize - 1.5), 18, Brushes.Transparent);
                longest = Math.Max(longest, tl.WidthIncludingTrailingWhitespace + 16);
            }
        }

        if (longest > 0)
            return Math.Min(longest, 320);

        string text = cell.PlainText;
        int bestWord = 0;
        int curWord = 0;
        foreach (char ch in text)
        {
            if (char.IsWhiteSpace(ch))
                curWord = 0;
            else
            {
                curWord++;
                if (curWord > bestWord)
                    bestWord = curWord;
            }
        }
        return Math.Min(220, Math.Max(48, bestWord * fontSize * 0.58));
    }

    private double LayoutDefinitionList(MdDefinitionListBlock defList, double x, double y, double width, in MarkdownLayoutContext ctx)
    {
        var palette = ctx.Palette;
        double curY = y;
        for (int i = 0; i < defList.Items.Length; i++)
        {
            if (i > 0)
                curY += 14;

            var item = defList.Items[i];
            foreach (var term in item.Terms)
            {
                var tl = MarkdownTextLayoutBuilder.BuildRichText(term, in ctx, width, baseWeight: FontWeight.SemiBold, baseForeground: palette.HeadingForeground);
                var origin = new Point(x, curY);
                ctx.Paint.Add(new TextPaint(origin, tl, term));
                ctx.Regions.Add(new TextRegion(origin, new Rect(origin, new Size(width, tl.Height)), tl, term.PlainText, term));
                curY += tl.Height + 4;
            }

            double defStartY = curY;
            for (int d = 0; d < item.Definitions.Length; d++)
            {
                if (d > 0)
                    curY += 6;
                curY += LayoutBlock(item.Definitions[d], x + 16, curY, Math.Max(40, width - 16), 0, in ctx);
            }

            if (curY > defStartY)
                ctx.Paint.Add(new RoundedRectPaint(new Rect(x + 2, defStartY + 2, 2.0, curY - defStartY - 4), 1, palette.DividerBrush));
        }

        return curY - y;
    }

    private static double LayoutToc(MdTocBlock toc, double x, double y, double width, in MarkdownLayoutContext ctx)
    {
        if (toc.Entries.IsEmpty)
            return 0;

        var palette = ctx.Palette;
        int minLevel = toc.Entries.Min(e => e.Level);
        int bgIndex = ctx.Paint.Count;
        double curY = y + 14;

        var labelTl = MarkdownTextLayoutBuilder.BuildPlainText(
            ctx.Labels.TocTitle.ToUpperInvariant(),
            palette.BodyFont,
            11.0,
            15,
            palette.MutedForeground,
            FontWeight.SemiBold);
        ctx.Paint.Add(new TextPaint(new Point(x + 18, curY), labelTl));
        curY += labelTl.Height + 8;

        foreach (var entry in toc.Entries)
        {
            double indent = (entry.Level - minLevel) * 16;
            var tl = MarkdownTextLayoutBuilder.BuildPlainText(
                entry.Title,
                palette.BodyFont,
                13.5,
                21,
                palette.SecondaryForeground,
                maxWidth: Math.Max(40, width - 32 - indent),
                wrapping: TextWrapping.Wrap);

            var origin = new Point(x + 18 + indent, curY);
            ctx.Paint.Add(new TextPaint(origin, tl));
            ctx.Hotspots.Add(new HotspotRegion(
                new Rect(origin, new Size(tl.WidthIncludingTrailingWhitespace, tl.Height)),
                HotspotKind.TocJump,
                toc.BlockId,
                entry.AnchorId));
            curY += tl.Height + 4;
        }

        double totalH = curY - y + 10;
        ctx.Paint.Insert(bgIndex, new RoundedRectPaint(new Rect(x, y, width, totalH), palette.CornerRadius, palette.SurfaceBrush));
        ctx.Paint.Insert(bgIndex + 1, new RoundedRectPaint(new Rect(x, y, 2.5, totalH), 1.5, palette.StrongBorderBrush));
        return totalH;
    }

    private double LayoutFootnotes(MdFootnoteSectionBlock fn, double x, double y, double width, in MarkdownLayoutContext ctx)
    {
        var palette = ctx.Palette;
        ctx.Paint.Add(new LinePaint(new Point(x, y + 6), new Point(x + width, y + 6), palette.DividerBrush, 1.0));
        double curY = y + 20;
        const double returnColW = 24.0;

        foreach (var item in fn.Items)
        {
            ctx.SubAnchors[$"fn:{item.Index}"] = curY;

            var numLayout = MarkdownTextLayoutBuilder.BuildPlainText(
                $"[{item.Index}]",
                palette.MonoFont,
                12.0,
                20,
                palette.LinkForeground,
                FontWeight.SemiBold);
            ctx.Paint.Add(new TextPaint(new Point(x, curY + 1), numLayout));

            double itemStart = curY;
            double bodyW = Math.Max(40, width - 32 - returnColW);
            for (int c = 0; c < item.Children.Length; c++)
            {
                if (c > 0)
                    curY += 4;
                curY += LayoutBlock(item.Children[c], x + 32, curY, bodyW, 0, in ctx);
            }

            var returnLayout = MarkdownTextLayoutBuilder.BuildPlainText(
                "↩",
                palette.BodyFont,
                12.5,
                20,
                palette.LinkForeground,
                FontWeight.Medium);
            double retX = x + width - returnLayout.WidthIncludingTrailingWhitespace - 4;
            var retOrigin = new Point(retX, itemStart + 1);
            ctx.Paint.Add(new TextPaint(retOrigin, returnLayout));
            ctx.Hotspots.Add(new HotspotRegion(
                new Rect(retX - 4, itemStart, returnLayout.WidthIncludingTrailingWhitespace + 8, 22),
                HotspotKind.FootnoteReturn,
                fn.BlockId,
                ctx.Labels.FootnoteBackTooltip,
                item.Index));

            curY = Math.Max(curY, itemStart + palette.LineHeight) + 6;
        }

        return curY - y;
    }

    private static double LayoutImage(MdImageBlock img, double x, double y, double width, in MarkdownLayoutContext ctx)
    {
        var palette = ctx.Palette;
        if (img.ThemeFilter == MdImageThemeFilter.LightOnly && palette.IsDark)
            return 0;
        if (img.ThemeFilter == MdImageThemeFilter.DarkOnly && !palette.IsDark)
            return 0;

        var entry = ctx.ImageCache.GetOrRequest(img.Url, palette.IsDark, ctx.ResourceResolver, ctx.OnAsyncMediaUpdated, ctx.CancellationToken);

        const double framePad = 14;
        double maxInnerW = Math.Max(60, width - framePad * 2);
        double drawW;
        double drawH;
        if (entry.State == ImageLoadState.Loaded && entry.PixelSize.Width > 0 && entry.PixelSize.Height > 0)
        {
            double naturalW = entry.PixelSize.Width / 2.0;
            double naturalH = entry.PixelSize.Height / 2.0;
            double scale = Math.Min(1.0, maxInnerW / naturalW);
            drawW = naturalW * scale;
            drawH = Math.Min(520, naturalH * scale);
            if (drawH < naturalH * scale)
                drawW = naturalW * (drawH / naturalH);
        }
        else if (entry.State == ImageLoadState.Loading)
        {
            drawW = Math.Min(maxInnerW, 380);
            drawH = 120;
        }
        else
        {
            drawW = Math.Min(maxInnerW, 380);
            drawH = 52;
        }

        double frameW = drawW + framePad * 2;
        double frameH = drawH + framePad * 2;
        double frameX = x + Math.Max(0, (width - frameW) / 2);

        var imageRect = new Rect(frameX + framePad, y + framePad, drawW, drawH);
        ctx.Paint.Add(new RoundedRectPaint(new Rect(frameX, y, frameW, frameH), 10, palette.SurfaceBrush, palette.DividerBrush, 1.0));
        ctx.Paint.Add(new ImagePaint(imageRect, entry, string.IsNullOrWhiteSpace(img.Alt) ? ctx.Labels.ImageFailed : img.Alt, 6));

        if (entry.State == ImageLoadState.Loaded && entry.Bitmap is not null)
        {
            ctx.Hotspots.Add(new HotspotRegion(
                imageRect,
                HotspotKind.ImagePreview,
                img.BlockId,
                img.Url));
        }

        double totalH = frameH;
        if (!string.IsNullOrWhiteSpace(img.Caption))
        {
            var capLayout = MarkdownTextLayoutBuilder.BuildPlainText(
                img.Caption,
                palette.BodyFont,
                12.5,
                18,
                palette.MutedForeground,
                FontWeight.Normal,
                width,
                TextWrapping.Wrap);
            double capX = x + Math.Max(0, (width - capLayout.WidthIncludingTrailingWhitespace) / 2);
            var capOrigin = new Point(capX, y + totalH + 8);
            ctx.Paint.Add(new TextPaint(capOrigin, capLayout));
            ctx.Regions.Add(new TextRegion(capOrigin, new Rect(capOrigin, new Size(capLayout.WidthIncludingTrailingWhitespace, capLayout.Height)), capLayout, img.Caption, null));
            totalH += 8 + capLayout.Height;
        }

        return totalH;
    }

    private static double LayoutThematicBreak(double x, double y, double width, in MarkdownLayoutContext ctx)
    {
        ctx.Paint.Add(new LinePaint(new Point(x, y + 10), new Point(x + width, y + 10), ctx.Palette.DividerBrush, 1.0));
        return 20;
    }

    private double LayoutCardGrid(MdCardGridBlock grid, double x, double y, double width, in MarkdownLayoutContext ctx)
    {
        if (grid.Cards.IsEmpty)
            return 0;

        var palette = ctx.Palette;
        int cardCount = grid.Cards.Length;
        int cols;
        if (grid.FixedColumns is { } fixedCols)
        {
            cols = width < 360 ? 1 : Math.Clamp(fixedCols, 1, cardCount);
        }
        else
        {
            cols = width >= 680 && cardCount >= 3 ? 3
                : width >= 420 && cardCount >= 2 ? 2
                : 1;
        }

        const double gap = 12.0;
        const double padX = 14.0;
        const double padY = 12.0;
        const double iconSize = 18.0;
        double cardW = Math.Max(120, (width - gap * (cols - 1)) / cols);
        double innerW = Math.Max(60, cardW - padX * 2);

        double curY = y;
        for (int rowStart = 0; rowStart < cardCount; rowStart += cols)
        {
            int rowCount = Math.Min(cols, cardCount - rowStart);
            var rowSnapshots = new List<(
                int CardIndex,
                double CardX,
                double ContentHeight,
                MdCardItem Card,
                List<PaintItem> Paint,
                List<TextRegion> Regions,
                List<HotspotRegion> Hotspots,
                List<HorizontalScrollRegion> HScrolls)>(rowCount);

            double rowHeight = 0;

            for (int col = 0; col < rowCount; col++)
            {
                int cardIndex = rowStart + col;
                var card = grid.Cards[cardIndex];
                double cardX = x + col * (cardW + gap);

                var cPaint = new List<PaintItem>();
                var cRegions = new List<TextRegion>();
                var cHotspots = new List<HotspotRegion>();
                var cHScrolls = new List<HorizontalScrollRegion>();
                var cardCtx = ctx.WithBuffers(cPaint, cRegions, cHotspots, cHScrolls);

                double headerX = cardX + padX;
                double headerY = curY + padY;
                double titleX = headerX;
                double arrowReserve = !string.IsNullOrEmpty(card.Href) ? 18.0 : 0.0;

                if (!string.IsNullOrEmpty(card.IconName) && ctx.IconProvider?.ResolveIcon(card.IconName, palette.IsDark) is { } iconImg)
                {
                    cPaint.Add(new IconImagePaint(new Rect(headerX, headerY + 2.0, iconSize, iconSize), iconImg));
                    titleX += iconSize + 8.0;
                }

                double titleMaxW = Math.Max(40, cardX + cardW - padX - arrowReserve - titleX);
                var titleLayout = MarkdownTextLayoutBuilder.BuildPlainText(
                    card.Title,
                    palette.BodyFont,
                    palette.BaseFontSize,
                    22.0,
                    palette.HeadingForeground,
                    FontWeight.SemiBold,
                    titleMaxW,
                    TextWrapping.Wrap);

                var titleOrigin = new Point(titleX, headerY);
                cPaint.Add(new TextPaint(titleOrigin, titleLayout));
                cRegions.Add(new TextRegion(
                    titleOrigin,
                    new Rect(titleOrigin, new Size(titleLayout.WidthIncludingTrailingWhitespace, titleLayout.Height)),
                    titleLayout,
                    card.Title,
                    null));

                if (!string.IsNullOrEmpty(card.Href))
                {
                    string arrow = card.LinkKind == MdLinkKind.External ? "↗" : "→";
                    var arrowLayout = MarkdownTextLayoutBuilder.BuildPlainText(
                        arrow,
                        palette.BodyFont,
                        13.5,
                        20.0,
                        palette.MutedForeground,
                        FontWeight.Medium);
                    var arrowOrigin = new Point(cardX + cardW - padX - arrowLayout.WidthIncludingTrailingWhitespace, headerY + 1.0);
                    cPaint.Add(new TextPaint(arrowOrigin, arrowLayout));
                }

                double bodyY = headerY + Math.Max(iconSize + 2.0, titleLayout.Height);
                if (!card.Children.IsEmpty)
                {
                    bodyY += 6.0;
                    for (int bi = 0; bi < card.Children.Length; bi++)
                    {
                        if (bi > 0)
                            bodyY += 8.0;
                        bodyY += LayoutBlock(card.Children[bi], cardX + padX, bodyY, innerW, 0, in cardCtx);
                    }
                }

                double cardH = (bodyY - curY) + padY;
                if (cardH > rowHeight)
                    rowHeight = cardH;

                rowSnapshots.Add((cardIndex, cardX, cardH, card, cPaint, cRegions, cHotspots, cHScrolls));
            }

            foreach (var snap in rowSnapshots)
            {
                var cardRect = new Rect(snap.CardX, curY, cardW, rowHeight);
                IBrush border = !string.IsNullOrEmpty(snap.Card.Href) ? palette.StrongBorderBrush : palette.DividerBrush;
                ctx.Paint.Add(new RoundedRectPaint(cardRect, palette.CornerRadius, palette.SurfaceBrush, border, 1.0));
                ctx.Paint.AddRange(snap.Paint);
                ctx.Regions.AddRange(snap.Regions);
                ctx.Hotspots.AddRange(snap.Hotspots);
                ctx.HScrolls.AddRange(snap.HScrolls);

                if (!string.IsNullOrEmpty(snap.Card.Href))
                {
                    ctx.Hotspots.Add(new HotspotRegion(
                        cardRect,
                        HotspotKind.CardNavigate,
                        grid.BlockId,
                        snap.Card.Href,
                        snap.CardIndex));
                }
            }

            curY += rowHeight + (rowStart + cols < cardCount ? gap : 0);
        }

        return curY - y;
    }

    private static double LayoutMathBlock(MdMathBlock math, double x, double y, double width, in MarkdownLayoutContext ctx)
    {
        var palette = ctx.Palette;
        const double padX = 16.0;
        const double padY = 12.0;
        double mathFontSize = palette.BaseFontSize * 1.15;
        var entry = MarkdownMathCache.GetOrCreate(math.LaTeX, mathFontSize, isDisplay: true);

        if (!entry.IsSuccess)
        {
            string fallbackText = string.IsNullOrEmpty(entry.ErrorMessage)
                ? math.LaTeX
                : $"{math.LaTeX}\n({entry.ErrorMessage})";
            var errLayout = MarkdownTextLayoutBuilder.BuildPlainText(
                fallbackText,
                palette.MonoFont,
                Math.Max(11.5, palette.BaseFontSize - 1.5),
                20.0,
                palette.CautionPalette.TitleForeground,
                FontWeight.Normal,
                Math.Max(40, width - padX * 2),
                TextWrapping.Wrap);

            double errH = errLayout.Height + padY * 2;
            ctx.Paint.Add(new RoundedRectPaint(
                new Rect(x, y, width, errH),
                palette.CornerRadius,
                palette.CautionPalette.Background,
                palette.CautionPalette.Accent,
                1.0));
            var errOrigin = new Point(x + padX, y + padY);
            ctx.Paint.Add(new TextPaint(errOrigin, errLayout));
            ctx.Regions.Add(new TextRegion(
                errOrigin,
                new Rect(errOrigin, new Size(errLayout.WidthIncludingTrailingWhitespace, errLayout.Height)),
                errLayout,
                math.LaTeX,
                null,
                IsCode: true));
            return errH;
        }

        double contentW = entry.Width;
        double contentH = Math.Max(palette.LineHeight, entry.Height);
        double viewportW = Math.Max(40, width - padX * 2);
        bool needsScroll = contentW > viewportW + 1.0;
        double scrollBarReserve = needsScroll ? 12.0 : 0.0;
        double totalH = contentH + padY * 2 + scrollBarReserve;

        var boxRect = new Rect(x, y, width, totalH);
        ctx.Paint.Add(new RoundedRectPaint(boxRect, palette.CornerRadius, palette.SurfaceBrush, palette.DividerBrush, 1.0));

        if (needsScroll)
        {
            var clipRect = new Rect(x + padX, y + padY, viewportW, contentH);
            ctx.Paint.Add(new MathPaint(
                new Point(x + padX, y + padY),
                entry,
                palette.Foreground,
                ClipRect: clipRect,
                IsHorizontallyScrollable: true));

            var trackVisual = new Rect(x + padX, y + totalH - 8.0, viewportW, 4.0);
            var trackHit = new Rect(x + padX, y + totalH - 12.0, viewportW, 12.0);
            ctx.HScrolls.Add(new HorizontalScrollRegion(math.BlockId, clipRect, trackVisual, trackHit, contentW));
        }
        else
        {
            double centeredX = x + Math.Max(padX, (width - contentW) / 2.0);
            ctx.Paint.Add(new MathPaint(
                new Point(centeredX, y + padY),
                entry,
                palette.Foreground));
        }

        return totalH;
    }

    private static double MeasureSingleLineWidth(string line, FontFamily font, double fontSize)
    {
        using var tl = MarkdownTextLayoutBuilder.BuildPlainText(line, font, fontSize, fontSize * 1.4, Brushes.Transparent);
        return tl.WidthIncludingTrailingWhitespace;
    }
}
