using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.Immutable;

using Noqaro.Controls.Markdown.Layout;

namespace Noqaro.Controls.Markdown.Rendering;

internal static class MarkdownBlockRenderer
{
    public static void DrawBlock(
        DrawingContext context,
        BlockVisualLayout layout,
        double blockY,
        int blockIndex,
        MarkdownPalette palette,
        double horizontalScrollX,
        DocumentSelection? selection,
        IReadOnlyList<FindMatch> findMatches,
        int activeFindIndex,
        (int BlockIndex, int RegionIndex, int LinkIndex)? hoveredLink,
        int? hoveredHeadingBlockId,
        long animationElapsedMs,
        ref int nextAnimationDelayMs)
    {
        using var _ = context.PushTransform(Matrix.CreateTranslation(0, blockY));

        foreach (var item in layout.PaintItems)
        {
            switch (item)
            {
                case RoundedRectPaint rr:
                    DrawRoundedRect(context, rr, rr.IsHorizontallyScrollable ? horizontalScrollX : 0);
                    break;

                case LinePaint line:
                {
                    IDisposable? clip = line.ClipRect.HasValue ? context.PushClip(line.ClipRect.Value) : null;
                    IDisposable? scroll = line.IsHorizontallyScrollable && horizontalScrollX > 0
                        ? context.PushTransform(Matrix.CreateTranslation(-horizontalScrollX, 0))
                        : null;
                    try
                    {
                        context.DrawLine(new ImmutablePen(line.Brush.ToImmutable(), line.Thickness), line.Start, line.End);
                    }
                    finally
                    {
                        scroll?.Dispose();
                        clip?.Dispose();
                    }
                    break;
                }

                case CheckboxPaint cb:
                    DrawCheckbox(context, cb, palette);
                    break;

                case BulletPaint bp:
                    DrawBullet(context, bp);
                    break;

                case StepBadgePaint sb:
                    DrawStepBadge(context, sb, palette);
                    break;

                case AdmonitionIconPaint ai:
                    DrawAdmonitionIcon(context, ai);
                    break;

                case ChevronPaint ch:
                    DrawChevron(context, ch);
                    break;

                case AnnotationBadgePaint ab:
                {
                    IDisposable? clip = ab.ClipRect.HasValue ? context.PushClip(ab.ClipRect.Value) : null;
                    IDisposable? scroll = ab.IsHorizontallyScrollable && horizontalScrollX > 0
                        ? context.PushTransform(Matrix.CreateTranslation(-horizontalScrollX, 0))
                        : null;
                    try
                    {
                        DrawAnnotationBadge(context, ab, palette);
                    }
                    finally
                    {
                        scroll?.Dispose();
                        clip?.Dispose();
                    }
                    break;
                }

                case ImagePaint img:
                    DrawImage(context, img, palette, animationElapsedMs, ref nextAnimationDelayMs);
                    break;

                case IconImagePaint iconImg:
                    context.DrawImage(iconImg.Image, iconImg.Bounds);
                    break;

                case MathPaint mp:
                {
                    IDisposable? clip = mp.ClipRect.HasValue ? context.PushClip(mp.ClipRect.Value) : null;
                    IDisposable? scroll = mp.IsHorizontallyScrollable && horizontalScrollX > 0
                        ? context.PushTransform(Matrix.CreateTranslation(-horizontalScrollX, 0))
                        : null;
                    try
                    {
                        MarkdownMathCache.Draw(
                            context,
                            mp.Entry,
                            mp.Origin.X,
                            mp.Origin.Y + mp.Entry.Ascent,
                            mp.Origin.X + mp.Entry.Width + 16,
                            mp.Origin.Y + mp.Entry.Height + 16,
                            mp.Foreground);
                    }
                    finally
                    {
                        scroll?.Dispose();
                        clip?.Dispose();
                    }
                    break;
                }

                case TextPaint tp:
                    DrawTextPaint(context, tp, blockIndex, layout, palette, tp.IsHorizontallyScrollable ? horizontalScrollX : 0, selection, findMatches, activeFindIndex, hoveredLink);
                    break;
            }
        }

        foreach (var hsr in layout.HorizontalScrollRegions)
        {
            context.DrawRectangle(palette.DividerBrush, null, new RoundedRect(hsr.TrackVisualBounds, 2.5));
            context.DrawRectangle(palette.MutedForeground, null, new RoundedRect(hsr.ComputeThumbVisualBounds(horizontalScrollX), 2.5));
        }

        if (hoveredHeadingBlockId == layout.Block.BlockId)
        {
            foreach (var hs in layout.Hotspots)
            {
                if (hs.Kind == HotspotKind.HeadingAnchorCopy)
                {
                    using var hashTl = MarkdownTextLayoutBuilder.BuildPlainText(
                        "#",
                        palette.BodyFont,
                        15.0,
                        20.0,
                        palette.LinkForeground,
                        FontWeight.SemiBold);
                    hashTl.Draw(context, new Point(hs.Bounds.X + 4, hs.Bounds.Y));
                }
            }
        }
    }

