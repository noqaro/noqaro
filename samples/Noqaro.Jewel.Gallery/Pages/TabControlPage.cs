using Avalonia;
using Avalonia.Controls;
using Noqaro.Jewel.Gallery.Controls;

namespace Noqaro.Jewel.Gallery.Pages;

public sealed class TabControlPage : GalleryPageView
{
    public TabControlPage()
        : base(
            "TabControl",
            "Collections & Navigation",
            "固定不可关闭的轻量选项卡控件（独立标签条见 TabStrip & ClosableTabStrip）。",
            BuildPlayground(),
            DocsMarkdown)
    {
    }

    private static Control BuildPlayground()
    {
        var tabs = new TabControl
        {
            Height = 125,
            Padding = new Thickness(12),
            Items =
            {
                new TabItem { Header = "General", Content = new TextBlock { Text = "General settings" } },
                new TabItem { Header = "Compiler", Content = new TextBlock { Text = "Compiler options" } },
                new TabItem { Header = "Disabled", IsEnabled = false },
            },
        };

        return GallerySectionHelper.PageStack(
            GallerySectionHelper.Section("TabControl", GallerySectionHelper.PanelFrame(tabs)));
    }

    private const string DocsMarkdown = """
        ### 用法

        ```xaml
        <TabControl>
            <TabItem Header="General" />
            <TabItem Header="Compiler" />
        </TabControl>
        ```
        """;
}
