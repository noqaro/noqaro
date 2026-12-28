using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.VisualTree;
using Noqaro.Jewel.Primitives;

namespace Noqaro.Jewel.Controls;

public enum GotItVariant
{
    Default,
    Tour,
}

public enum GotItHighlightMode
{
    Auto,
    None,
    Ring,
    Pulse,
    Spotlight,
}

public enum GotItCloseReason
{
    Acknowledged,
    SecondaryAction,
    TargetClicked,
    Dismissed,
    Timeout,
}

public sealed class GotItClosedEventArgs(GotItCloseReason reason) : EventArgs
{
    public GotItCloseReason Reason { get; } = reason;
}

public static class GotItAssist
{
    public static readonly AttachedProperty<CornerRadius?> HighlightCornerRadiusProperty =
        AvaloniaProperty.RegisterAttached<Control, CornerRadius?>("HighlightCornerRadius", typeof(GotItAssist));

    public static readonly AttachedProperty<Thickness> HighlightPaddingProperty =
        AvaloniaProperty.RegisterAttached<Control, Thickness>("HighlightPadding", typeof(GotItAssist), new Thickness(3));

    public static CornerRadius? GetHighlightCornerRadius(Control element) =>
        element.GetValue(HighlightCornerRadiusProperty);

    public static void SetHighlightCornerRadius(Control element, CornerRadius? value) =>
        element.SetValue(HighlightCornerRadiusProperty, value);

    public static Thickness GetHighlightPadding(Control element) =>
        element.GetValue(HighlightPaddingProperty);

    public static void SetHighlightPadding(Control element, Thickness value) =>
        element.SetValue(HighlightPaddingProperty, value);

    internal static double ResolveBaseCornerRadius(Control target)
    {
        if (GetHighlightCornerRadius(target) is { } explicitRadius)
        {
            return explicitRadius.TopLeft;
        }

        if (target is Border border && border.CornerRadius != default)
        {
            return border.CornerRadius.TopLeft;
        }

        if (target is JewelBorder jewelBorder && jewelBorder.CornerRadius != default)
        {
            return jewelBorder.CornerRadius.TopLeft;
        }

        if (target is TemplatedControl templated && templated.CornerRadius != default)
        {
            return templated.CornerRadius.TopLeft;
        }

        foreach (var child in target.GetVisualChildren())
        {
            if (child is Border childBorder && childBorder.CornerRadius != default)
            {
                return childBorder.CornerRadius.TopLeft;
            }

            if (child is JewelBorder childJewelBorder && childJewelBorder.CornerRadius != default)
            {
                return childJewelBorder.CornerRadius.TopLeft;
            }
        }

        return 4.0;
    }

    internal static double ComputeConcentricRadius(double innerRadius, double expand)
    {
        if (innerRadius >= 500)
        {
            return 999.0;
        }

        return Math.Max(0, innerRadius + expand);
    }
}
