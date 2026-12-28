using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Media.TextFormatting;

namespace Noqaro.Controls.Markdown.Layout;

internal sealed class InlineCodeTextRun : DrawableTextRun, IDisposable
{
    private const double PadX = 6.0;
    private const double PadY = 2.0;
    private const double MarginX = 1.5;

    private readonly TextLayout _inner;
    private readonly MarkdownPalette _palette;

    public InlineCodeTextRun(
        string code,
        int textSourceLength,
        TextRunProperties properties,
        MarkdownPalette palette,
        double fontSize,
        IBrush? foregroundOverride)
    {
        Length = textSourceLength;
        Properties = properties;
        _palette = palette;
        _inner = new TextLayout(
            code,
            new Typeface(palette.MonoFont, FontStyle.Normal, FontWeight.Normal),
            Math.Max(11.0, fontSize - 1.5),
            foregroundOverride ?? palette.InlineCodeForeground,
            TextAlignment.Left,
            TextWrapping.NoWrap);

        double h = _inner.Height + PadY * 2;
        Size = new Size(_inner.WidthIncludingTrailingWhitespace + PadX * 2 + MarginX * 2, h);
        Baseline = _inner.TextLines.Count > 0 ? _inner.TextLines[0].Baseline + PadY : h * 0.8;
    }

    public override int Length { get; }
    public override TextRunProperties Properties { get; }
    public override Size Size { get; }
    public override double Baseline { get; }

    public override void Draw(DrawingContext drawingContext, Point origin)
    {
        var rect = new Rect(origin.X + MarginX, origin.Y, Size.Width - MarginX * 2, Size.Height);
        var pen = new ImmutablePen(_palette.InlineCodeBorder.ToImmutable(), 1.0);
        drawingContext.DrawRectangle(_palette.InlineCodeBackground, pen, new RoundedRect(rect, 5));
        _inner.Draw(drawingContext, new Point(rect.X + PadX, rect.Y + PadY));
    }

    public void Dispose() => _inner.Dispose();
}

internal sealed class KeycapTextRun : DrawableTextRun, IDisposable
{
    private const double PadX = 6.5;
    private const double PadY = 2.5;
    private const double MarginX = 1.5;

    private readonly TextLayout _inner;
    private readonly MarkdownPalette _palette;

    public KeycapTextRun(
        string keyLabel,
        int textSourceLength,
        TextRunProperties properties,
        MarkdownPalette palette,
        double fontSize)
    {
        Length = textSourceLength;
        Properties = properties;
        _palette = palette;
        _inner = new TextLayout(
            keyLabel,
            new Typeface(palette.MonoFont, FontStyle.Normal, FontWeight.Medium),
            Math.Max(11.0, fontSize - 2.5),
            palette.KeycapForeground,
            TextAlignment.Left,
            TextWrapping.NoWrap);

        double h = _inner.Height + PadY * 2;
        Size = new Size(_inner.WidthIncludingTrailingWhitespace + PadX * 2 + MarginX * 2, h);
        Baseline = _inner.TextLines.Count > 0 ? _inner.TextLines[0].Baseline + PadY : h * 0.8;
    }

    public override int Length { get; }
    public override TextRunProperties Properties { get; }
    public override Size Size { get; }
    public override double Baseline { get; }

    public override void Draw(DrawingContext drawingContext, Point origin)
    {
        var rect = new Rect(origin.X + MarginX, origin.Y, Size.Width - MarginX * 2, Size.Height - 1);
        var borderPen = new ImmutablePen(_palette.KeycapBorder.ToImmutable(), 1.0);
        var bottomPen = new ImmutablePen(_palette.KeycapBottomBorder.ToImmutable(), 1.5);
        drawingContext.DrawRectangle(_palette.KeycapBackground, borderPen, new RoundedRect(rect, 5));
        drawingContext.DrawLine(bottomPen, new Point(rect.X + 2.5, rect.Bottom + 0.5), new Point(rect.Right - 2.5, rect.Bottom + 0.5));
        _inner.Draw(drawingContext, new Point(rect.X + PadX, rect.Y + PadY - 0.5));
    }

    public void Dispose() => _inner.Dispose();
}

internal sealed class KeySeparatorTextRun : DrawableTextRun, IDisposable
{
    private readonly TextLayout _inner;

