using Avalonia.Controls;
using Noqaro.Jewel.Assists;
using Noqaro.Jewel.Gallery.Controls;

namespace Noqaro.Jewel.Gallery.Pages;

public sealed class ComboBoxPage : GalleryPageView
{
    public ComboBoxPage()
        : base(
            "ComboBox",
            "Inputs & Selection",
            "支持常规下拉选择、可编辑输入与无边框模式。",
            BuildPlayground(),
            DocsMarkdown)
    {
    }

    private static Control BuildPlayground()
    {
        var items = new[] { ".NET 11.0", ".NET 10.0", ".NET 9.0" };

        var warn = new ComboBox { ItemsSource = items, SelectedIndex = 2, Width = 170 };
        OutlineAssist.SetOutline(warn, OutlineKind.Warning);

        var err = new ComboBox { ItemsSource = items, PlaceholderText = "Required", Width = 170 };
        OutlineAssist.SetOutline(err, OutlineKind.Error);

        return GallerySectionHelper.PageStack(
            GallerySectionHelper.Section("非编辑模式", GallerySectionHelper.WrapRow(
                GallerySectionHelper.Labeled("Normal", new ComboBox { ItemsSource = items, SelectedIndex = 0, Width = 170 }),
                GallerySectionHelper.Labeled("Warning", warn),
                GallerySectionHelper.Labeled("Error", err),
                GallerySectionHelper.Labeled("Undecorated", new ComboBox { ItemsSource = items, SelectedIndex = 0, Classes = { "undecorated" } }),
                GallerySectionHelper.Labeled("Disabled", new ComboBox { ItemsSource = items, SelectedIndex = 0, IsEnabled = false, Width = 170 }))),
            GallerySectionHelper.Section("可编辑模式", GallerySectionHelper.WrapRow(
                GallerySectionHelper.Labeled("IsEditable=\"True\"", new ComboBox { IsEditable = true, ItemsSource = new[] { "https://api.nuget.org/v3/index.json", "C:\\LocalFeed" }, SelectedIndex = 0, Width = 280 }))));
    }

    private const string DocsMarkdown = """
        ### 用法

        ```xaml
        <ComboBox ItemsSource="{Binding Frameworks}" SelectedItem="{Binding Current}" />

        <ComboBox IsEditable="True" ItemsSource="{Binding Feeds}" Text="{Binding FeedUrl}" />

        <ComboBox Classes="undecorated" ItemsSource="{Binding Encodings}" SelectedIndex="0" />
        ```
        """;
}
