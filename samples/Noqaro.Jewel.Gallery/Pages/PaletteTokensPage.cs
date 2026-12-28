using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Noqaro.Jewel.Gallery.Controls;
using Noqaro.Jewel.Primitives;

namespace Noqaro.Jewel.Gallery.Pages;

public sealed class PaletteTokensPage : GalleryPageView
{
    public PaletteTokensPage()
        : base(
            "Palette & Tokens",
            "Foundation",
            "IntUI 调色板、三层表面画刷与 JewelBorder 同心轮廓原语。",
            BuildPlayground(),
            DocsMarkdown)
    {
    }

    private static Control BuildPlayground()
    {
        var grayRamp = CreateSwatchRow("Gray 1..14", Enumerable.Range(1, 14).Select(i => $"JewelGray{i}"));
        var blueRamp = CreateSwatchRow("Blue 1..13", Enumerable.Range(1, 13).Select(i => $"JewelBlue{i}"));
        var semanticRamp = CreateSwatchRow(
            "Green / Yellow / Red",
            ["JewelGreen1", "JewelGreen4", "JewelGreen6", "JewelGreen9", "JewelYellow1", "JewelYellow4", "JewelYellow6", "JewelRed1", "JewelRed4", "JewelRed7", "JewelRed9"]);

        var layerDemo = CreateLayerCard("JewelLayer0BackgroundBrush", "Layer 0 (底板)",
            CreateLayerCard("JewelLayer1BackgroundBrush", "Layer 1 (侧栏 / 面板)",
                CreateLayerCard("JewelLayer2BackgroundBrush", "Layer 2 (卡片 / Island)", null)));

        var radiusSlider = new Slider { Minimum = 0, Maximum = 18, Value = 6, Width = 160 };
        var expandSlider = new Slider { Minimum = 0, Maximum = 3, Value = 1.5, TickFrequency = 0.5, IsSnapToTickEnabled = true, Width = 160 };
        var hideInnerToggle = new CheckBox { Content = "HideBorderWhenOutlined", IsChecked = false };

        var demoBorder = new JewelBorder
        {
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            OutlineThickness = 2,
            OutlineExpand = 1.5,
            HideBorderWhenOutlined = false,
            Padding = new Thickness(16, 8),
            HorizontalAlignment = HorizontalAlignment.Left,
            Child = new TextBlock { Text = "JewelBorder", FontWeight = FontWeight.SemiBold },
        };
        demoBorder[!JewelBorder.BackgroundProperty] = demoBorder.GetResourceObservable("JewelDefaultButtonBackgroundBrush").ToBinding();
        demoBorder[!JewelBorder.BorderBrushProperty] = demoBorder.GetResourceObservable("JewelDefaultButtonBorderFocusedBrush").ToBinding();
        demoBorder[!JewelBorder.OutlineBrushProperty] = demoBorder.GetResourceObservable("JewelOutlineFocusedBrush").ToBinding();
        demoBorder[!TextElement.ForegroundProperty] = demoBorder.GetResourceObservable("JewelDefaultButtonForegroundBrush").ToBinding();

        radiusSlider.PropertyChanged += (_, e) =>
        {
            if (e.Property == RangeBase.ValueProperty)
            {
                demoBorder.CornerRadius = new CornerRadius(radiusSlider.Value);
            }
        };
        expandSlider.PropertyChanged += (_, e) =>
        {
            if (e.Property == RangeBase.ValueProperty)
            {
                demoBorder.OutlineExpand = expandSlider.Value;
            }
        };
        hideInnerToggle.IsCheckedChanged += (_, _) => demoBorder.HideBorderWhenOutlined = hideInnerToggle.IsChecked == true;

        var jewelBorderPanel = new StackPanel
        {
            Spacing = 12,
            Children =
            {
                GallerySectionHelper.WrapRow(
                    GallerySectionHelper.Labeled("CornerRadius", radiusSlider),
                    GallerySectionHelper.Labeled("OutlineExpand", expandSlider),
                    hideInnerToggle),
                new Border { Padding = new Thickness(4), Child = demoBorder },
            },
        };

        return GallerySectionHelper.PageStack(
            GallerySectionHelper.Section("调色板", new StackPanel { Spacing = 10, Children = { grayRamp, blueRamp, semanticRamp } }),
            GallerySectionHelper.Section("表面层级", layerDemo),
            GallerySectionHelper.Section("同心轮廓", jewelBorderPanel));
    }

    private static Control CreateSwatchRow(string label, IEnumerable<string> keys)
    {
        var strip = new WrapPanel { ItemSpacing = 4, LineSpacing = 4 };
        foreach (var key in keys)
        {
            var swatch = new Border
            {
                Width = 24,
                Height = 24,
                CornerRadius = new CornerRadius(4),
                BorderThickness = new Thickness(1),
            };
            swatch[!Border.BorderBrushProperty] = swatch.GetResourceObservable("JewelSubtleSeparatorBrush").ToBinding();
            swatch.AttachedToVisualTree += (_, _) => UpdateSwatch(swatch, key);
            swatch.ActualThemeVariantChanged += (_, _) => UpdateSwatch(swatch, key);
            ToolTip.SetTip(swatch, key);
            strip.Children.Add(swatch);
        }

        return GallerySectionHelper.Labeled(label, strip);
    }

    private static void UpdateSwatch(Border border, string key)
    {
        if (border.TryFindResource(key, border.ActualThemeVariant, out var val) && val is Color c)
        {
            border.Background = new SolidColorBrush(c);
        }
    }

    private static Border CreateLayerCard(string brushKey, string label, Control? nested)
    {
        var panel = new StackPanel
        {
            Spacing = 8,
            Children = { new TextBlock { Text = $"{label} — {brushKey}", Classes = { "medium" } } },
        };
        if (nested is not null)
        {
            panel.Children.Add(nested);
        }

        var border = new Border
        {
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12),
            Child = panel,
        };
        border[!Border.BackgroundProperty] = border.GetResourceObservable(brushKey).ToBinding();
        border[!Border.BorderBrushProperty] = border.GetResourceObservable("JewelSubtleSeparatorBrush").ToBinding();
        return border;
    }

    private const string DocsMarkdown = """
        ### 核心表面与分割令牌

        | 资源键 | 用途 |
        | :--- | :--- |
        | `JewelPanelBackgroundBrush` | 窗口与主面板背景 |
        | `JewelLayer0/1/2BackgroundBrush` | 底板 / 侧栏 / 悬浮卡片分层背景 |
        | `JewelDividerBrush` | 窗格主分割线 (`SplitLayout`、顶栏底线) |
        | `JewelSubtleSeparatorBrush` | 卡片内弱分割线 (`Separator`、`GroupHeader`) |

        ### `JewelBorder` 用法

        ```xaml
        <jewel:JewelBorder Background="{DynamicResource JewelLayer2BackgroundBrush}"
                           BorderBrush="{DynamicResource JewelSubtleSeparatorBrush}"
                           BorderThickness="1"
                           CornerRadius="8"
                           OutlineBrush="{DynamicResource JewelOutlineFocusedBrush}"
                           OutlineThickness="2"
                           OutlineExpand="1.5"
                           Padding="12">
            <TextBlock Text="Card Content" />
        </jewel:JewelBorder>
        ```
        """;
}
