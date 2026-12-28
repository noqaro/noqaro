using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Rendering;

namespace Noqaro.Jewel.Primitives;

public class BalloonBorder : Decorator, ICustomHitTest
{
    public static readonly StyledProperty<IBrush?> BackgroundProperty =
        Border.BackgroundProperty.AddOwner<BalloonBorder>();

    public static readonly StyledProperty<IBrush?> BorderBrushProperty =
        Border.BorderBrushProperty.AddOwner<BalloonBorder>();

    public static readonly StyledProperty<double> StrokeThicknessProperty =
        AvaloniaProperty.Register<BalloonBorder, double>(nameof(StrokeThickness), 1.0);

    public static readonly StyledProperty<CornerRadius> CornerRadiusProperty =
        Border.CornerRadiusProperty.AddOwner<BalloonBorder>(new StyledPropertyMetadata<CornerRadius>(new CornerRadius(8)));

    public static readonly StyledProperty<BalloonDirection> ArrowDirectionProperty =
        AvaloniaProperty.Register<BalloonBorder, BalloonDirection>(nameof(ArrowDirection), BalloonDirection.Top);

    public static readonly StyledProperty<double> ArrowDepthProperty =
        AvaloniaProperty.Register<BalloonBorder, double>(nameof(ArrowDepth), 8.0);

    public static readonly StyledProperty<double> ArrowSpanProperty =
        AvaloniaProperty.Register<BalloonBorder, double>(nameof(ArrowSpan), 14.0);

    public static readonly StyledProperty<double> ArrowAlignmentRatioProperty =
        AvaloniaProperty.Register<BalloonBorder, double>(nameof(ArrowAlignmentRatio), 0.5);

    public static readonly StyledProperty<double> ArrowOffsetProperty =
        AvaloniaProperty.Register<BalloonBorder, double>(nameof(ArrowOffset), 0.0);

    public static readonly StyledProperty<BoxShadows> BoxShadowProperty =
        Border.BoxShadowProperty.AddOwner<BalloonBorder>();

    static BalloonBorder()
    {
        AffectsRender<BalloonBorder>(
            BackgroundProperty,
            BorderBrushProperty,
            StrokeThicknessProperty,
            CornerRadiusProperty,
            ArrowDirectionProperty,
            ArrowDepthProperty,
            ArrowSpanProperty,
            ArrowAlignmentRatioProperty,
            ArrowOffsetProperty,
            BoxShadowProperty);

        AffectsMeasure<BalloonBorder>(
            ArrowDirectionProperty,
            ArrowDepthProperty,
            StrokeThicknessProperty,
            PaddingProperty);
    }

    public IBrush? Background
    {
        get => GetValue(BackgroundProperty);
        set => SetValue(BackgroundProperty, value);
    }

    public IBrush? BorderBrush
    {
        get => GetValue(BorderBrushProperty);
        set => SetValue(BorderBrushProperty, value);
    }

    public double StrokeThickness
    {
        get => GetValue(StrokeThicknessProperty);
        set => SetValue(StrokeThicknessProperty, value);
    }

    public CornerRadius CornerRadius
    {
        get => GetValue(CornerRadiusProperty);
        set => SetValue(CornerRadiusProperty, value);
    }

    public BalloonDirection ArrowDirection
    {
        get => GetValue(ArrowDirectionProperty);
        set => SetValue(ArrowDirectionProperty, value);
    }

    public double ArrowDepth
    {
        get => GetValue(ArrowDepthProperty);
        set => SetValue(ArrowDepthProperty, value);
    }

    public double ArrowSpan
    {
        get => GetValue(ArrowSpanProperty);
        set => SetValue(ArrowSpanProperty, value);
    }

    public double ArrowAlignmentRatio
    {
        get => GetValue(ArrowAlignmentRatioProperty);
        set => SetValue(ArrowAlignmentRatioProperty, value);
    }

    public double ArrowOffset
    {
        get => GetValue(ArrowOffsetProperty);
        set => SetValue(ArrowOffsetProperty, value);
    }

    public BoxShadows BoxShadow
    {
        get => GetValue(BoxShadowProperty);
        set => SetValue(BoxShadowProperty, value);
    }

    public bool HitTest(Point point) =>
        new Rect(Bounds.Size).Deflate(GetArrowMargin()).Contains(point);

    protected override Size MeasureOverride(Size availableSize)
    {
        var inset = GetTotalInset();
        var childAvailable = availableSize.Deflate(inset);
        if (Child is { } child)
        {
            child.Measure(childAvailable);
            return child.DesiredSize.Inflate(inset);
        }

        return new Size(inset.Left + inset.Right, inset.Top + inset.Bottom);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var inset = GetTotalInset();
        Child?.Arrange(new Rect(finalSize).Deflate(inset));
        return finalSize;
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        if (Bounds.Width <= 0 || Bounds.Height <= 0)
        {
            return;
        }

        var totalRect = new Rect(Bounds.Size);
        if (BoxShadow.Count > 0)
        {
            var halfStroke = Math.Max(0, StrokeThickness) * 0.5;
            var body = totalRect.Deflate(GetArrowMargin()).Deflate(halfStroke);
            var r = Math.Max(0, Math.Min(CornerRadius.TopLeft, Math.Min(body.Width * 0.5, body.Height * 0.5)));
            if (body.Width > 0 && body.Height > 0)
            {
                context.DrawRectangle(Brushes.Transparent, null, new RoundedRect(body, new CornerRadius(r)), BoxShadow);
            }
        }

        var geometry = BuildBalloonGeometry(totalRect);
        var pen = BorderBrush is { } brush && StrokeThickness > 0
            ? new Pen(brush, StrokeThickness, lineJoin: PenLineJoin.Round)
            : null;

        context.DrawGeometry(Background, pen, geometry);
    }

