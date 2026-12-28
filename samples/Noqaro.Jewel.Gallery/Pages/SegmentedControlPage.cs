using Avalonia.Controls;
using Noqaro.Jewel.Controls;
using Noqaro.Jewel.Gallery.Controls;

namespace Noqaro.Jewel.Gallery.Pages;

public sealed class SegmentedControlPage : GalleryPageView
{
    public SegmentedControlPage()
        : base(
            "SegmentedControl",
            "Inputs & Selection",
            "紧凑分段单选器，支持鼠标切换与键盘左右方向键导航。",
            BuildPlayground(),
            DocsMarkdown)
    {
    }

    private static Control BuildPlayground()
    {
        var label = new TextBlock { Text = "Split", Classes = { "medium", "info" } };
        var seg = new SegmentedControl
        {
            ItemsSource = new[] { "Editor", "Split", "Preview" },
            SelectedIndex = 1,
        };
        seg.SelectionChanged += (_, _) => label.Text = $"{seg.SelectedItem}";

        var itemsSeg = new SegmentedControl
        {
            SelectedIndex = 0,
            Items =
            {
                new SegmentedControlItem { Content = "Project" },
                new SegmentedControlItem { Content = "Module" },
                new SegmentedControlItem { Content = "Disabled", IsEnabled = false },
            },
        };

        return GallerySectionHelper.PageStack(
            GallerySectionHelper.Section("分段选择", new StackPanel { Spacing = 12, Children = { seg, itemsSeg } }, label),
            GallerySectionHelper.Section("禁用", new SegmentedControl { ItemsSource = new[] { "A", "B", "C" }, SelectedIndex = 0, IsEnabled = false }));
    }

    private const string DocsMarkdown = """
        ### 用法

        ```xaml
        <jewel:SegmentedControl ItemsSource="{Binding Modes}"
                                SelectedItem="{Binding SelectedMode}" />

        <jewel:SegmentedControl SelectedIndex="0">
            <jewel:SegmentedControlItem Content="Files" />
            <jewel:SegmentedControlItem Content="Symbols" />
        </jewel:SegmentedControl>
        ```
        """;
}