    public KeySeparatorTextRun(int textSourceLength, TextRunProperties properties, MarkdownPalette palette)
    {
        Length = textSourceLength;
        Properties = properties;
        _inner = new TextLayout(
            "+",
            new Typeface(palette.BodyFont, FontStyle.Normal, FontWeight.Medium),
            11.0,
            palette.MutedForeground,
            TextAlignment.Left,
            TextWrapping.NoWrap);

        Size = new Size(_inner.WidthIncludingTrailingWhitespace + 6.0, _inner.Height);
        Baseline = _inner.TextLines.Count > 0 ? _inner.TextLines[0].Baseline : Size.Height * 0.8;
    }

    public override int Length { get; }
    public override TextRunProperties Properties { get; }
    public override Size Size { get; }
    public override double Baseline { get; }

    public override void Draw(DrawingContext drawingContext, Point origin)
    {
        _inner.Draw(drawingContext, new Point(origin.X + 3.0, origin.Y));
    }

    public void Dispose() => _inner.Dispose();
}

internal sealed class ExternalLinkGlyphTextRun : DrawableTextRun, IDisposable
{
    private readonly TextLayout _inner;

    public ExternalLinkGlyphTextRun(
        int textSourceLength,
        TextRunProperties properties,
        MarkdownPalette palette,
        double fontSize)
    {
        Length = textSourceLength;
        Properties = properties;
        double glyphSize = Math.Max(10.0, fontSize * 0.74);
        _inner = new TextLayout(
            "↗",
            new Typeface(palette.BodyFont, FontStyle.Normal, FontWeight.Medium),
            glyphSize,
            palette.LinkForeground,
            TextAlignment.Left,
            TextWrapping.NoWrap);

        Size = new Size(_inner.WidthIncludingTrailingWhitespace + 2.5, Math.Max(fontSize, _inner.Height));
        Baseline = fontSize * 0.86;
    }

    public override int Length { get; }
    public override TextRunProperties Properties { get; }
    public override Size Size { get; }
    public override double Baseline { get; }

    public override void Draw(DrawingContext drawingContext, Point origin)
    {
        _inner.Draw(drawingContext, new Point(origin.X + 1.5, origin.Y));
    }

    public void Dispose() => _inner.Dispose();
}

internal sealed class InlineIconTextRun : DrawableTextRun
{
    private readonly IImage? _image;
    private readonly double _iconSize;

    public InlineIconTextRun(
        IImage? image,
        int textSourceLength,
        TextRunProperties properties,
        double fontSize)
    {
        Length = textSourceLength;
        Properties = properties;
        _image = image;
        _iconSize = Math.Clamp(fontSize, 13.0, 18.0);
        Size = new Size(_iconSize + 4.0, _iconSize);
        Baseline = _iconSize * 0.82;
    }

    public override int Length { get; }
    public override TextRunProperties Properties { get; }
    public override Size Size { get; }
    public override double Baseline { get; }

    public override void Draw(DrawingContext drawingContext, Point origin)
    {
        if (_image is not null)
            drawingContext.DrawImage(_image, new Rect(origin.X + 2.0, origin.Y, _iconSize, _iconSize));
    }
}

internal sealed class InlineImageTextRun : DrawableTextRun, IDisposable
{
    private const double MarginX = 2.0;
    private readonly CachedImageEntry _entry;
    private readonly MarkdownPalette _palette;
    private readonly TextLayout? _altLayout;
    private readonly bool _isHiddenByTheme;
    private readonly double _drawWidth;
    private readonly double _drawHeight;

