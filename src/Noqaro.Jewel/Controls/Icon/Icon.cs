using System.Collections.Concurrent;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Styling;
using Noqaro.Resvg.Avalonia;
using Noqaro.Jewel.Icons;

namespace Noqaro.Jewel.Controls;

public class Icon : Control
{
    private static readonly ConcurrentDictionary<string, ResvgImage?> ImageCache = new(StringComparer.Ordinal);

    private bool _hasInstanceCache;
    private IconKey? _cachedKey;
    private int _cachedSizeHint;
    private bool _cachedIsDark;
    private bool _cachedIsSelected;
    private Color? _cachedStrokeColor;
    private Color? _cachedTintColor;
    private ResvgImage? _cachedImage;

    public static readonly StyledProperty<IconKey?> KeyProperty =
        AvaloniaProperty.Register<Icon, IconKey?>(nameof(Key));

    public static readonly StyledProperty<double> IconSizeProperty =
        AvaloniaProperty.Register<Icon, double>(nameof(IconSize), 16.0);

    public static readonly StyledProperty<IBrush?> TintProperty =
        AvaloniaProperty.Register<Icon, IBrush?>(nameof(Tint));

    public static readonly StyledProperty<bool> IsSelectedProperty =
        AvaloniaProperty.Register<Icon, bool>(nameof(IsSelected));

    public static readonly StyledProperty<IBrush?> BadgeBrushProperty =
        AvaloniaProperty.Register<Icon, IBrush?>(nameof(BadgeBrush));

    public static readonly AttachedProperty<IBrush?> StrokeBrushProperty =
        AvaloniaProperty.RegisterAttached<Icon, Visual, IBrush?>(
            "StrokeBrush",
            defaultValue: null,
            inherits: true);

    static Icon()
    {
        AffectsMeasure<Icon>(IconSizeProperty);
        AffectsRender<Icon>(
            KeyProperty,
            IconSizeProperty,
            TintProperty,
            IsSelectedProperty,
            BadgeBrushProperty,
            StrokeBrushProperty,
            TextElement.ForegroundProperty);
    }

    public IconKey? Key
    {
        get => GetValue(KeyProperty);
        set => SetValue(KeyProperty, value);
    }

    public double IconSize
    {
        get => GetValue(IconSizeProperty);
        set => SetValue(IconSizeProperty, value);
    }

    public IBrush? Tint
    {
        get => GetValue(TintProperty);
        set => SetValue(TintProperty, value);
    }

    public bool IsSelected
    {
        get => GetValue(IsSelectedProperty);
        set => SetValue(IsSelectedProperty, value);
    }

    public IBrush? BadgeBrush
    {
        get => GetValue(BadgeBrushProperty);
        set => SetValue(BadgeBrushProperty, value);
    }

    public static IBrush? GetStrokeBrush(Visual element) => element.GetValue(StrokeBrushProperty);