    private static void DrawTextPaint(
        DrawingContext context,
        TextPaint tp,
        int blockIndex,
        BlockVisualLayout layout,
        MarkdownPalette palette,
        double scrollX,
        DocumentSelection? selection,
        IReadOnlyList<FindMatch> findMatches,
        int activeFindIndex,
        (int BlockIndex, int RegionIndex, int LinkIndex)? hoveredLink)
    {
        IDisposable? clipScope = tp.ClipRect.HasValue ? context.PushClip(tp.ClipRect.Value) : null;
        IDisposable? scrollScope = scrollX > 0 ? context.PushTransform(Matrix.CreateTranslation(-scrollX, 0)) : null;
        try
        {
            int regionIndex = FindRegionIndex(layout.TextRegions, tp.Origin, tp.Layout);

            if (regionIndex >= 0)
            {
                DrawFindHighlights(context, tp.Origin, tp.Layout, blockIndex, regionIndex, findMatches, activeFindIndex, palette);
                DrawSelectionHighlight(context, tp.Origin, tp.Layout, blockIndex, regionIndex, layout.TextRegions[regionIndex].PlainText.Length, selection, palette);
            }

            tp.Layout.Draw(context, tp.Origin);

            if (tp.RichText is { } rtAfter)
                DrawInlineDecorationsOverlay(context, tp.Origin, tp.Layout, rtAfter, blockIndex, regionIndex, palette, hoveredLink);
        }
        finally
        {
            scrollScope?.Dispose();
            clipScope?.Dispose();
        }
    }

    private static void DrawInlineDecorationsOverlay(
        DrawingContext context,
        Point origin,
        Avalonia.Media.TextFormatting.TextLayout tl,
        MdRichText rt,
        int blockIndex,
        int regionIndex,
        MarkdownPalette palette,
        (int BlockIndex, int RegionIndex, int LinkIndex)? hoveredLink)
    {
        if (!rt.StyleSpans.IsEmpty)
        {
            ImmutablePen? strikePen = null;
            ImmutablePen? linkStrikePen = null;
            foreach (var span in rt.StyleSpans)
            {
                if ((span.Style & MdInlineStyle.Strikethrough) == 0 || span.Length <= 0)
                    continue;

                bool isLink = (span.Style & MdInlineStyle.Link) != 0;
                ImmutablePen pen = isLink
                    ? (linkStrikePen ??= new ImmutablePen(palette.LinkForeground.ToImmutable(), 1.2))
                    : (strikePen ??= new ImmutablePen(palette.Foreground.ToImmutable(), 1.2));

                foreach (var r in tl.HitTestTextRange(span.Start, span.Length))
                {
                    if (r.Width <= 0.5)
                        continue;
                    double y = origin.Y + r.Y + r.Height * 0.54;
                    context.DrawLine(pen, new Point(origin.X + r.X, y), new Point(origin.X + r.Right, y));
                }
            }
        }

        if (!rt.Abbreviations.IsEmpty)
        {
            var dottedPen = new Pen(palette.AbbreviationUnderline, 1.1, new DashStyle([2.5, 2.0], 0));
            foreach (var abbr in rt.Abbreviations)
            {
                foreach (var r in tl.HitTestTextRange(abbr.Start, abbr.Length))
                {
                    double y = origin.Y + r.Bottom - 2.0;
                    context.DrawLine(dottedPen, new Point(origin.X + r.X, y), new Point(origin.X + r.Right, y));
                }
            }
        }

        if (hoveredLink is { } hl && hl.BlockIndex == blockIndex && hl.RegionIndex == regionIndex && (uint)hl.LinkIndex < (uint)rt.Links.Length)
        {
            var link = rt.Links[hl.LinkIndex];
            int underlineLen = link.Length;
            if (underlineLen > 1 &&
                link.Start + underlineLen - 1 < rt.PlainText.Length &&
                rt.PlainText[link.Start + underlineLen - 1] == '\uFFFC')
            {
                underlineLen--;
            }

            if (underlineLen > 0)
            {
                var linkPen = new ImmutablePen(palette.LinkForeground.ToImmutable(), 1.0);
                foreach (var r in tl.HitTestTextRange(link.Start, underlineLen))
                {
                    double y = origin.Y + r.Bottom - 2.5;
                    context.DrawLine(linkPen, new Point(origin.X + r.X, y), new Point(origin.X + r.Right, y));
                }
            }
        }
    }