    public InlineImageTextRun(
        MdImageAtom atom,
        int textSourceLength,
        TextRunProperties properties,
        MarkdownPalette palette,
        MarkdownImageCache? imageCache,
        IMarkdownResourceResolver? resourceResolver,
        Action? onAsyncMediaUpdated,
        CancellationToken ct,
        double maxWidth,
        double fontSize)
    {
        Length = textSourceLength;
        Properties = properties;
        _palette = palette;

        _isHiddenByTheme =
            (atom.ThemeFilter == MdImageThemeFilter.LightOnly && palette.IsDark) ||
            (atom.ThemeFilter == MdImageThemeFilter.DarkOnly && !palette.IsDark);

        if (_isHiddenByTheme)
        {
            Size = new Size(0, 0);
            Baseline = 0;
            return;
        }

        _entry = imageCache is not null && onAsyncMediaUpdated is not null
            ? imageCache.GetOrRequest(atom.Url, palette.IsDark, resourceResolver, onAsyncMediaUpdated, ct)
            : new CachedImageEntry(ImageLoadState.Failed, null, default);

        double maxInlineH = Math.Max(fontSize * 1.65, 22.0);
        double maxInlineW = double.IsInfinity(maxWidth) ? 320.0 : Math.Max(24.0, maxWidth - MarginX * 2);

        if (_entry.State == ImageLoadState.Loaded && _entry.PixelSize.Width > 0 && _entry.PixelSize.Height > 0)
        {
            double naturalW = _entry.PixelSize.Width / 2.0;
            double naturalH = _entry.PixelSize.Height / 2.0;
            double scale = Math.Min(1.0, Math.Min(maxInlineH / naturalH, maxInlineW / naturalW));
            _drawWidth = Math.Max(12.0, naturalW * scale);
            _drawHeight = Math.Max(12.0, naturalH * scale);
            Size = new Size(_drawWidth + MarginX * 2, _drawHeight);
            Baseline = _drawHeight * 0.82;
        }
        else
        {
            string label = string.IsNullOrWhiteSpace(atom.Alt) ? "img" : atom.Alt;
            _altLayout = new TextLayout(
                label,
                new Typeface(palette.BodyFont, FontStyle.Normal, FontWeight.Medium),
                Math.Max(10.5, fontSize - 2.5),
                palette.MutedForeground,
                TextAlignment.Left,
                TextWrapping.NoWrap);
            _drawWidth = Math.Min(maxInlineW, _altLayout.WidthIncludingTrailingWhitespace + 12.0);
            _drawHeight = Math.Max(18.0, _altLayout.Height + 4.0);
            Size = new Size(_drawWidth + MarginX * 2, _drawHeight);
            Baseline = _altLayout.TextLines.Count > 0 ? _altLayout.TextLines[0].Baseline + 2.0 : _drawHeight * 0.8;
        }
    }

    public override int Length { get; }
    public override TextRunProperties Properties { get; }
    public override Size Size { get; }
    public override double Baseline { get; }

    public override void Draw(DrawingContext drawingContext, Point origin)
    {
        if (_isHiddenByTheme)
            return;

        var rect = new Rect(origin.X + MarginX, origin.Y, _drawWidth, _drawHeight);
        if (_entry.State == ImageLoadState.Loaded && _entry.Bitmap is { } bmp)
        {
            using var clip = drawingContext.PushClip(new RoundedRect(rect, 3));
            drawingContext.DrawImage(bmp, rect);
            return;
        }

        var pen = new ImmutablePen(_palette.DividerBrush.ToImmutable(), 1.0);
        drawingContext.DrawRectangle(_palette.SurfaceBrush, pen, new RoundedRect(rect, 4));
        if (_altLayout is not null)
        {
            double textX = rect.X + Math.Max(4.0, (rect.Width - _altLayout.WidthIncludingTrailingWhitespace) / 2.0);
            double textY = rect.Y + (rect.Height - _altLayout.Height) / 2.0;
            _altLayout.Draw(drawingContext, new Point(textX, textY));
        }
    }

    public void Dispose() => _altLayout?.Dispose();
}

internal sealed class InlineMathTextRun : DrawableTextRun, IDisposable
{
    private const double PadX = 2.0;
    private readonly CachedMathDisplay _entry;
    private readonly IBrush _foreground;
    private readonly TextLayout? _fallback;

    public InlineMathTextRun(
        string latex,
        int textSourceLength,
        TextRunProperties properties,
        MarkdownPalette palette,
        double fontSize)
    {
        Length = textSourceLength;
        Properties = properties;
        _foreground = properties.ForegroundBrush ?? palette.Foreground;
        _entry = MarkdownMathCache.GetOrCreate(latex, fontSize, isDisplay: false);

        if (_entry.IsSuccess)
        {
            double h = Math.Max(fontSize, _entry.Height + 2.0);
            Size = new Size(_entry.Width + PadX * 2, h);
            Baseline = _entry.Ascent + 1.0;
        }
        else
        {
            _fallback = new TextLayout(
                latex,
                new Typeface(palette.MonoFont, FontStyle.Normal, FontWeight.Normal),
                Math.Max(11.0, fontSize - 1.5),
                palette.CautionPalette.TitleForeground,
                TextAlignment.Left,
                TextWrapping.NoWrap);
            Size = new Size(_fallback.WidthIncludingTrailingWhitespace + PadX * 2, _fallback.Height);
            Baseline = _fallback.TextLines.Count > 0 ? _fallback.TextLines[0].Baseline : Size.Height * 0.8;
        }
    }

    public override int Length { get; }
    public override TextRunProperties Properties { get; }
    public override Size Size { get; }
    public override double Baseline { get; }

