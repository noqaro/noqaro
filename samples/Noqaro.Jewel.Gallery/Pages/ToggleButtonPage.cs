using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Noqaro.Jewel.Controls;
using Noqaro.Jewel.Gallery.Controls;
using Noqaro.Jewel.Icons;

namespace Noqaro.Jewel.Gallery.Pages;

public sealed class ToggleButtonPage : GalleryPageView
{
    public ToggleButtonPage()
        : base(
            "ToggleButton",
            "Buttons & Links",
            "描边切换按钮与工具栏图标激活按钮。",
            BuildPlayground(),
            DocsMarkdown)
    {
    }

    private static Control BuildPlayground()
    {
        var standardRow = GallerySectionHelper.WrapRow(
            new ToggleButton { Content = "Unchecked" },
            new ToggleButton { Content = "Checked", IsChecked = true },
            new ToggleButton { Content = "Slim", Classes = { "slim" }, IsChecked = true },
            new ToggleButton { Content = "Three-State", IsThreeState = true, IsChecked = null },
            new ToggleButton { Content = "Disabled", IsChecked = true, IsEnabled = false });

        var toolbarRow = GallerySectionHelper.WrapRow(
            GallerySectionHelper.Labeled("icon-action (选中)", new ToggleButton { Classes = { "icon-action" }, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left, IsChecked = true, Content = new Icon { Key = AllIconsKeys.General.Pin } }),
            GallerySectionHelper.Labeled("icon-action (未选)", new ToggleButton { Classes = { "icon-action" }, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left, Content = new Icon { Key = AllIconsKeys.General.Copy } }),
            GallerySectionHelper.Labeled("icon", new ToggleButton { Classes = { "icon" }, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left, Content = new Icon { Key = AllIconsKeys.General.Search } }));

        return GallerySectionHelper.PageStack(
            GallerySectionHelper.Section("描边切换按钮", standardRow),
            GallerySectionHelper.Section("工具栏图标切换", toolbarRow));
    }

    private const string DocsMarkdown = """
        ### 用法

        ```xaml
        <ToggleButton Content="Word Wrap" IsChecked="{Binding IsWordWrap}" />

        <!-- 选中时蓝底高亮并自动反白内部 Icon 描边 -->
        <ToggleButton Classes="icon-action" IsChecked="{Binding IsPinned}">
            <jewel:Icon Key="{x:Static jewel:AllIconsKeys+General.Pin}" />
        </ToggleButton>
        ```
        """;
}
