using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Media.TextFormatting;
using Avalonia.Styling;
using Noqaro.Jewel.Themes;

namespace Noqaro.Jewel.Controls;

public enum GotItTextSegmentKind
{
    Plain,
    Bold,
    InlineCode,
    Kbd,
}

public readonly record struct GotItTextSegment(GotItTextSegmentKind Kind, string Text);

public static class GotItRichTextFormatter
{
    public static IReadOnlyList<GotItTextSegment> Tokenize(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return [];
        }

        var segments = new List<GotItTextSegment>(4);
        var plain = new StringBuilder();
        var i = 0;

        void Flush()
        {
            if (plain.Length > 0)
            {
                segments.Add(new GotItTextSegment(GotItTextSegmentKind.Plain, plain.ToString()));
                plain.Clear();
            }
        }

        while (i < text.Length)
        {
            if (i + 11 <= text.Length && text.AsSpan(i, 5).Equals("<kbd>", StringComparison.OrdinalIgnoreCase))
            {
                var close = text.IndexOf("</kbd>", i + 5, StringComparison.OrdinalIgnoreCase);
                if (close > i + 5)
                {
                    var keys = text[(i + 5)..close].Trim();
                    if (keys.Length > 0)
                    {
                        Flush();
                        segments.Add(new GotItTextSegment(GotItTextSegmentKind.Kbd, keys));
                        i = close + 6;
                        continue;
                    }
                }
            }

            if (text[i] == '`' && i + 2 < text.Length)
            {
                var close = text.IndexOf('`', i + 1);
                if (close > i + 1)
                {
                    Flush();
                    segments.Add(new GotItTextSegment(GotItTextSegmentKind.InlineCode, text[(i + 1)..close]));
                    i = close + 1;
                    continue;
                }
            }

            if (i + 4 < text.Length && text[i] == '*' && text[i + 1] == '*')
            {
                var close = text.IndexOf("**", i + 2, StringComparison.Ordinal);
                if (close > i + 2)
                {
                    Flush();
                    segments.Add(new GotItTextSegment(GotItTextSegmentKind.Bold, text[(i + 2)..close]));
                    i = close + 2;
                    continue;
                }
            }

            plain.Append(text[i++]);
        }

        Flush();
        return segments;
    }
}

public sealed class GotItRichTextBlock : Control
{
    public static readonly StyledProperty<string?> TextProperty =
        AvaloniaProperty.Register<GotItRichTextBlock, string?>(nameof(Text));

    public static readonly StyledProperty<GotItVariant> VariantProperty =
        AvaloniaProperty.Register<GotItRichTextBlock, GotItVariant>(nameof(Variant), GotItVariant.Default);

    public static readonly StyledProperty<IBrush?> ForegroundProperty =
        TextElement.ForegroundProperty.AddOwner<GotItRichTextBlock>();

    public static readonly StyledProperty<FontFamily> FontFamilyProperty =
        TextElement.FontFamilyProperty.AddOwner<GotItRichTextBlock>();

    public static readonly StyledProperty<double> FontSizeProperty =
        TextElement.FontSizeProperty.AddOwner<GotItRichTextBlock>();

    private TextLayout? _layout;
    private List<IDisposable>? _disposables;
    private double _cachedWidth = double.NaN;
    private IReadOnlyList<string> _renderedKeyCaps = [];

    static GotItRichTextBlock()
    {
        AffectsMeasure<GotItRichTextBlock>(TextProperty, VariantProperty, ForegroundProperty, FontFamilyProperty, FontSizeProperty);
        AffectsRender<GotItRichTextBlock>(TextProperty, VariantProperty, ForegroundProperty);

        TextProperty.Changed.AddClassHandler<GotItRichTextBlock>((c, _) => c.ClearLayout());
        VariantProperty.Changed.AddClassHandler<GotItRichTextBlock>((c, _) => c.ClearLayout());
        ForegroundProperty.Changed.AddClassHandler<GotItRichTextBlock>((c, _) => c.ClearLayout());
        FontFamilyProperty.Changed.AddClassHandler<GotItRichTextBlock>((c, _) => c.ClearLayout());
        FontSizeProperty.Changed.AddClassHandler<GotItRichTextBlock>((c, _) => c.ClearLayout());
    }