    public override void Draw(DrawingContext drawingContext, Point origin)
    {
        if (_entry.IsSuccess)
        {
            MarkdownMathCache.Draw(
                drawingContext,
                _entry,
                origin.X + PadX,
                origin.Y + Baseline,
                origin.X + Size.Width + 16,
                origin.Y + Size.Height + 16,
                _foreground);
        }
        else
        {
            _fallback?.Draw(drawingContext, new Point(origin.X + PadX, origin.Y));
        }
    }

    public void Dispose() => _fallback?.Dispose();
}

internal sealed class MarkdownTextSource : ITextSource
{
    private readonly List<(int Start, int Length, TextRun Run)> _runs;
    private readonly int _totalLength;

    public MarkdownTextSource(
        MdRichText richText,
        MarkdownPalette palette,
        IMarkdownIconProvider? iconProvider,
        MarkdownImageCache? imageCache,
        IMarkdownResourceResolver? resourceResolver,
        Action? onAsyncMediaUpdated,
        CancellationToken ct,
        double maxWidth,
        double fontSize,
        FontWeight baseWeight,
        IBrush baseForeground,
        TextRunProperties defaultProps)
    {
        _totalLength = richText.PlainText.Length;
        _runs = [];

        if (_totalLength == 0)
            return;

        var atomMap = new Dictionary<int, MdInlineAtom>(richText.Atoms.Length);
        foreach (var atom in richText.Atoms)
            atomMap[atom.Start] = atom;

        var boundaries = new SortedSet<int> { 0, _totalLength };
        foreach (var s in richText.StyleSpans)
        {
            if (s.Length > 0)
            {
                boundaries.Add(Math.Clamp(s.Start, 0, _totalLength));
                boundaries.Add(Math.Clamp(s.Start + s.Length, 0, _totalLength));
            }
        }
        foreach (var a in richText.Atoms)
        {
            if (a.Length > 0)
            {
                boundaries.Add(Math.Clamp(a.Start, 0, _totalLength));
                boundaries.Add(Math.Clamp(a.Start + a.Length, 0, _totalLength));
            }
        }

        int[] pts = [.. boundaries];
        int i = 0;
        while (i < pts.Length - 1)
        {
            int start = pts[i];
            int end = pts[i + 1];
            int len = end - start;
            if (len <= 0)
            {
                i++;
                continue;
            }

            if (atomMap.TryGetValue(start, out var atom) && atom.Length > 0)
            {
                int atomEnd = Math.Min(_totalLength, atom.Start + atom.Length);
                int atomLen = atomEnd - start;
                var atomProps = CreateRunProperties(atom.Style, palette, fontSize, baseWeight, baseForeground);
                TextRun run = CreateAtomRun(
                    atom,
                    atomLen,
                    atomProps,
                    palette,
                    iconProvider,
                    imageCache,
                    resourceResolver,
                    onAsyncMediaUpdated,
                    ct,
                    maxWidth,
                    fontSize);
                _runs.Add((start, atomLen, run));

                while (i < pts.Length - 1 && pts[i + 1] <= atomEnd)
                    i++;
                if (i < pts.Length - 1 && pts[i] < atomEnd)
                    pts[i] = atomEnd;
                continue;
            }

            MdInlineStyle style = ResolveStyleAt(richText.StyleSpans, start);
            TextRunProperties props = style == MdInlineStyle.None
                ? defaultProps
                : CreateRunProperties(style, palette, fontSize, baseWeight, baseForeground);

            CompositeFontRunSplitter.AppendRuns(_runs, richText.PlainText, start, len, props);
            i++;
        }
    }

    public TextRun? GetTextRun(int textSourceIndex)
    {
        if (textSourceIndex < 0 || textSourceIndex >= _totalLength)
            return new TextEndOfParagraph();

        int lo = 0;
        int hi = _runs.Count - 1;
        while (lo <= hi)
        {
            int mid = lo + ((hi - lo) >> 1);
            var (start, len, run) = _runs[mid];
            if (textSourceIndex < start)
            {
                hi = mid - 1;
            }
            else if (textSourceIndex >= start + len)
            {
                lo = mid + 1;
            }
            else
            {
                if (textSourceIndex == start)
                    return run;

                if (run is TextCharacters tc)
                {
                    int offset = textSourceIndex - start;
                    return new TextCharacters(tc.Text.Slice(offset), tc.Properties);
                }

                return run;
            }
        }

        return new TextEndOfParagraph();
    }

