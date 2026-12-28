using Avalonia.Controls;
using Noqaro.Jewel.Gallery.Controls;

namespace Noqaro.Jewel.Gallery.Pages;

public sealed class ListBoxPage : GalleryPageView
{
    public ListBoxPage()
        : base(
            "ListBox",
            "Collections & Navigation",
            "24px 紧凑行高列表，自动区分聚焦激活态与失焦选中色。",
            BuildPlayground(),
            DocsMarkdown)
    {
    }

    private static Control BuildPlayground()
    {
        var items = new[] { "JewelTheme.axaml", "IntUiPalette.axaml", "GlobalColors.axaml", "ComponentTokens.axaml", "JewelBorder.cs" };

        return GallerySectionHelper.PageStack(
            GallerySectionHelper.Section("选择模式", GallerySectionHelper.WrapRow(
                GallerySectionHelper.Labeled("Single", new ListBox { ItemsSource = items, SelectedIndex = 0, Width = 220, Height = 170 }),
                GallerySectionHelper.Labeled("Multiple", new ListBox { ItemsSource = items, SelectionMode = SelectionMode.Multiple, SelectedIndex = 1, Width = 220, Height = 170 }))));
    }

    private const string DocsMarkdown = """
        ### 用法

        ```xaml
        <ListBox ItemsSource="{Binding Items}"
                 SelectedItem="{Binding SelectedItem}"
                 jewel:SpeedSearch.IsEnabled="True" />
        ```
        """;
}