    private static void DrawSelectionHighlight(
        DrawingContext context,
        Point origin,
        Avalonia.Media.TextFormatting.TextLayout tl,
        int blockIndex,
        int regionIndex,
        int textLength,
        DocumentSelection? selection,
        MarkdownPalette palette)
    {
        if (selection is not { IsEmpty: false } sel || textLength == 0)
            return;

        var (start, end) = sel.Normalized;
        var curMin = new DocumentTextPosition(blockIndex, regionIndex, 0);
        var curMax = new DocumentTextPosition(blockIndex, regionIndex, textLength);

        if (end.CompareTo(curMin) <= 0 || start.CompareTo(curMax) >= 0)
            return;

        int s = blockIndex == start.BlockIndex && regionIndex == start.RegionIndex
            ? Math.Clamp(start.CharIndex, 0, textLength)
            : 0;
        int e = blockIndex == end.BlockIndex && regionIndex == end.RegionIndex
            ? Math.Clamp(end.CharIndex, 0, textLength)
            : textLength;

        if (e <= s)
            return;

        foreach (var r in tl.HitTestTextRange(s, e - s))
            context.FillRectangle(palette.SelectionBrush, new Rect(origin.X + r.X, origin.Y + r.Y, r.Width, r.Height));
    }

    private static void DrawFindHighlights(
        DrawingContext context,
        Point origin,
        Avalonia.Media.TextFormatting.TextLayout tl,
        int blockIndex,
        int regionIndex,
        IReadOnlyList<FindMatch> matches,
        int activeIndex,
        MarkdownPalette palette)
    {
        for (int i = 0; i < matches.Count; i++)
        {
            var m = matches[i];
            if (m.BlockIndex != blockIndex || m.RegionIndex != regionIndex)
                continue;

            IBrush brush = i == activeIndex ? palette.FindActiveMatchBrush : palette.FindMatchBrush;
            foreach (var r in tl.HitTestTextRange(m.Start, m.Length))
                context.DrawRectangle(brush, null, new RoundedRect(new Rect(origin.X + r.X, origin.Y + r.Y + 2, r.Width, Math.Max(4, r.Height - 4)), 3));
        }
    }

    private static void DrawRoundedRect(DrawingContext context, RoundedRectPaint rr, double scrollX)
    {
        IDisposable? clip = rr.ClipRect.HasValue ? context.PushClip(rr.ClipRect.Value) : null;
        IDisposable? scroll = scrollX > 0 ? context.PushTransform(Matrix.CreateTranslation(-scrollX, 0)) : null;
        try
        {
            IPen? pen = rr.Stroke is not null
                ? new ImmutablePen(rr.Stroke.ToImmutable(), rr.StrokeThickness)
                : null;
            context.DrawRectangle(rr.Fill, pen, new RoundedRect(rr.Bounds, rr.Radius.TopLeft, rr.Radius.TopRight, rr.Radius.BottomRight, rr.Radius.BottomLeft));
        }
        finally
        {
            scroll?.Dispose();
            clip?.Dispose();
        }
    }

