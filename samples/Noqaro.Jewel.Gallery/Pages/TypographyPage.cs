using Avalonia.Controls;
using Noqaro.Jewel.Gallery.Controls;

namespace Noqaro.Jewel.Gallery.Pages;

public sealed class TypographyPage : GalleryPageView
{
    public TypographyPage()
        : base(
            "Typography",
            "Foundation",
            "Inter、JetBrains Mono 与 Noto Sans SC 字体栈及排版样式类。",
            BuildPlayground(),
            DocsMarkdown)
    {
    }

    private static Control BuildPlayground()
    {
        var headings = new StackPanel
        {
            Spacing = 8,
            Children =
            {
                CreateRow("h0 (25px Bold)", "h0", "Heading H0 — 桌面级 UI 排版"),
                CreateRow("h1 (22px Bold)", "h1", "Heading H1 — 一级标题"),
                CreateRow("h2 (18px Bold)", "h2", "Heading H2 — 二级标题"),
                CreateRow("h3 (16px Medium)", "h3", "Heading H3 — 三级标题"),
                CreateRow("h4 (14px SemiBold)", "h4", "Heading H4 — 四级标题"),
            },
        };

        var bodyAndMono = new StackPanel
        {
            Spacing = 8,
            Children =
            {
                CreateRow("regular (13px)", "regular", "默认正文：中英文混排清晰均衡。"),
                CreateRow("medium (12px)", "medium", "次级正文：表单标签与说明信息。"),
                CreateRow("small (11px)", "small", "紧凑文本：快捷键与状态栏字号。"),
                CreateRow("code (JetBrains Mono)", "code", "public sealed record ThemeToken(double Size = 13.0);"),
            },
        };

        var semantic = GallerySectionHelper.WrapRow(
            new TextBlock { Text = "Normal", Classes = { "regular" } },
            new TextBlock { Text = "Info", Classes = { "info" } },
            new TextBlock { Text = "Warning", Classes = { "warning" } },
            new TextBlock { Text = "Error", Classes = { "error" } },
            new SelectableTextBlock { Text = "SelectableTextBlock" });

        return GallerySectionHelper.PageStack(
            GallerySectionHelper.Section("标题", GallerySectionHelper.SurfaceCard(headings)),
            GallerySectionHelper.Section("正文与代码", GallerySectionHelper.SurfaceCard(bodyAndMono)),
            GallerySectionHelper.Section("语义文本色", GallerySectionHelper.SurfaceCard(semantic)));
    }

    private static Control CreateRow(string meta, string styleClass, string sample) =>
        new StackPanel
        {
            Spacing = 2,
            Children =
            {
                new TextBlock { Text = meta, Classes = { "small", "info" } },
                new TextBlock { Text = sample, Classes = { styleClass }, TextWrapping = Avalonia.Media.TextWrapping.Wrap },
            },
        };

    private const string DocsMarkdown = """
        ### 注册字体（`Noqaro.Jewel.Fonts`）

        引用独立的 `Noqaro.Jewel.Fonts` 包并在启动时注册内嵌字体集：

        ```csharp
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithJewelFonts();
        ```

        ### 样式类

        | `Classes` | 说明 |
        | :--- | :--- |
        | `h0` – `h4` | `25px` – `14px` 标题层级 |
        | `regular` / `medium` / `small` | `13px` / `12px` / `11px` 正文字号 |
        | `code` | `JetBrains Mono` 等宽字体 |
        | `info` / `warning` / `error` | 次要、警告、错误前景色 |

        ```xaml
        <TextBlock Classes="h2" Text="Build Settings" />
        <TextBlock Classes="medium info" Text="Compiler flags" />
        ```
        """;
}
