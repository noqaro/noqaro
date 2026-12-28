using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace Noqaro.Jewel.Primitives;

/// <summary>
/// Renders <see cref="JewelBorder"/> outset focus and validation outlines on the enclosing
/// <see cref="AdornerLayer"/> so outer rings are never clipped by control bounds or sibling Z-order.
/// </summary>
internal sealed class JewelOutlineAdorner : Control
{
    private static readonly HashSet<JewelOutlineAdorner> ActiveAdorners = [];

    private readonly JewelBorder _owner;

    static JewelOutlineAdorner()
    {
        ClipToBoundsProperty.OverrideDefaultValue<JewelOutlineAdorner>(false);
        IsVisibleProperty.Changed.AddClassHandler<Visual>(static (sender, _) =>
        {
            if (sender is not JewelOutlineAdorner)
                SyncAllActive();
        });
        OpacityProperty.Changed.AddClassHandler<Visual>(static (sender, _) =>
        {
            if (sender is not JewelOutlineAdorner)
                SyncAllActive();
        });
    }

    public JewelOutlineAdorner(JewelBorder owner)
    {
        _owner = owner;
        IsHitTestVisible = false;
        Focusable = false;
    }

    private static void SyncAllActive()
    {
        if (ActiveAdorners.Count == 0)
            return;

        foreach (var adorner in ActiveAdorners)
            adorner.SyncFromOwner();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        ActiveAdorners.Add(this);
        SyncFromOwner();
        _owner.InvalidateVisual();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        ActiveAdorners.Remove(this);
        base.OnDetachedFromVisualTree(e);
        _owner.InvalidateVisual();
    }

    public void SyncFromOwner()
    {
        var effectivelyVisible = _owner.IsEffectivelyVisible;
        if (IsVisible != effectivelyVisible)
            IsVisible = effectivelyVisible;

        if (!effectivelyVisible)
            return;

        var sharedRoot = (this.GetVisualParent() as AdornerLayer)?.GetVisualParent();
        var opacity = 1.0;
        Visual? current = _owner;
        while (current is not null && !ReferenceEquals(current, sharedRoot))
        {
            opacity *= current.Opacity;
            current = current.GetVisualParent();
        }

        if (Math.Abs(Opacity - opacity) > 0.001)
            Opacity = opacity;
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);

        if (_owner.OutlineBrush is not { } outlineBrush)
            return;

        var thickness = _owner.OutlineThickness;
        if (thickness <= 0)
            return;

        var bounds = new Rect(Bounds.Size);
        if (bounds.Width <= 0 || bounds.Height <= 0)
            return;

        var expand = _owner.OutlineExpand;
        var outlineRect = expand >= 0 ? bounds.Inflate(expand) : bounds.Deflate(-expand);
        if (outlineRect.Width <= 0 || outlineRect.Height <= 0)
            return;

        var pen = new Pen(outlineBrush, thickness);
        context.DrawRectangle(null, pen, new RoundedRect(outlineRect, JewelBorder.AdjustRadii(_owner.CornerRadius, expand)));
    }
}
