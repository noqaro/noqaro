using Avalonia.Controls;
using Avalonia.Layout;
using Noqaro.Jewel.Controls;
using Noqaro.Jewel.Gallery.Controls;
using Noqaro.Jewel.Icons;

namespace Noqaro.Jewel.Gallery.Pages;

public sealed class ToolBarPage : GalleryPageView
{
    public ToolBarPage()
        : base(
            "ToolBar & ActionButtons",
            "Buttons & Links",
            "标准 24×24 / 30×30 动作按钮、切换按钮、分离按钮与支持自动折叠溢出的水平/垂直工具栏。",
            BuildPlayground(),
            DocsMarkdown)
    {
    }

    private static Control BuildPlayground()
    {
        var hBar = new ToolBar
        {
            Orientation = Orientation.Horizontal,
            Items =
            {
                new IconActionButton { Icon = AllIconsKeys.General.Add, ShortcutText = "Ctrl+N" },
                new IconActionButton { Icon = AllIconsKeys.General.Edit },
                new ToolBarSeparator(),
                new ToggleIconActionButton { Icon = AllIconsKeys.Actions.ToggleVisibility },
                new SplitIconActionButton { Icon = AllIconsKeys.Actions.Deploy },
            },
        };

        var constrained = new Border
        {
            Width = 110,
            Child = new ToolBar
            {
                Orientation = Orientation.Horizontal,
                Items =
                {
                    new IconActionButton { Icon = AllIconsKeys.General.Add },
                    new IconActionButton { Icon = AllIconsKeys.General.Edit },
                    new IconActionButton { Icon = AllIconsKeys.General.Refresh },
                    new IconActionButton { Icon = AllIconsKeys.General.Settings },
                    new IconActionButton { Icon = AllIconsKeys.General.Help },
                },
            },
        };

        var vBar = new ToolBar
        {
            Orientation = Orientation.Vertical,
            Items =
            {
                new IconActionButton { Icon = AllIconsKeys.Actions.ForceRefresh },
                new ToggleIconActionButton { Icon = AllIconsKeys.Actions.Highlighting },
                new ToolBarSeparator(),
                new IconActionButton { Icon = AllIconsKeys.General.Copy },
            },
        };

        var mainBar = new ToolBar
        {
            Orientation = Orientation.Horizontal,
            Items =
            {
                new IconActionButton { Classes = { "main-toolbar" }, Icon = AllIconsKeys.General.Search },
                new IconActionButton { Classes = { "main-toolbar" }, Icon = AllIconsKeys.General.Settings },
            },
        };

        return GallerySectionHelper.PageStack(
            GallerySectionHelper.Section("水平工具栏与溢出折叠", GallerySectionHelper.WrapRow(hBar, constrained)),
            GallerySectionHelper.Section("垂直工具栏 (Bottom ToolWindow 左侧)", vBar),
            GallerySectionHelper.Section("主顶栏 30×30 图标按钮", mainBar));
    }

    private const string DocsMarkdown = """
        ```xaml
        <jewel:ToolBar Orientation="Horizontal">
            <jewel:IconActionButton Icon="{x:Static jewel:AllIconsKeys+General.Add}" />
            <jewel:ToolBarSeparator />
            <jewel:ToggleIconActionButton Icon="{x:Static jewel:AllIconsKeys+Actions.ToggleVisibility}" />
        </jewel:ToolBar>
        ```
        """;
}