    private static void DrawBullet(DrawingContext context, BulletPaint bp)
    {
        if (bp.Depth == 0)
            context.DrawEllipse(bp.Brush, null, bp.Center, 2.7, 2.7);
        else if (bp.Depth == 1)
            context.DrawEllipse(null, new ImmutablePen(bp.Brush.ToImmutable(), 1.2), bp.Center, 2.7, 2.7);
        else
            context.DrawRectangle(bp.Brush, null, new RoundedRect(new Rect(bp.Center.X - 2.3, bp.Center.Y - 2.3, 4.6, 4.6), 1));
    }

    private static void DrawStepBadge(DrawingContext context, StepBadgePaint sb, MarkdownPalette palette)
    {
        var pen = new ImmutablePen(palette.DividerBrush.ToImmutable(), 1.0);
        context.DrawRectangle(palette.SurfaceBrush, pen, new RoundedRect(sb.Bounds, sb.Bounds.Width / 2));
        using var tl = MarkdownTextLayoutBuilder.BuildPlainText(
            sb.Text,
            palette.BodyFont,
            11.5,
            14,
            palette.SecondaryForeground,
            FontWeight.SemiBold);
        tl.Draw(context, new Point(
            sb.Bounds.X + (sb.Bounds.Width - tl.WidthIncludingTrailingWhitespace) / 2,
            sb.Bounds.Y + (sb.Bounds.Height - tl.Height) / 2));
    }

