using Avalonia.Controls;
using Noqaro.Jewel.Controls;
using Noqaro.Jewel.Gallery.Controls;

namespace Noqaro.Jewel.Gallery.Pages;

public sealed class BannerPage : GalleryPageView
{
    public BannerPage()
        : base(
            "Banner",
            "Feedback & Content",
            "顶部通栏横幅 DefaultBanner 与圆角内嵌横幅 InlineBanner。",
            BuildPlayground(),
            DocsMarkdown)
    {
    }

    private static Control BuildPlayground()
    {
        var defaultStack = new StackPanel
        {
            Spacing = 8,
            Children =
            {
                new DefaultBanner
                {
                    Severity = BannerSeverity.Information,
                    Header = "SDK Update",
                    Text = ".NET 11 SDK is ready to reload.",
                    IsClosable = true,
                    ActionsContent = new HyperlinkButton { Content = "Reload" },
                },
                new DefaultBanner
                {
                    Severity = BannerSeverity.Warning,
                    Text = "File encoding differs from .editorconfig.",
                    IsClosable = true,
                },
            },
        };

        var inlineStack = new StackPanel
        {
            Spacing = 8,
            Children =
            {
                new InlineBanner { Severity = BannerSeverity.Information, Header = "Info", Text = "Indexing completed." },
                new InlineBanner { Severity = BannerSeverity.Success, Header = "Success", Text = "All checks passed.", IsClosable = true },
                new InlineBanner { Severity = BannerSeverity.Warning, Header = "Warning", Text = "Deprecated setting detected." },
                new InlineBanner
                {
                    Severity = BannerSeverity.Error,
                    Header = "Error",
                    Text = "Connection failed.",
                    IsClosable = true,
                    ActionsContent = new HyperlinkButton { Content = "Retry" },
                },
            },
        };

        var restoreBtn = new Button { Content = "Restore", Classes = { "slim" } };
        restoreBtn.Click += (_, _) =>
        {
            foreach (var c in defaultStack.Children.Concat(inlineStack.Children))
            {
                c.IsVisible = true;
            }
        };

        return GallerySectionHelper.PageStack(
            GallerySectionHelper.Section("DefaultBanner", defaultStack, restoreBtn),
            GallerySectionHelper.Section("InlineBanner", inlineStack));
    }

    private const string DocsMarkdown = """
        ### 用法

        ```xaml
        <jewel:DefaultBanner Severity="Information"
                             Text="Indexing paused."
                             IsClosable="True">
            <jewel:DefaultBanner.ActionsContent>
                <HyperlinkButton Content="Resume" />
            </jewel:DefaultBanner.ActionsContent>
        </jewel:DefaultBanner>

        <jewel:InlineBanner Severity="Error" Header="Error" Text="Invalid token." />
        ```
        """;
}
