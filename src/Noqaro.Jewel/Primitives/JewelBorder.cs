using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace Noqaro.Jewel.Primitives;

public class JewelBorder : Decorator
{
    private JewelOutlineAdorner? _outlineAdorner;
    public static readonly StyledProperty<IBrush?> BackgroundProperty =
        Border.BackgroundProperty.AddOwner<JewelBorder>();

    public static readonly StyledProperty<IBrush?> BorderBrushProperty =
        Border.BorderBrushProperty.AddOwner<JewelBorder>();

    public static readonly StyledProperty<Thickness> BorderThicknessProperty =
        Border.BorderThicknessProperty.AddOwner<JewelBorder>();

    public static readonly StyledProperty<CornerRadius> CornerRadiusProperty =
        Border.CornerRadiusProperty.AddOwner<JewelBorder>();

    public static readonly StyledProperty<BoxShadows> BoxShadowProperty =
        Border.BoxShadowProperty.AddOwner<JewelBorder>();

    public static readonly StyledProperty<IBrush?> OutlineBrushProperty =
        AvaloniaProperty.Register<JewelBorder, IBrush?>(nameof(OutlineBrush));

    public static readonly StyledProperty<double> OutlineThicknessProperty =
        AvaloniaProperty.Register<JewelBorder, double>(nameof(OutlineThickness), 2.0);

    public static readonly StyledProperty<double> OutlineExpandProperty =
        AvaloniaProperty.Register<JewelBorder, double>(nameof(OutlineExpand), 0.0);

    public static readonly StyledProperty<bool> HideBorderWhenOutlinedProperty =
        AvaloniaProperty.Register<JewelBorder, bool>(nameof(HideBorderWhenOutlined), true);