    public string? Text { get => GetValue(TextProperty); set => SetValue(TextProperty, value); }
    public GotItVariant Variant { get => GetValue(VariantProperty); set => SetValue(VariantProperty, value); }
    public IBrush? Foreground { get => GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }
    public FontFamily FontFamily { get => GetValue(FontFamilyProperty); set => SetValue(FontFamilyProperty, value); }
    public double FontSize { get => GetValue(FontSizeProperty); set => SetValue(FontSizeProperty, value); }

    internal IReadOnlyList<string> RenderedKeyCaps => _renderedKeyCaps;

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        ClearLayout();
        base.OnDetachedFromVisualTree(e);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (string.IsNullOrEmpty(Text))
        {
            ClearLayout();
            return default;
        }

        var maxWidth = double.IsInfinity(availableSize.Width) || availableSize.Width <= 0 ? 284.0 : availableSize.Width;
        var layout = EnsureLayout(maxWidth);
        return new Size(Math.Ceiling(Math.Min(maxWidth, layout.WidthIncludingTrailingWhitespace)), Math.Ceiling(layout.Height + 2.0));
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        if (!string.IsNullOrEmpty(Text) && Bounds.Width > 0)
        {
            EnsureLayout(Bounds.Width).Draw(context, default);
        }
    }

    private void ClearLayout()
    {
        _layout?.Dispose();
        _layout = null;
        _cachedWidth = double.NaN;
        if (_disposables is not null)
        {
            foreach (var d in _disposables)
            {
                d.Dispose();
            }

            _disposables = null;
        }
    }

    private TextLayout EnsureLayout(double maxWidth)
    {
        if (_layout is not null && Math.Abs(_cachedWidth - maxWidth) < 0.5)
        {
            return _layout;
        }

        ClearLayout();
        _cachedWidth = maxWidth;

        var fontSize = FontSize > 0 ? FontSize : 13.0;
        var bodyFont = FontFamily ?? FontFamily.Default;
        var monoFont = Application.Current?.TryFindResource("JewelFontMono", out var res) == true && res is FontFamily ff
            ? ff
            : new FontFamily("JetBrains Mono, Cascadia Mono, Consolas, monospace");
        var bodyFg = Foreground ?? new SolidColorBrush(Color.Parse("#FFC9CCD6"));
        var palette = InlinePalette.Resolve(this, Variant);

        var defaultProps = new GenericTextRunProperties(new Typeface(bodyFont), fontSize, foregroundBrush: bodyFg);
        var boldProps = new GenericTextRunProperties(new Typeface(bodyFont, FontStyle.Normal, FontWeight.SemiBold), fontSize, foregroundBrush: Brushes.White);

        var disposables = new List<IDisposable>();
        var keyCaps = new List<string>();
        var source = new RichTextSource(GotItRichTextFormatter.Tokenize(Text), defaultProps, boldProps, monoFont, fontSize, palette, disposables, keyCaps);

        _disposables = disposables;
        _renderedKeyCaps = keyCaps;
        _layout = new TextLayout(
            source,
            new GenericTextParagraphProperties(FlowDirection.LeftToRight, TextAlignment.Left, true, false, defaultProps, TextWrapping.Wrap, double.NaN, 0, 0),
            TextTrimming.None,
            maxWidth: maxWidth);

        return _layout;
    }

    private readonly record struct InlinePalette(
        IBrush KeyBg, IPen KeyBorder, IPen KeyLip, IBrush KeyFg,
        IBrush CodeBg, IPen CodeBorder, IBrush CodeFg)
    {
        public static InlinePalette Resolve(Control host, GotItVariant variant)
        {
            if (variant == GotItVariant.Tour)
            {
                return new InlinePalette(
                    new ImmutableSolidColorBrush(Color.Parse("#6B10214A")),
                    new ImmutablePen(new ImmutableSolidColorBrush(Color.Parse("#59FFFFFF")), 1.0),
                    new ImmutablePen(new ImmutableSolidColorBrush(Color.Parse("#42FFFFFF")), 1.5),
                    Brushes.White,
                    new ImmutableSolidColorBrush(Color.Parse("#29FFFFFF")),
                    new ImmutablePen(new ImmutableSolidColorBrush(Color.Parse("#33FFFFFF")), 1.0),
                    Brushes.White);
            }

            // Reuse JewelKbd* Dark theme tokens as the single source of truth.
            var keyBg = host.TryFindJewelBrush("JewelKbdBackgroundBrush", ThemeVariant.Dark) ?? new ImmutableSolidColorBrush(Color.Parse("#FF262830"));
            var keyBorderBrush = host.TryFindJewelBrush("JewelKbdBorderBrush", ThemeVariant.Dark) ?? new ImmutableSolidColorBrush(Color.Parse("#FF3D414D"));
            var keyFg = host.TryFindJewelBrush("JewelKbdForegroundBrush", ThemeVariant.Dark) ?? new ImmutableSolidColorBrush(Color.Parse("#FFF4F5F7"));
            var lipColor = Application.Current?.TryFindResource("JewelKbdBoxShadow", ThemeVariant.Dark, out var shadowObj) == true
                && shadowObj is BoxShadows { Count: > 0 } shadows
                ? shadows[0].Color
                : Color.Parse("#FF4E5363");

            var codeBg = host.TryFindJewelBrush("JewelGotItInlineCodeBackgroundBrush", ThemeVariant.Dark) ?? new ImmutableSolidColorBrush(Color.Parse("#24FFFFFF"));
            var codeFg = host.TryFindJewelBrush("JewelGotItInlineCodeForegroundBrush", ThemeVariant.Dark) ?? new ImmutableSolidColorBrush(Color.Parse("#FFF4F5F7"));

            return new InlinePalette(
                keyBg,
                new ImmutablePen(keyBorderBrush.ToImmutable(), 1.0),
                new ImmutablePen(new ImmutableSolidColorBrush(lipColor), 1.5),
                keyFg,
                codeBg,
                new ImmutablePen(new ImmutableSolidColorBrush(Color.Parse("#26FFFFFF")), 1.0),
                codeFg);
        }
    }

    private sealed class RichTextSource : ITextSource
    {
        private readonly List<(int Start, int Length, TextRun Run, string? Raw)> _runs = [];
        private readonly int _totalLength;

        public RichTextSource(
            IReadOnlyList<GotItTextSegment> segments,
            TextRunProperties defaultProps,
            TextRunProperties boldProps,
            FontFamily monoFont,
            double fontSize,
            InlinePalette palette,
            List<IDisposable> disposables,
            List<string> keyCaps)
        {
            var cursor = 0;

            void Add(int len, TextRun run, string? raw = null)
            {
                _runs.Add((cursor, len, run, raw));
                cursor += len;
            }

            foreach (var seg in segments)
            {
                switch (seg.Kind)
                {
                    case GotItTextSegmentKind.Plain:
                        Add(seg.Text.Length, new TextCharacters(seg.Text, defaultProps), seg.Text);
                        break;
                    case GotItTextSegmentKind.Bold:
                        Add(seg.Text.Length, new TextCharacters(seg.Text, boldProps), seg.Text);
                        break;
                    case GotItTextSegmentKind.InlineCode:
                    {
                        var run = new PillRun(seg.Text, Math.Max(1, seg.Text.Length), defaultProps, monoFont, Math.Max(11.0, fontSize - 1.5), FontWeight.Normal,
                            palette.CodeBg, palette.CodeBorder, null, palette.CodeFg, padX: 5.0, padY: 1.5, minW: 0, leadX: 1.5, trailX: 1.5, topLead: 1.5, bottomLead: 1.5);
                        disposables.Add(run);
                        Add(run.Length, run);
                        break;
                    }
                    case GotItTextSegmentKind.Kbd:
                    {
                        var chords = KeyGestureFormatter.Parse(seg.Text);
                        for (var c = 0; c < chords.Count; c++)
                        {
                            if (c > 0)
                            {
                                Add(2, new TextCharacters(", ", defaultProps), ", ");
                            }

                            var keys = chords[c].Keys;
                            for (var k = 0; k < keys.Count; k++)
                            {
                                keyCaps.Add(keys[k]);
                                var run = new PillRun(keys[k], 1, defaultProps, monoFont, 11.0, FontWeight.Medium,
                                    palette.KeyBg, palette.KeyBorder, palette.KeyLip, palette.KeyFg, padX: 5.5, padY: 2.0, minW: 19.0,
                                    leadX: k == 0 ? 2.0 : 1.5, trailX: k == keys.Count - 1 ? 2.0 : 1.5, topLead: 2.0, bottomLead: 3.0);
                                disposables.Add(run);
                                Add(1, run);
                            }
                        }

                        break;
                    }
                }
            }

            _totalLength = cursor;
        }

        public TextRun? GetTextRun(int index)
        {
            if (index >= _totalLength)
            {
                return new TextEndOfParagraph();
            }

            foreach (var (start, length, run, raw) in _runs)
            {
                if (index >= start && index < start + length)
                {
                    return raw is not null && index > start
                        ? new TextCharacters(raw.AsMemory(index - start), run.Properties!)
                        : run;
                }
            }

            return new TextEndOfParagraph();
        }
    }

    private sealed class PillRun : DrawableTextRun, IDisposable
    {
        private readonly TextLayout _inner;
        private readonly IBrush _bg;
        private readonly IPen _border;
        private readonly IPen? _lip;
        private readonly double _padY, _leadX, _topLead, _boxW, _boxH;

        public PillRun(
            string text, int length, TextRunProperties props, FontFamily font, double fontSize, FontWeight weight,
            IBrush bg, IPen border, IPen? lip, IBrush fg,
            double padX, double padY, double minW, double leadX, double trailX, double topLead, double bottomLead)
        {
            Length = length;
            Properties = props;
            _bg = bg;
            _border = border;
            _lip = lip;
            _padY = padY;
            _leadX = leadX;
            _topLead = topLead;

            _inner = new TextLayout(text, new Typeface(font, FontStyle.Normal, weight), fontSize, fg, TextAlignment.Center, TextWrapping.NoWrap);
            _boxW = Math.Max(minW, Math.Ceiling(_inner.WidthIncludingTrailingWhitespace) + (padX * 2));
            _boxH = Math.Ceiling(_inner.Height) + (padY * 2);

            Size = new Size(_boxW + leadX + trailX, _boxH + topLead + bottomLead);
            Baseline = topLead + padY + (_inner.TextLines.Count > 0 ? _inner.TextLines[0].Baseline : _inner.Height * 0.8);
        }

        public override int Length { get; }
        public override TextRunProperties Properties { get; }
        public override Size Size { get; }
        public override double Baseline { get; }

        public override void Draw(DrawingContext context, Point origin)
        {
            var box = new Rect(origin.X + _leadX, origin.Y + _topLead, _boxW, _boxH);
            if (_lip is not null)
            {
                context.DrawRectangle(null, _lip, new RoundedRect(new Rect(box.X, box.Y + 1.5, _boxW, _boxH), 4.0));
            }

            context.DrawRectangle(_bg, _border, new RoundedRect(box, 4.0));
            _inner.Draw(context, new Point(box.X + ((_boxW - _inner.WidthIncludingTrailingWhitespace) * 0.5), box.Y + _padY));
        }

        public void Dispose() => _inner.Dispose();
    }
}
