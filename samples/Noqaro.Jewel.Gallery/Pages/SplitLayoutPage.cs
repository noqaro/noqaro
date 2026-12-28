using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Noqaro.Jewel.Controls;
using Noqaro.Jewel.Gallery.Controls;

namespace Noqaro.Jewel.Gallery.Pages;

public sealed class SplitLayoutPage : GalleryPageView
{
    public SplitLayoutPage()
        : base(
            "SplitLayout & GridSplitter",
            "Layout & Window",
            "支持水平/垂直嵌套拖拽与最小尺寸限制的双栏分割面板。",
            BuildPlayground(),
            DocsMarkdown)
    {
    }

    private static Control BuildPlayground()
    {
        var ratioText = new TextBlock { Text = "0.42", Classes = { "code", "info" } };

        var rightVertical = new SplitLayout
        {
            Orientation = Orientation.Vertical,
            SplitFraction = 0.62,
            MinFirstSize = 56,
            MinSecondSize = 56,
            First = CreatePane("Right Top"),
            Second = CreatePane("Right Bottom"),
        };

        var outerSplit = new SplitLayout
        {
            Orientation = Orientation.Horizontal,
            SplitFraction = 0.42,
            MinFirstSize = 100,
            MinSecondSize = 140,
            Height = 240,
            First = CreatePane("Left Pane"),
            Second = rightVertical,
        };
        outerSplit.PropertyChanged += (_, e) =>
        {
            if (e.Property == SplitLayout.SplitFractionProperty)
            {
                ratioText.Text = $"{outerSplit.SplitFraction:0.00}";
            }
        };

        var resetBtn = new Button { Content = "Reset", Classes = { "slim" } };
        resetBtn.Click += (_, _) =>
        {
            outerSplit.SplitFraction = 0.5;
            rightVertical.SplitFraction = 0.5;
        };

        return GallerySectionHelper.PageStack(
            GallerySectionHelper.Section(
                "嵌套水平与垂直分割",
                GallerySectionHelper.PanelFrame(outerSplit),
                GallerySectionHelper.WrapRow(ratioText, resetBtn)));
    }

    private static Control CreatePane(string label) =>
        new Border
        {
            Padding = new Thickness(12),
            Child = new Button
            {
                Content = label,
                Classes = { "slim" },
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };

    private const string DocsMarkdown = """
        ### 用法

        ```xaml
        <jewel:SplitLayout Orientation="Horizontal"
                           SplitFraction="0.3"
                           MinFirstSize="160"
                           MinSecondSize="240">
            <jewel:SplitLayout.First>
                <TreeView />
            </jewel:SplitLayout.First>
            <jewel:SplitLayout.Second>
                <TextBox AcceptsReturn="True" />
            </jewel:SplitLayout.Second>
        </jewel:SplitLayout>
        ```
        """;
}
