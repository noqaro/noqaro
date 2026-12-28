using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.Utilities;

namespace Noqaro.Controls.Markdown.Layout;

internal static class MarkdownTextLayoutBuilder
{
    public static TextLayout BuildRichText(
        MdRichText richText,
        in MarkdownLayoutContext ctx,
        double maxWidth,
        double? fontSizeOverride = null,
        double? lineHeightOverride = null,
        FontWeight baseWeight = FontWeight.Normal,
        IBrush? baseForeground = null,
        TextAlignment alignment = TextAlignment.Left,
        TextWrapping wrapping = TextWrapping.Wrap) =>
        BuildRichText(
            richText,
            ctx.Palette,
            maxWidth,
            ctx.IconProvider,
            ctx.ImageCache,
            ctx.ResourceResolver,
            ctx.OnAsyncMediaUpdated,
            ctx.CancellationToken,
            fontSizeOverride,
            lineHeightOverride,
            baseWeight,
            baseForeground,
            alignment,
            wrapping);

    public static TextLayout BuildRichText(
        MdRichText richText,
        MarkdownPalette palette,
        double maxWidth,
        IMarkdownIconProvider? iconProvider = null,
        MarkdownImageCache? imageCache = null,
        IMarkdownResourceResolver? resourceResolver = null,
        Action? onAsyncMediaUpdated = null,
        CancellationToken ct = default,
        double? fontSizeOverride = null,
        double? lineHeightOverride = null,
        FontWeight baseWeight = FontWeight.Normal,
        IBrush? baseForeground = null,
        TextAlignment alignment = TextAlignment.Left,
        TextWrapping wrapping = TextWrapping.Wrap)
    {
        double fontSize = fontSizeOverride ?? palette.BaseFontSize;
        double lineHeight = lineHeightOverride ?? palette.LineHeight;
        IBrush fg = baseForeground ?? palette.Foreground;
        FontFamily resolvedBodyFont = palette.BodyFont == FontFamily.Default
            ? FontManager.Current.DefaultFontFamily
            : palette.BodyFont;
        MarkdownPalette effectivePalette = ReferenceEquals(resolvedBodyFont, palette.BodyFont)
            ? palette
            : palette with { BodyFont = resolvedBodyFont };
        var baseTypeface = new Typeface(effectivePalette.BodyFont, FontStyle.Normal, baseWeight);
        var defaultProps = new GenericTextRunProperties(baseTypeface, fontSize, foregroundBrush: fg);
        double effectiveMaxW = double.IsInfinity(maxWidth) ? double.PositiveInfinity : Math.Max(16, maxWidth);

        if (richText.Atoms.IsEmpty && richText.StyleSpans.IsEmpty)
        {
            return new TextLayout(
                richText.PlainText,
                baseTypeface,
                fontSize,
                fg,
                alignment,
                wrapping,
                maxWidth: effectiveMaxW,
                lineHeight: lineHeight);
        }

        var source = new MarkdownTextSource(
            richText,
            effectivePalette,
            iconProvider,
            imageCache,
            resourceResolver,
            onAsyncMediaUpdated,
            ct,
            effectiveMaxW,
            fontSize,
            baseWeight,
            fg,
            defaultProps);
        var paraProps = new GenericTextParagraphProperties(defaultProps, alignment, wrapping, lineHeight);
        return new TextLayout(source, paraProps, maxWidth: effectiveMaxW);
    }

    public static TextLayout BuildCodeText(
        string code,
        string? language,
        MarkdownPalette palette,
        IMarkdownSyntaxHighlighter highlighter,
        double fontSize,
        double lineHeight)
    {
        var monoTypeface = new Typeface(palette.MonoFont, FontStyle.Normal, FontWeight.Normal);
        var tokens = highlighter.Highlight(code, language);

        List<ValueSpan<TextRunProperties>>? overrides = null;
        if (tokens.Count > 0)
        {
            overrides = new List<ValueSpan<TextRunProperties>>(tokens.Count);
            foreach (var tok in tokens)
            {
                var (brush, style) = tok.Kind switch
                {
                    CodeTokenKind.Keyword => (palette.SyntaxKeyword, FontStyle.Normal),
                    CodeTokenKind.Type => (palette.SyntaxType, FontStyle.Normal),
                    CodeTokenKind.Function => (palette.SyntaxFunction, FontStyle.Normal),
                    CodeTokenKind.Property => (palette.SyntaxProperty, FontStyle.Normal),
                    CodeTokenKind.String => (palette.SyntaxString, FontStyle.Normal),
                    CodeTokenKind.Comment => (palette.SyntaxComment, FontStyle.Italic),
                    CodeTokenKind.Number => (palette.SyntaxNumber, FontStyle.Normal),
                    CodeTokenKind.Operator => (palette.SyntaxOperator, FontStyle.Normal),
                    CodeTokenKind.Annotation => (palette.SyntaxAnnotation, FontStyle.Normal),
                    _ => (palette.Foreground, FontStyle.Normal),
                };

                overrides.Add(new ValueSpan<TextRunProperties>(
                    tok.Start,
                    tok.Length,
                    new GenericTextRunProperties(
                        new Typeface(palette.MonoFont, style, FontWeight.Normal),
                        fontSize,
                        foregroundBrush: brush)));
            }
        }

        return new TextLayout(
            code,
            monoTypeface,
            fontSize,
            palette.Foreground,
            TextAlignment.Left,
            TextWrapping.NoWrap,
            maxWidth: double.PositiveInfinity,
            lineHeight: lineHeight,
            textStyleOverrides: overrides);
    }

    public static TextLayout BuildPlainText(
        string text,
        FontFamily font,
        double fontSize,
        double lineHeight,
        IBrush foreground,
        FontWeight weight = FontWeight.Normal,
        double maxWidth = double.PositiveInfinity,
        TextWrapping wrapping = TextWrapping.NoWrap) =>
        new(
            text,
            new Typeface(font, FontStyle.Normal, weight),
            fontSize,
            foreground,
            TextAlignment.Left,
            wrapping,
            maxWidth: Math.Max(1, maxWidth),
            lineHeight: lineHeight);
}