    public static void SetStrokeBrush(Visual element, IBrush? value) => element.SetValue(StrokeBrushProperty, value);

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        ActualThemeVariantChanged += OnThemeChanged;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        ActualThemeVariantChanged -= OnThemeChanged;
        base.OnDetachedFromVisualTree(e);
    }

    private void OnThemeChanged(object? sender, EventArgs e) => InvalidateVisual();

    protected override Size MeasureOverride(Size availableSize)
    {
        var size = double.IsNaN(IconSize) || IconSize <= 0 ? 16.0 : IconSize;
        var w = double.IsNaN(Width) ? size : Width;
        var h = double.IsNaN(Height) ? size : Height;
        return new Size(w, h);
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);

        if (Bounds.Width <= 0 || Bounds.Height <= 0 || Key is not { } key)
        {
            return;
        }

        var isDark = ActualThemeVariant == ThemeVariant.Dark;
        var strokeColor = (GetStrokeBrush(this) as ISolidColorBrush)?.Color;
        var tintColor = (Tint as ISolidColorBrush)?.Color;
        var sizeHint = key.IsInlineSvg
            ? 0
            : (int)Math.Round(double.IsNaN(IconSize) || IconSize <= 0 ? Math.Max(Bounds.Width, Bounds.Height) : IconSize);

        ResvgImage? image;
        if (_hasInstanceCache &&
            _cachedKey == key &&
            _cachedSizeHint == sizeHint &&
            _cachedIsDark == isDark &&
            _cachedIsSelected == IsSelected &&
            _cachedStrokeColor == strokeColor &&
            _cachedTintColor == tintColor)
        {
            image = _cachedImage;
        }
        else
        {
            if (key.IsInlineSvg)
            {
                image = GetOrCreateInlineImage(key, isDark, strokeColor, tintColor);
            }
            else
            {
                var hasStroke = strokeColor.HasValue && tintColor is null;
                var uri = key.ResolveUri(isDark, sizeHint, IsSelected, hasStroke);
                image = GetOrCreateAssetImage(uri, strokeColor, tintColor);
            }

            _hasInstanceCache = true;
            _cachedKey = key;
            _cachedSizeHint = sizeHint;
            _cachedIsDark = isDark;
            _cachedIsSelected = IsSelected;
            _cachedStrokeColor = strokeColor;
            _cachedTintColor = tintColor;
            _cachedImage = image;
        }

        if (image is null)
        {
            return;
        }

        var rect = ComputeUniformRect(Bounds.Size, image.Size);
        DrawWithOptionalBadge(context, rect, () => context.DrawImage(image, rect));
    }

    private static Rect ComputeUniformRect(Size bounds, Size sourceSize)
    {
        if (sourceSize.Width <= 0 || sourceSize.Height <= 0)
        {
            var side = Math.Min(bounds.Width, bounds.Height);
            return new Rect((bounds.Width - side) * 0.5, (bounds.Height - side) * 0.5, side, side);
        }

        var scale = Math.Min(bounds.Width / sourceSize.Width, bounds.Height / sourceSize.Height);
        var width = sourceSize.Width * scale;
        var height = sourceSize.Height * scale;
        return new Rect((bounds.Width - width) * 0.5, (bounds.Height - height) * 0.5, width, height);
    }

    private void DrawWithOptionalBadge(DrawingContext context, Rect rect, Action drawIcon)
    {
        if (BadgeBrush is { } badgeBrush)
        {
            var minDim = Math.Min(rect.Width, rect.Height);
            var cx = rect.X + (rect.Width * (16.5 / 20.0));
            var cy = rect.Y + (rect.Height * (3.5 / 20.0));
            var r = minDim * (3.5 / 20.0);
            var holeR = r + (minDim * (1.5 / 20.0));
            var holeRect = new Rect(cx - holeR, cy - holeR, holeR * 2.0, holeR * 2.0);
            var clipGeometry = new CombinedGeometry(
                GeometryCombineMode.Exclude,
                new RectangleGeometry(rect),
                new EllipseGeometry(holeRect));

            using (context.PushGeometryClip(clipGeometry))
            {
                drawIcon();
            }

            context.DrawEllipse(badgeBrush, null, new Point(cx, cy), r, r);
        }
        else
        {
            drawIcon();
        }
    }

    private static ResvgImage? GetOrCreateInlineImage(IconKey key, bool isDark, Color? strokeColor, Color? tintColor)
    {
        var useDark = isDark && key.InlineDarkSvg is not null;
        var id = useDark ? key.DarkPath ?? key.Path : key.Path;
        var strokePart = strokeColor.HasValue ? $"S{strokeColor.Value.ToUInt32():X8}" : "S_";
        var tintPart = tintColor.HasValue ? $"T{tintColor.Value.ToUInt32():X8}" : "T_";
        var cacheKey = $"{id}|{(useDark ? 'D' : 'L')}|{strokePart}|{tintPart}";

        return ImageCache.GetOrAdd(cacheKey, _ =>
        {
            var svgText = useDark ? key.InlineDarkSvg! : key.InlineSvg!;
            return BuildSvgImage(svgText, allowStrokePatch: true, strokeColor, tintColor);
        });
    }

    private static ResvgImage? GetOrCreateAssetImage(Uri uri, Color? strokeColor, Color? tintColor)
    {
        var strokePart = strokeColor.HasValue ? $"S{strokeColor.Value.ToUInt32():X8}" : "S_";
        var tintPart = tintColor.HasValue ? $"T{tintColor.Value.ToUInt32():X8}" : "T_";
        var cacheKey = $"{uri}|{strokePart}|{tintPart}";
        return ImageCache.GetOrAdd(cacheKey, _ =>
        {
            if (!AssetLoader.Exists(uri))
            {
                return null;
            }

            using var stream = AssetLoader.Open(uri);
            using var reader = new StreamReader(stream);
            var svgText = reader.ReadToEnd();
            var allowStrokePatch = !uri.AbsolutePath.Contains("_stroke", StringComparison.Ordinal);
            return BuildSvgImage(svgText, allowStrokePatch, strokeColor, tintColor);
        });
    }

    private static ResvgImage? BuildSvgImage(string svgText, bool allowStrokePatch, Color? strokeColor, Color? tintColor)
    {
        if (tintColor is { } tint)
        {
            svgText = SvgPalettePatcher.ApplyTint(svgText, tint);
        }
        else if (strokeColor is { } stroke && allowStrokePatch)
        {
            svgText = SvgPalettePatcher.ApplyStrokePalette(svgText, stroke);
        }

        return ResvgImage.TryLoad(svgText);
    }
}