    private static void DrawAdmonitionIcon(DrawingContext context, AdmonitionIconPaint ai)
    {
        var stroke = new ImmutablePen(ai.Brush.ToImmutable(), 1.4, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
        double cx = ai.Center.X;
        double cy = ai.Center.Y;

        switch (ai.Kind)
        {
            case MdAdmonitionKind.Tip:
                context.DrawEllipse(null, stroke, new Point(cx, cy - 1.5), 4.5, 4.5);
                context.DrawLine(stroke, new Point(cx - 2.2, cy + 4.8), new Point(cx + 2.2, cy + 4.8));
                context.DrawLine(stroke, new Point(cx - 1.5, cy + 6.8), new Point(cx + 1.5, cy + 6.8));
                break;

            case MdAdmonitionKind.Important:
                var diamond = new StreamGeometry();
                using (var gc = diamond.Open())
                {
                    gc.BeginFigure(new Point(cx, cy - 6.5), false);
                    gc.LineTo(new Point(cx + 6.0, cy));
                    gc.LineTo(new Point(cx, cy + 6.5));
                    gc.LineTo(new Point(cx - 6.0, cy));
                    gc.EndFigure(true);
                }
                context.DrawGeometry(null, stroke, diamond);
                context.DrawLine(stroke, new Point(cx, cy - 2.5), new Point(cx, cy + 0.8));
                context.DrawEllipse(ai.Brush, null, new Point(cx, cy + 3.0), 0.9, 0.9);
                break;

            case MdAdmonitionKind.Warning:
                var tri = new StreamGeometry();
                using (var gc = tri.Open())
                {
                    gc.BeginFigure(new Point(cx, cy - 6.0), false);
                    gc.LineTo(new Point(cx + 6.5, cy + 5.2));
                    gc.LineTo(new Point(cx - 6.5, cy + 5.2));
                    gc.EndFigure(true);
                }
                context.DrawGeometry(null, stroke, tri);
                context.DrawLine(stroke, new Point(cx, cy - 1.8), new Point(cx, cy + 1.5));
                context.DrawEllipse(ai.Brush, null, new Point(cx, cy + 3.5), 0.9, 0.9);
                break;

            case MdAdmonitionKind.Caution:
                context.DrawEllipse(null, stroke, new Point(cx, cy), 6.2, 6.2);
                context.DrawLine(stroke, new Point(cx, cy - 3.0), new Point(cx, cy + 0.8));
                context.DrawEllipse(ai.Brush, null, new Point(cx, cy + 3.2), 0.9, 0.9);
                break;

            default:
                context.DrawEllipse(null, stroke, new Point(cx, cy), 6.2, 6.2);
                context.DrawEllipse(ai.Brush, null, new Point(cx, cy - 3.0), 0.9, 0.9);
                context.DrawLine(stroke, new Point(cx, cy - 0.6), new Point(cx, cy + 3.4));
                break;
        }
    }

    private static void DrawCheckbox(DrawingContext context, CheckboxPaint cb, MarkdownPalette palette)
    {
        var rect = new RoundedRect(cb.Bounds, 4);
        if (cb.IsChecked)
        {
            context.DrawRectangle(palette.TipPalette.Accent, null, rect);
            var pen = new ImmutablePen(Brushes.White, 1.8, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
            context.DrawLine(pen, new Point(cb.Bounds.X + 3.5, cb.Bounds.Y + 7.6), new Point(cb.Bounds.X + 6.4, cb.Bounds.Y + 10.6));
            context.DrawLine(pen, new Point(cb.Bounds.X + 6.4, cb.Bounds.Y + 10.6), new Point(cb.Bounds.X + 11.4, cb.Bounds.Y + 4.4));
        }
        else
        {
            context.DrawRectangle(null, new ImmutablePen(palette.StrongBorderBrush.ToImmutable(), 1.3), rect);
        }
    }

    private static void DrawChevron(DrawingContext context, ChevronPaint ch)
    {
        var pen = new ImmutablePen(ch.Brush.ToImmutable(), 1.6, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
        double cx = ch.Center.X;
        double cy = ch.Center.Y;
        if (ch.IsExpanded)
        {
            context.DrawLine(pen, new Point(cx - 4, cy - 2), new Point(cx, cy + 2.5));
            context.DrawLine(pen, new Point(cx, cy + 2.5), new Point(cx + 4, cy - 2));
        }
        else
        {
            context.DrawLine(pen, new Point(cx - 2, cy - 4), new Point(cx + 2.5, cy));
            context.DrawLine(pen, new Point(cx + 2.5, cy), new Point(cx - 2, cy + 4));
        }
    }

    private static void DrawAnnotationBadge(DrawingContext context, AnnotationBadgePaint ab, MarkdownPalette palette)
    {
        IBrush bg = ab.IsActive ? palette.TipPalette.Accent : palette.AnnotationBadgeBackground;
        context.DrawEllipse(bg, null, ab.Center, ab.Radius, ab.Radius);
        using var tl = MarkdownTextLayoutBuilder.BuildPlainText(
            ab.Number.ToString(),
            palette.BodyFont,
            10.5,
            13,
            palette.AnnotationBadgeForeground,
            FontWeight.Bold);
        tl.Draw(context, new Point(ab.Center.X - tl.WidthIncludingTrailingWhitespace / 2, ab.Center.Y - tl.Height / 2));
    }

    private static void DrawImage(
        DrawingContext context,
        ImagePaint img,
        MarkdownPalette palette,
        long animationElapsedMs,
        ref int nextAnimationDelayMs)
    {
        var rounded = new RoundedRect(img.Bounds, img.Radius);
        if (img.Entry.State == ImageLoadState.Loaded)
        {
            Bitmap? bmp;
            if (img.Entry.Animated is { } anim)
            {
                bmp = anim.GetFrameAt(animationElapsedMs, out int delayMs);
                if (delayMs > 0 && delayMs < nextAnimationDelayMs)
                    nextAnimationDelayMs = delayMs;
            }
            else
            {
                bmp = img.Entry.Bitmap;
            }

            if (bmp is not null)
            {
                using var clip = context.PushClip(rounded);
                context.DrawImage(bmp, img.Bounds);
                return;
            }
        }

        context.DrawRectangle(palette.SurfaceHoverBrush, new ImmutablePen(palette.DividerBrush.ToImmutable(), 1.0), rounded);
        using var tl = MarkdownTextLayoutBuilder.BuildPlainText(
            img.Alt,
            palette.BodyFont,
            13.0,
            18,
            palette.MutedForeground,
            maxWidth: Math.Max(40, img.Bounds.Width - 24));
        tl.Draw(context, new Point(
            img.Bounds.X + (img.Bounds.Width - tl.WidthIncludingTrailingWhitespace) / 2,
            img.Bounds.Y + (img.Bounds.Height - tl.Height) / 2));
    }

    private static int FindRegionIndex(IReadOnlyList<TextRegion> regions, Point origin, Avalonia.Media.TextFormatting.TextLayout layout)
    {
        for (int i = 0; i < regions.Count; i++)
        {
            if (ReferenceEquals(regions[i].Layout, layout) && regions[i].Origin == origin)
                return i;
        }
        return -1;
    }
}