    private static TextRun CreateAtomRun(
        MdInlineAtom atom,
        int atomLen,
        TextRunProperties props,
        MarkdownPalette palette,
        IMarkdownIconProvider? iconProvider,
        MarkdownImageCache? imageCache,
        IMarkdownResourceResolver? resourceResolver,
        Action? onAsyncMediaUpdated,
        CancellationToken ct,
        double maxWidth,
        double fontSize)
    {
        return atom switch
        {
            MdKeycapAtom keycap => new KeycapTextRun(keycap.KeyLabel, atomLen, props, palette, fontSize),
            MdKeySeparatorAtom => new KeySeparatorTextRun(atomLen, props, palette),
            MdIconAtom icon => new InlineIconTextRun(iconProvider?.ResolveIcon(icon.IconName, palette.IsDark), atomLen, props, fontSize),
            MdMathAtom math => new InlineMathTextRun(math.LaTeX, atomLen, props, palette, fontSize),
            MdExternalLinkGlyphAtom => new ExternalLinkGlyphTextRun(atomLen, props, palette, fontSize),
            MdImageAtom img => new InlineImageTextRun(img, atomLen, props, palette, imageCache, resourceResolver, onAsyncMediaUpdated, ct, maxWidth, fontSize),
            MdCodeAtom code => CreateInlineCodeRun(code, atomLen, props, palette, maxWidth, fontSize),
            _ => new TextCharacters(ReadOnlyMemory<char>.Empty, props),
        };
    }

    private static TextRun CreateInlineCodeRun(
        MdCodeAtom code,
        int atomLen,
        TextRunProperties props,
        MarkdownPalette palette,
        double maxWidth,
        double fontSize)
    {
        IBrush? linkFg = (code.Style & MdInlineStyle.Link) != 0 ? palette.LinkForeground : null;
        var codeRun = new InlineCodeTextRun(code.Code, atomLen, props, palette, fontSize, linkFg);
        if (codeRun.Size.Width <= maxWidth || double.IsInfinity(maxWidth))
            return codeRun;

        codeRun.Dispose();
        var wrappingProps = new GenericTextRunProperties(
            new Typeface(palette.MonoFont, FontStyle.Normal, FontWeight.Normal),
            Math.Max(11.0, fontSize - 1.5),
            foregroundBrush: linkFg ?? palette.InlineCodeForeground,
            backgroundBrush: palette.InlineCodeBackground);
        return new TextCharacters(code.Code, wrappingProps);
    }

    private static MdInlineStyle ResolveStyleAt(IReadOnlyList<MdStyleSpan> spans, int index)
    {
        MdInlineStyle combined = MdInlineStyle.None;
        for (int i = 0; i < spans.Count; i++)
        {
            var s = spans[i];
            if (index >= s.Start && index < s.Start + s.Length)
                combined |= s.Style;
        }
        return combined;
    }

    public static GenericTextRunProperties CreateRunProperties(
        MdInlineStyle style,
        MarkdownPalette palette,
        double baseFontSize,
        FontWeight baseWeight,
        IBrush baseForeground)
    {
        bool isCode = (style & MdInlineStyle.Code) != 0;
        bool isBold = (style & MdInlineStyle.Bold) != 0;
        bool isItalic = (style & MdInlineStyle.Italic) != 0;
        bool isHighlight = (style & MdInlineStyle.Highlight) != 0;
        bool isSup = (style & MdInlineStyle.Superscript) != 0;
        bool isSub = (style & MdInlineStyle.Subscript) != 0;
        bool isLink = (style & MdInlineStyle.Link) != 0;
        bool isFnRef = (style & MdInlineStyle.FootnoteRef) != 0;

        FontFamily family = isCode ? palette.MonoFont : palette.BodyFont;
        FontWeight weight = isBold ? FontWeight.Bold : baseWeight;
        FontStyle fontStyle = isItalic ? FontStyle.Italic : FontStyle.Normal;

        double size = baseFontSize;
        if (isCode)
            size = Math.Max(11.0, baseFontSize - 1.5);
        else if (isSup || isSub)
            size = Math.Max(10.0, baseFontSize * 0.78);

        IBrush fg = isLink || isFnRef
            ? palette.LinkForeground
            : isCode
                ? palette.InlineCodeForeground
                : baseForeground;

        IBrush? bg = isHighlight ? palette.HighlightBackground : null;
        BaselineAlignment baseline = isSup
            ? BaselineAlignment.Superscript
            : isSub
                ? BaselineAlignment.Subscript
                : BaselineAlignment.Baseline;

        // Strikethrough, link underlines, and abbreviation underlines are rendered uniformly in MarkdownBlockRenderer
        // to avoid Avalonia TextLayout decoration dropouts across custom ITextSource runs and CJK OTF fonts.
        return new GenericTextRunProperties(
            new Typeface(family, fontStyle, weight),
            size,
            textDecorations: null,
            fg,
            bg,
            baseline);
    }
}

