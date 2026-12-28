using Avalonia.Controls;
using Noqaro.Jewel.Gallery.Controls;

namespace Noqaro.Jewel.Gallery.Pages;

public sealed class HyperlinkButtonPage : GalleryPageView
{
    public HyperlinkButtonPage()
        : base(
            "HyperlinkButton",
            "Buttons & Links",
            "内联超链接按钮，支持外链箭头、已访问态与禁用态。",
            BuildPlayground(),
            DocsMarkdown)
    {
    }

    private static Control BuildPlayground()
    {
        var internalLink = new HyperlinkButton { Content = "Keymap Settings" };
        internalLink.Click += (_, _) => internalLink.IsVisited = true;

        var externalLink = new HyperlinkButton
        {
            Content = "Avalonia Docs",
            Classes = { "external" },
            NavigateUri = new Uri("https://docs.avaloniaui.net"),
        };

        return GallerySectionHelper.PageStack(
            GallerySectionHelper.Section("链接状态", GallerySectionHelper.WrapRow(
                internalLink,
                externalLink,
                new HyperlinkButton { Content = "Visited", IsVisited = true },
                new HyperlinkButton { Content = "Disabled", IsEnabled = false })));
    }

    private const string DocsMarkdown = """
        ### 用法

        ```xaml
        <HyperlinkButton Content="Open Settings" Command="{Binding OpenSettingsCommand}" />

        <HyperlinkButton Classes="external"
                         Content="Documentation"
                         NavigateUri="https://docs.avaloniaui.net" />
        ```
        """;
}
