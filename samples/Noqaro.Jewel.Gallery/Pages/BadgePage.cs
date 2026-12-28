using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Noqaro.Jewel.Controls;
using Noqaro.Jewel.Gallery.Controls;

namespace Noqaro.Jewel.Gallery.Pages;

public sealed class BadgePage : GalleryPageView
{
    public BadgePage()
        : base(
            "Badge",
            "Feedback & Content",
            "默认胶囊圆角（Pill）徽章，支持 6 种官方配色、可点击态、渐变背景、方角变体与圆点模式。",
            BuildPlayground(),
            DocsMarkdown)
    {
    }

    private static Control BuildPlayground()
    {
        var basic = GallerySectionHelper.WrapRow(
            new Badge { Text = "Blue", Classes = { "blue" } },
            new Badge { Text = "Blue secondary" },
            new Badge { Text = "Green", Classes = { "green" } },
            new Badge { Text = "Green secondary", Classes = { "green-secondary" } },
            new Badge { Text = "Purple secondary", Classes = { "purple-secondary" } },
            new Badge { Text = "Gray secondary", Classes = { "gray-secondary" } });

        var clicks = 0;
        var clickBadge = new Badge { Text = "Clicks: 0", IsClickable = true };
        clickBadge.Click += (_, _) => clickBadge.Text = $"Clicks: {++clicks}";

        var actionBadge = new Badge { Text = "Action", IsClickable = true };
        actionBadge.Click += (_, _) => clicks = 0;

        var tooltipBadge = new Badge { Text = "Hover me!", Classes = { "blue" } };
        ToolTip.SetTip(tooltipBadge, "Badge ToolTip");

        var gradientBadge = new Badge
        {
            Text = "Ultimate",
            Foreground = Brushes.White,
            Background = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0.5, RelativeUnit.Relative),
                EndPoint = new RelativePoint(1, 0.5, RelativeUnit.Relative),
                GradientStops =
                {
                    new GradientStop(Color.Parse("#FFE040FB"), 0),
                    new GradientStop(Color.Parse("#FF536DFE"), 1),
                },
            },
        };

        var shapesAndDots = GallerySectionHelper.WrapRow(
            GallerySectionHelper.Labeled("Dot (:dot)", new Badge()),
            GallerySectionHelper.Labeled("Square (Classes=\"square\")", new Badge { Text = "CNY", Classes = { "gray-secondary", "square" } }),
            GallerySectionHelper.Labeled("Disabled", new Badge { Text = "Disabled", IsEnabled = false }));

        return GallerySectionHelper.PageStack(
            GallerySectionHelper.Section("标准胶囊色板", basic),
            GallerySectionHelper.Section("可点击、提示与渐变", GallerySectionHelper.WrapRow(clickBadge, actionBadge, tooltipBadge, gradientBadge)),
            GallerySectionHelper.Section("圆点、方角与禁用", shapesAndDots));
    }

    private const string DocsMarkdown = """
        ### 样式类

        | `Classes` | 说明 |
        | :--- | :--- |
        | *(默认)* / `blue-secondary` | 柔和蓝胶囊徽章 |
        | `blue` / `green` | 高对比度实心徽章 |
        | `green-secondary` / `purple-secondary` / `gray-secondary` | 次级语义色徽章 |
        | `square` | `4px` 小圆角矩形徽章 |

        ```xaml
        <jewel:Badge Classes="blue" Text="New" />
        <jewel:Badge Classes="green-secondary" Text="Passed" />
        <jewel:Badge IsClickable="True" Command="{Binding FilterCommand}" Text="Filter" />
        <jewel:Badge /> <!-- 无文本时自动为 8×8 圆点 -->
        ```
        """;
}