    static JewelBorder()
    {
        AffectsMeasure<JewelBorder>(BorderThicknessProperty, PaddingProperty);
        AffectsRender<JewelBorder>(
            BackgroundProperty,
            BorderBrushProperty,
            BorderThicknessProperty,
            CornerRadiusProperty,
            BoxShadowProperty,
            OutlineBrushProperty,
            OutlineThicknessProperty,
            OutlineExpandProperty,
            HideBorderWhenOutlinedProperty);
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

    public Thickness BorderThickness
    {
        get => GetValue(BorderThicknessProperty);
        set => SetValue(BorderThicknessProperty, value);
    }

    public CornerRadius CornerRadius
    {
        get => GetValue(CornerRadiusProperty);
        set => SetValue(CornerRadiusProperty, value);
    }

    public BoxShadows BoxShadow
    {
        get => GetValue(BoxShadowProperty);
        set => SetValue(BoxShadowProperty, value);
    }

    public IBrush? OutlineBrush
    {
        get => GetValue(OutlineBrushProperty);
        set => SetValue(OutlineBrushProperty, value);
    }

    public double OutlineThickness
    {
        get => GetValue(OutlineThicknessProperty);
        set => SetValue(OutlineThicknessProperty, value);
    }

    public double OutlineExpand
    {
        get => GetValue(OutlineExpandProperty);
        set => SetValue(OutlineExpandProperty, value);
    }

    public bool HideBorderWhenOutlined
    {
        get => GetValue(HideBorderWhenOutlinedProperty);
        set => SetValue(HideBorderWhenOutlinedProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var inset = GetLayoutInset();
        if (Child is { } child)
        {
            child.Measure(availableSize.Deflate(inset));
            return child.DesiredSize.Inflate(inset);
        }

        return new Size(inset.Left + inset.Right, inset.Top + inset.Bottom);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        Child?.Arrange(new Rect(finalSize).Deflate(GetLayoutInset()));
        _outlineAdorner?.InvalidateVisual();
        return finalSize;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        var prop = change.Property;
        if (prop == OutlineBrushProperty ||
            prop == OutlineThicknessProperty ||
            prop == OutlineExpandProperty)
        {
            SyncOutlineAdorner();
        }
        else if (prop == CornerRadiusProperty)
        {
            _outlineAdorner?.InvalidateVisual();
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        SyncOutlineAdorner();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (AdornerLayer.GetAdorner(this) is not null)
            AdornerLayer.SetAdorner(this, null);
        base.OnDetachedFromVisualTree(e);
    }

    private bool RequiresOutsetAdorner =>
        OutlineBrush is not null &&
        OutlineThickness > 0 &&
        OutlineExpand + (OutlineThickness * 0.5) > 0;

    private void SyncOutlineAdorner()
    {
        if (RequiresOutsetAdorner && this.IsAttachedToVisualTree())
        {
            _outlineAdorner ??= new JewelOutlineAdorner(this);
            if (!ReferenceEquals(AdornerLayer.GetAdorner(this), _outlineAdorner))
                AdornerLayer.SetAdorner(this, _outlineAdorner);

            _outlineAdorner.SyncFromOwner();
            _outlineAdorner.InvalidateVisual();
        }
        else if (AdornerLayer.GetAdorner(this) is not null)
        {
            AdornerLayer.SetAdorner(this, null);
        }
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var bounds = new Rect(Bounds.Size);
        if (bounds.Width <= 0 || bounds.Height <= 0)
        {
            return;
        }

        var cr = CornerRadius;
        var bt = BorderThickness;
        var hasBorder = bt.Left > 0 || bt.Top > 0 || bt.Right > 0 || bt.Bottom > 0;
        var hasOutline = OutlineBrush is not null && OutlineThickness > 0;
        var drawInnerBorder = BorderBrush is not null && hasBorder && !(hasOutline && HideBorderWhenOutlined);

        var bg = Background;
        if (bg is not null || BoxShadow.Count > 0)
        {
            var leftInset = drawInnerBorder && bt.Left > 0 ? bt.Left * 0.5 : 0.0;
            var topInset = drawInnerBorder && bt.Top > 0 ? bt.Top * 0.5 : 0.0;
            var rightInset = drawInnerBorder && bt.Right > 0 ? bt.Right * 0.5 : 0.0;
            var bottomInset = drawInnerBorder && bt.Bottom > 0 ? bt.Bottom * 0.5 : 0.0;

            var fillRect = new Rect(
                bounds.X + leftInset,
                bounds.Y + topInset,
                Math.Max(0, bounds.Width - leftInset - rightInset),
                Math.Max(0, bounds.Height - topInset - bottomInset));

            if (fillRect.Width > 0 && fillRect.Height > 0)
            {
                var fillRadii = new CornerRadius(
                    Math.Max(0, cr.TopLeft - Math.Max(leftInset, topInset)),
                    Math.Max(0, cr.TopRight - Math.Max(rightInset, topInset)),
                    Math.Max(0, cr.BottomRight - Math.Max(rightInset, bottomInset)),
                    Math.Max(0, cr.BottomLeft - Math.Max(leftInset, bottomInset)));
                context.DrawRectangle(bg, null, new RoundedRect(fillRect, fillRadii), BoxShadow);
            }
        }

        if (drawInnerBorder && BorderBrush is { } borderBrush)
        {
            if (bt.IsUniform)
            {
                var uniformBorder = Math.Max(0, bt.Left);
                var half = uniformBorder * 0.5;
                var strokeRect = bounds.Deflate(half);
                if (strokeRect.Width > 0 && strokeRect.Height > 0)
                {
                    var pen = new Pen(borderBrush, uniformBorder);
                    context.DrawRectangle(null, pen, new RoundedRect(strokeRect, AdjustRadii(cr, -half)));
                }
            }
            else
            {
                DrawNonUniformBorder(context, bounds, bt, borderBrush);
            }
        }

        if (hasOutline && _outlineAdorner?.GetVisualParent() is null && OutlineBrush is { } outlineBrush)
        {
            var expand = OutlineExpand;
            var outlineRect = expand >= 0 ? bounds.Inflate(expand) : bounds.Deflate(-expand);
            if (outlineRect.Width > 0 && outlineRect.Height > 0)
            {
                var outlinePen = new Pen(outlineBrush, OutlineThickness);
                context.DrawRectangle(null, outlinePen, new RoundedRect(outlineRect, AdjustRadii(cr, expand)));
            }
        }
    }

    private Thickness GetLayoutInset()
    {
        var bt = BorderThickness;
        var p = Padding;
        return new Thickness(bt.Left + p.Left, bt.Top + p.Top, bt.Right + p.Right, bt.Bottom + p.Bottom);
    }

    internal static CornerRadius AdjustRadii(CornerRadius radii, double delta) =>
        new(
            Math.Max(0, radii.TopLeft + delta),
            Math.Max(0, radii.TopRight + delta),
            Math.Max(0, radii.BottomRight + delta),
            Math.Max(0, radii.BottomLeft + delta));

    private static void DrawNonUniformBorder(DrawingContext context, Rect bounds, Thickness bt, IBrush brush)
    {
        var top = Math.Max(0, bt.Top);
        var bottom = Math.Max(0, bt.Bottom);
        var left = Math.Max(0, bt.Left);
        var right = Math.Max(0, bt.Right);

        if (top > 0)
        {
            context.FillRectangle(brush, new Rect(bounds.Left, bounds.Top, bounds.Width, Math.Min(top, bounds.Height)));
        }

        if (bottom > 0 && bounds.Height > top)
        {
            var bottomHeight = Math.Min(bottom, bounds.Height - top);
            context.FillRectangle(brush, new Rect(bounds.Left, bounds.Bottom - bottomHeight, bounds.Width, bottomHeight));
        }

        var sideY = bounds.Top + top;
        var sideHeight = Math.Max(0, bounds.Height - top - bottom);
        if (sideHeight > 0)
        {
            if (left > 0)
            {
                context.FillRectangle(brush, new Rect(bounds.Left, sideY, Math.Min(left, bounds.Width), sideHeight));
            }

            if (right > 0 && bounds.Width > left)
            {
                var rightWidth = Math.Min(right, bounds.Width - left);
                context.FillRectangle(brush, new Rect(bounds.Right - rightWidth, sideY, rightWidth, sideHeight));
            }
        }
    }
}
