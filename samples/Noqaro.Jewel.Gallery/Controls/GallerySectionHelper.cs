using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Noqaro.Jewel.Controls;

namespace Noqaro.Jewel.Gallery.Controls;

public static class GallerySectionHelper
{
    public static StackPanel PageStack(params Control[] sections)
    {
        var stack = new StackPanel { Spacing = 20 };
        foreach (var section in sections)
        {
            stack.Children.Add(section);
        }

        return stack;
    }

    public static StackPanel Section(string title, Control body, object? rightContent = null) =>
        new()
        {
            Spacing = 10,
            Children =
            {
                new GroupHeader
                {
                    Text = title,
                    RightContent = rightContent,
                },
                body,
            },
        };

    public static WrapPanel WrapRow(params Control[] items)
    {
        var wrap = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            ItemSpacing = 12,
            LineSpacing = 12,
        };

        foreach (var item in items)
        {
            wrap.Children.Add(item);
        }

        return wrap;
    }

    public static StackPanel Labeled(string label, Control control) =>
        new()
        {
            Spacing = 5,
            Children =
            {
                new TextBlock
                {
                    Text = label,
                    Classes = { "medium", "info" },
                },
                control,
            },
        };

    public static Border SurfaceCard(Control child, Thickness? padding = null)
    {
        var border = new Border
        {
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Padding = padding ?? new Thickness(14),
            ClipToBounds = true,
            Child = child,
        };
        border[!Border.BackgroundProperty] = border.GetResourceObservable("JewelLayer2BackgroundBrush").ToBinding();
        border[!Border.BorderBrushProperty] = border.GetResourceObservable("JewelSubtleSeparatorBrush").ToBinding();
        return border;
    }

    public static Border PanelFrame(Control child, Thickness? padding = null)
    {
        var border = new Border
        {
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Padding = padding ?? default,
            ClipToBounds = true,
            Child = child,
        };
        border[!Border.BackgroundProperty] = border.GetResourceObservable("JewelPanelBackgroundBrush").ToBinding();
        border[!Border.BorderBrushProperty] = border.GetResourceObservable("JewelDividerBrush").ToBinding();
        return border;
    }
}
