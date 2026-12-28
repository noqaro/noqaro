using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Noqaro.Controls.Markdown;
using Noqaro.Controls.Markdown.Markdig;
using Noqaro.Jewel.Controls;

namespace Noqaro.Jewel.Gallery.Controls;

public class GalleryPageView : UserControl
{
    public GalleryPageView(
        string title,
        string categoryLabel,
        string summary,
        Control playground,
        string markdown)
    {
        var headerBar = new Border
        {
            Padding = new Thickness(24, 14, 24, 12),
            BorderThickness = new Thickness(0, 0, 0, 1),
            [!Border.BorderBrushProperty] = this.GetResourceObservable("JewelDividerBrush").ToBinding(),
            Child = new StackPanel
            {
                Spacing = 4,
                Children =
                {
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        Spacing = 8,
                        VerticalAlignment = VerticalAlignment.Center,
                        Children =
                        {
                            new TextBlock
                            {
                                Text = title,
                                Classes = { "h1" },
                                VerticalAlignment = VerticalAlignment.Center,
                            },
                            new Badge
                            {
                                Text = categoryLabel,
                                Classes = { "gray-secondary" },
                                VerticalAlignment = VerticalAlignment.Center,
                            },
                        },
                    },
                    new TextBlock
                    {
                        Text = summary,
                        Classes = { "info" },
                        TextWrapping = TextWrapping.Wrap,
                    },
                },
            },
        };

        var leftPane = new DockPanel
        {
            Children =
            {
                new Border
                {
                    [DockPanel.DockProperty] = Dock.Top,
                    Padding = new Thickness(24, 8, 24, 7),
                    BorderThickness = new Thickness(0, 0, 0, 1),
                    [!Border.BorderBrushProperty] = this.GetResourceObservable("JewelSubtleSeparatorBrush").ToBinding(),
                    Child = new TextBlock
                    {
                        Text = "预览",
                        Classes = { "medium", "info" },
                        FontWeight = FontWeight.SemiBold,
                    },
                },
                new ScrollViewer
                {
                    HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
                    VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
                    Padding = new Thickness(24, 18, 24, 28),
                    Content = playground,
                },
            },
        };

        var rightPane = new Border
        {
            [!Border.BackgroundProperty] = this.GetResourceObservable("JewelLayer0BackgroundBrush").ToBinding(),
            Child = new DockPanel
            {
                Children =
                {
                    new Border
                    {
                        [DockPanel.DockProperty] = Dock.Top,
                        Padding = new Thickness(24, 8, 24, 7),
                        BorderThickness = new Thickness(0, 0, 0, 1),
                        [!Border.BorderBrushProperty] = this.GetResourceObservable("JewelSubtleSeparatorBrush").ToBinding(),
                        Child = new TextBlock
                        {
                            Text = "用法",
                            Classes = { "medium", "info" },
                            FontWeight = FontWeight.SemiBold,
                        },
                    },
                    new ScrollViewer
                    {
                        HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
                        VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
                        Padding = new Thickness(24, 18, 24, 28),
                        Content = new MarkdownDocumentView
                        {
                            [!MarkdownDocumentView.BodyFontFamilyProperty] = this.GetResourceObservable("JewelFontDefault").ToBinding(),
                            [!MarkdownDocumentView.MonoFontFamilyProperty] = this.GetResourceObservable("JewelFontMono").ToBinding(),
                            Document = MarkdigMarkdownParser.Parse(markdown.Trim()),
                        },
                    },
                },
            },
        };

        var split = new SplitLayout
        {
            Orientation = Orientation.Horizontal,
            SplitFraction = 0.54,
            MinFirstSize = 320,
            MinSecondSize = 280,
            First = leftPane,
            Second = rightPane,
        };

        DockPanel.SetDock(headerBar, Dock.Top);
        Content = new DockPanel
        {
            Children =
            {
                headerBar,
                split,
            },
        };
    }
}