    private Thickness GetArrowMargin()
    {
        var d = Math.Max(0, ArrowDepth);
        return ArrowDirection switch
        {
            BalloonDirection.Top => new Thickness(0, d, 0, 0),
            BalloonDirection.Bottom => new Thickness(0, 0, 0, d),
            BalloonDirection.Left => new Thickness(d, 0, 0, 0),
            BalloonDirection.Right => new Thickness(0, 0, d, 0),
            _ => default,
        };
    }

    private Thickness GetTotalInset()
    {
        var arrow = GetArrowMargin();
        var s = Math.Max(0, StrokeThickness);
        var p = Padding;
        return new Thickness(
            arrow.Left + s + p.Left,
            arrow.Top + s + p.Top,
            arrow.Right + s + p.Right,
            arrow.Bottom + s + p.Bottom);
    }

    private StreamGeometry BuildBalloonGeometry(Rect totalRect)
    {
        var halfStroke = Math.Max(0, StrokeThickness) * 0.5;
        var arrow = GetArrowMargin();
        var body = totalRect.Deflate(arrow).Deflate(halfStroke);
        var r = Math.Max(0, Math.Min(CornerRadius.TopLeft, Math.Min(body.Width * 0.5, body.Height * 0.5)));
        var halfSpan = Math.Max(2, ArrowSpan * 0.5);
        var ratio = Math.Clamp(ArrowAlignmentRatio, 0.0, 1.0);

        var left = body.Left;
        var top = body.Top;
        var right = body.Right;
        var bottom = body.Bottom;

        var minX = left + r + halfSpan;
        var maxX = Math.Max(minX, right - r - halfSpan);
        var cx = Math.Clamp(left + (body.Width * ratio) + ArrowOffset, minX, maxX);

        var minY = top + r + halfSpan;
        var maxY = Math.Max(minY, bottom - r - halfSpan);
        var cy = Math.Clamp(top + (body.Height * ratio) + ArrowOffset, minY, maxY);

        var geo = new StreamGeometry();
        using var ctx = geo.Open();
        ctx.BeginFigure(new Point(left + r, top), isFilled: true);

        if (ArrowDirection == BalloonDirection.Top && body.Width >= (r + halfSpan) * 2)
        {
            ctx.LineTo(new Point(cx - halfSpan, top));
            ctx.LineTo(new Point(cx, top - ArrowDepth));
            ctx.LineTo(new Point(cx + halfSpan, top));
        }

        ctx.LineTo(new Point(right - r, top));
        if (r > 0)
        {
            ctx.ArcTo(new Point(right, top + r), new Size(r, r), 0, false, SweepDirection.Clockwise);
        }

        if (ArrowDirection == BalloonDirection.Right && body.Height >= (r + halfSpan) * 2)
        {
            ctx.LineTo(new Point(right, cy - halfSpan));
            ctx.LineTo(new Point(right + ArrowDepth, cy));
            ctx.LineTo(new Point(right, cy + halfSpan));
        }

        ctx.LineTo(new Point(right, bottom - r));
        if (r > 0)
        {
            ctx.ArcTo(new Point(right - r, bottom), new Size(r, r), 0, false, SweepDirection.Clockwise);
        }

        if (ArrowDirection == BalloonDirection.Bottom && body.Width >= (r + halfSpan) * 2)
        {
            ctx.LineTo(new Point(cx + halfSpan, bottom));
            ctx.LineTo(new Point(cx, bottom + ArrowDepth));
            ctx.LineTo(new Point(cx - halfSpan, bottom));
        }

        ctx.LineTo(new Point(left + r, bottom));
        if (r > 0)
        {
            ctx.ArcTo(new Point(left, bottom - r), new Size(r, r), 0, false, SweepDirection.Clockwise);
        }

        if (ArrowDirection == BalloonDirection.Left && body.Height >= (r + halfSpan) * 2)
        {
            ctx.LineTo(new Point(left, cy + halfSpan));
            ctx.LineTo(new Point(left - ArrowDepth, cy));
            ctx.LineTo(new Point(left, cy - halfSpan));
        }

        ctx.LineTo(new Point(left, top + r));
        if (r > 0)
        {
            ctx.ArcTo(new Point(left + r, top), new Size(r, r), 0, false, SweepDirection.Clockwise);
        }

        ctx.EndFigure(isClosed: true);
        return geo;
    }
}