/// <summary>
/// Pre-resolves composite font fallback per sub-run before passing text to Avalonia's <see cref="TextLayout"/>.
/// Avalonia 12's <c>TextCharacters.CreateShapeableRun</c> reuses the previous run's fallback typeface without
/// comparing weight or style, which strips Bold and Italic from subsequent CJK runs inside mixed-script lines.
/// </summary>
internal static class CompositeFontRunSplitter
{
    public static void AppendRuns(
        List<(int Start, int Length, TextRun Run)> target,
        string text,
        int start,
        int length,
        TextRunProperties props)
    {
        if (length <= 0)
            return;

        var fontManager = FontManager.Current;
        var requested = props.Typeface;
        if (!fontManager.TryGetGlyphTypeface(requested, out var primaryFace) || primaryFace is null)
        {
            target.Add((start, length, new TextCharacters(text.AsMemory(start, length), props)));
            return;
        }

        int end = start + length;
        int runStart = start;
        FontFamily? currentFamily = null;
        FontFamily? lastFallbackFamily = null;
        GlyphTypeface? lastFallbackFace = null;

        int idx = start;
        while (idx < end)
        {
            int charLen = char.IsHighSurrogate(text[idx]) && idx + 1 < end && char.IsLowSurrogate(text[idx + 1]) ? 2 : 1;
            int codepoint = charLen == 2 ? char.ConvertToUtf32(text[idx], text[idx + 1]) : text[idx];

            FontFamily resolvedFamily;
            if (codepoint <= 0x20 || primaryFace.CharacterToGlyphMap.TryGetGlyph(codepoint, out _))
            {
                resolvedFamily = requested.FontFamily;
            }
            else if (lastFallbackFace is not null && lastFallbackFace.CharacterToGlyphMap.TryGetGlyph(codepoint, out _))
            {
                resolvedFamily = lastFallbackFamily!;
            }
            else if (fontManager.TryMatchCharacter(
                codepoint,
                requested.Style,
                requested.Weight,
                requested.Stretch,
                requested.FontFamily,
                null,
                out var matched))
            {
                resolvedFamily = matched.FontFamily;
                lastFallbackFamily = resolvedFamily;
                var matchedTypeface = new Typeface(resolvedFamily, requested.Style, requested.Weight, requested.Stretch);
                fontManager.TryGetGlyphTypeface(matchedTypeface, out lastFallbackFace);
            }
            else
            {
                resolvedFamily = requested.FontFamily;
            }

            if (currentFamily is null)
            {
                currentFamily = resolvedFamily;
            }
            else if (!Equals(currentFamily, resolvedFamily))
            {
                AddResolvedRun(target, text, runStart, idx - runStart, props, currentFamily);
                runStart = idx;
                currentFamily = resolvedFamily;
            }

            idx += charLen;
        }

        if (runStart < end)
            AddResolvedRun(target, text, runStart, end - runStart, props, currentFamily ?? requested.FontFamily);
    }

    private static void AddResolvedRun(
        List<(int Start, int Length, TextRun Run)> target,
        string text,
        int start,
        int length,
        TextRunProperties baseProps,
        FontFamily resolvedFamily)
    {
        if (Equals(resolvedFamily, baseProps.Typeface.FontFamily))
        {
            target.Add((start, length, new TextCharacters(text.AsMemory(start, length), baseProps)));
            return;
        }

        var resolvedTypeface = new Typeface(
            resolvedFamily,
            baseProps.Typeface.Style,
            baseProps.Typeface.Weight,
            baseProps.Typeface.Stretch);
        var resolvedProps = new GenericTextRunProperties(
            resolvedTypeface,
            baseProps.FontRenderingEmSize,
            baseProps.TextDecorations,
            baseProps.ForegroundBrush,
            baseProps.BackgroundBrush,
            baseProps.BaselineAlignment,
            baseProps.CultureInfo,
            baseProps.FontFeatures);
        target.Add((start, length, new TextCharacters(text.AsMemory(start, length), resolvedProps)));
    }
}
