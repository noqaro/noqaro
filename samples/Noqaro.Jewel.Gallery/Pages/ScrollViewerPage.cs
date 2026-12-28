using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Noqaro.Jewel.Gallery.Controls;

namespace Noqaro.Jewel.Gallery.Pages;

public sealed class ScrollViewerPage : GalleryPageView
{
    public ScrollViewerPage()
        : base(
            "ScrollViewer",
            "Layout & Window",
            "支持悬浮自动隐藏与常驻显示模式的圆角滚动条。",
            BuildPlayground(),
            DocsMarkdown)
    {
    }

    private static Control BuildPlayground() =>
        GallerySectionHelper.PageStack(
            GallerySectionHelper.Section("滚动条模式", GallerySectionHelper.WrapRow(
                GallerySectionHelper.Labeled("Auto (悬浮)", GallerySectionHelper.SurfaceCard(CreateScroller(ScrollBarVisibility.Auto), default)),
                GallerySectionHelper.Labeled("Visible (常驻)", GallerySectionHelper.SurfaceCard(CreateScroller(ScrollBarVisibility.Visible), default)))));

    private static ScrollViewer CreateScroller(ScrollBarVisibility visibility)
    {
        var stack = new StackPanel { Spacing = 6, Margin = new Thickness(12) };
        for (var i = 1; i <= 16; i++)
        {
            stack.Children.Add(new TextBlock { Text = $"[{i:00}] Target Noqaro.Jewel — Succeeded", Classes = { "code" } });
        }

        return new ScrollViewer
        {
            Width = 250,
            Height = 170,
            HorizontalScrollBarVisibility = visibility,
            VerticalScrollBarVisibility = visibility,
            Content = stack,
        };
    }

    private const string DocsMarkdown = """
        ### 用法

        ```xaml
        <ScrollViewer HorizontalScrollBarVisibility="Auto"
                      VerticalScrollBarVisibility="Auto">
            <ItemsControl ItemsSource="{Binding Logs}" />
        </ScrollViewer>
        ```
        """;
}
