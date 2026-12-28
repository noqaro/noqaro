using Avalonia;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Noqaro.Controls.Markdown.State;

namespace Noqaro.Controls.Markdown.Layout;

internal enum HotspotKind : byte
{
    AdmonitionToggle,
    TabSelect,
    CodeCopy,
    CodeAnnotation,
    TocJump,
    HeadingAnchorCopy,
    FootnoteReturn,
    CardNavigate,
    ImagePreview,
}

internal readonly record struct HotspotRegion(
    Rect Bounds,
    HotspotKind Kind,
    int BlockId,
    string Payload,
    int Index = 0,
    bool IsHorizontallyScrollable = false);

internal readonly record struct HorizontalScrollRegion(
    int BlockId,
    Rect ViewportBounds,
    Rect TrackVisualBounds,
    Rect TrackHitBounds,
    double ContentWidth)
{
    public double MaxScroll => Math.Max(0, ContentWidth - ViewportBounds.Width);

    public Rect ComputeThumbVisualBounds(double scrollX)
    {
        double ratio = Math.Clamp(ViewportBounds.Width / Math.Max(1, ContentWidth), 0.12, 1.0);
        double thumbW = Math.Max(28, TrackVisualBounds.Width * ratio);
        double maxScroll = Math.Max(1, MaxScroll);
        double thumbX = TrackVisualBounds.X + (TrackVisualBounds.Width - thumbW) * Math.Clamp(scrollX / maxScroll, 0, 1);
        return new Rect(thumbX, TrackVisualBounds.Y, thumbW, TrackVisualBounds.Height);
    }

    public Rect ComputeThumbHitBounds(double scrollX)
    {
        var visual = ComputeThumbVisualBounds(scrollX);
        return new Rect(visual.X, TrackHitBounds.Y, visual.Width, TrackHitBounds.Height);
    }
}

internal readonly record struct TextRegion(
    Point Origin,
    Rect Bounds,
    TextLayout Layout,
    string PlainText,
    MdRichText? RichText,
    bool IsCode = false,
    bool IsHorizontallyScrollable = false);

internal readonly record struct MarkdownLayoutContext(
    MarkdownPalette Palette,
    MarkdownLabels Labels,
    IMarkdownSyntaxHighlighter Highlighter,
    IMarkdownIconProvider? IconProvider,
    MarkdownImageCache ImageCache,
    IMarkdownResourceResolver? ResourceResolver,
    MarkdownState State,
    Action OnAsyncMediaUpdated,
    CancellationToken CancellationToken,
    List<PaintItem> Paint,
    List<TextRegion> Regions,
    List<HotspotRegion> Hotspots,
    List<HorizontalScrollRegion> HScrolls,
    Dictionary<string, double> SubAnchors)
{
    public MarkdownLayoutContext WithBuffers(
        List<PaintItem> paint,
        List<TextRegion> regions,
        List<HotspotRegion> hotspots,
        List<HorizontalScrollRegion> hScrolls) =>
        this with
        {
            Paint = paint,
            Regions = regions,
            Hotspots = hotspots,
            HScrolls = hScrolls,
        };
}

internal closed record PaintItem;

internal sealed record RoundedRectPaint(
    Rect Bounds,
    CornerRadius Radius,
    IBrush? Fill,
    IBrush? Stroke = null,
    double StrokeThickness = 1.0,
    Rect? ClipRect = null,
    bool IsHorizontallyScrollable = false) : PaintItem
{
    public RoundedRectPaint(
        Rect bounds,
        double radius,
        IBrush? fill,
        IBrush? stroke = null,
        double strokeThickness = 1.0,
        Rect? clipRect = null,
        bool isHorizontallyScrollable = false)
        : this(bounds, new CornerRadius(radius), fill, stroke, strokeThickness, clipRect, isHorizontallyScrollable)
    {
    }
}

internal sealed record LinePaint(
    Point Start,
    Point End,
    IBrush Brush,
    double Thickness = 1.0,
    Rect? ClipRect = null,
    bool IsHorizontallyScrollable = false) : PaintItem;

internal sealed record TextPaint(
    Point Origin,
    TextLayout Layout,
    MdRichText? RichText = null,
    Rect? ClipRect = null,
    bool IsCode = false,
    bool IsHorizontallyScrollable = false) : PaintItem;

internal sealed record CheckboxPaint(
    Rect Bounds,
    bool IsChecked) : PaintItem;

internal sealed record BulletPaint(
    Point Center,
    int Depth,
    IBrush Brush) : PaintItem;

internal sealed record StepBadgePaint(
    Rect Bounds,
    string Text) : PaintItem;

internal sealed record AdmonitionIconPaint(
    Point Center,
    MdAdmonitionKind Kind,
    IBrush Brush) : PaintItem;

internal sealed record ChevronPaint(
    Point Center,
    bool IsExpanded,
    IBrush Brush) : PaintItem;

internal sealed record AnnotationBadgePaint(
    Point Center,
    double Radius,
    int Number,
    bool IsActive,
    Rect? ClipRect = null,
    bool IsHorizontallyScrollable = false) : PaintItem;

internal sealed record ImagePaint(
    Rect Bounds,
    CachedImageEntry Entry,
    string Alt,
    double Radius) : PaintItem;

internal sealed record IconImagePaint(
    Rect Bounds,
    IImage Image) : PaintItem;

internal sealed record MathPaint(
    Point Origin,
    CachedMathDisplay Entry,
    IBrush Foreground,
    Rect? ClipRect = null,
    bool IsHorizontallyScrollable = false) : PaintItem;

internal sealed class BlockVisualLayout : IDisposable
{
    public required MdBlock Block { get; init; }
    public required double Width { get; init; }
    public required int ThemeVersion { get; init; }
    public required int LayoutStateHash { get; init; }
    public required double Height { get; init; }
    public required IReadOnlyList<PaintItem> PaintItems { get; init; }
    public required IReadOnlyList<TextRegion> TextRegions { get; init; }
    public required IReadOnlyList<HotspotRegion> Hotspots { get; init; }
    public required IReadOnlyList<HorizontalScrollRegion> HorizontalScrollRegions { get; init; }
    public required IReadOnlyDictionary<string, double> SubAnchorOffsets { get; init; }

    public void Dispose()
    {
        foreach (var item in PaintItems)
        {
            if (item is TextPaint tp)
            {
                foreach (var line in tp.Layout.TextLines)
                {
                    foreach (var run in line.TextRuns)
                    {
                        if (run is DrawableTextRun and IDisposable disposableRun and not ShapedTextRun)
                            disposableRun.Dispose();
                    }
                }
                tp.Layout.Dispose();
            }
        }
    }
}
