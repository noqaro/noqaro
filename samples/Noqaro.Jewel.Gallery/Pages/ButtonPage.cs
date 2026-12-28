using Avalonia.Controls;
using Noqaro.Jewel.Assists;
using Noqaro.Jewel.Controls;
using Noqaro.Jewel.Gallery.Controls;
using Noqaro.Jewel.Icons;

namespace Noqaro.Jewel.Gallery.Pages;

public sealed class ButtonPage : GalleryPageView
{
    public ButtonPage()
        : base(
            "Button",
            "Buttons & Links",
            "支持 Default、Outlined、Slim 及工具栏无框变体。",
            BuildPlayground(),
            DocsMarkdown)
    {
    }

    private static Control BuildPlayground()
    {
        var count = 0;
        var status = new TextBlock { Text = "未点击", Classes = { "medium", "info" } };

        Button Track(Button btn)
        {
            btn.Click += (_, _) => status.Text = $"点击 #{++count}: {btn.Content ?? "Icon"}";
            return btn;
        }

        var standardRow = GallerySectionHelper.WrapRow(
            Track(new Button { Content = "Default", Classes = { "default" } }),
            Track(new Button { Content = "Outlined" }),
            new Button { Content = "Default Disabled", Classes = { "default" }, IsEnabled = false },
            new Button { Content = "Outlined Disabled", IsEnabled = false });

        var slimRow = GallerySectionHelper.WrapRow(
            Track(new Button { Content = "Slim Default", Classes = { "default", "slim" } }),
            Track(new Button { Content = "Slim Outlined", Classes = { "slim" } }),
            new Button { Content = "Slim Disabled", Classes = { "slim" }, IsEnabled = false });

        var withIcon = new Button { Content = "Search", Classes = { "default" } };
        ButtonAssist.SetIcon(withIcon, AllIconsKeys.General.Search);

        var warnBtn = new Button { Content = "Warning" };
        OutlineAssist.SetOutline(warnBtn, OutlineKind.Warning);

        var errBtn = new Button { Content = "Error" };
        OutlineAssist.SetOutline(errBtn, OutlineKind.Error);

        var iconBtn = new Button { Classes = { "icon" }, Content = new Icon { Key = AllIconsKeys.General.Search } };
        var iconActionBtn = new Button { Classes = { "icon-action" }, Content = new Icon { Key = AllIconsKeys.General.Copy } };
        var actionBtn = new Button { Classes = { "action" }, Content = "Action" };
        ButtonAssist.SetIcon(actionBtn, AllIconsKeys.General.Pin);

        return GallerySectionHelper.PageStack(
            GallerySectionHelper.Section("标准按钮", standardRow, status),
            GallerySectionHelper.Section("紧凑尺寸 (slim)", slimRow),
            GallerySectionHelper.Section("图标插槽与状态轮廓", GallerySectionHelper.WrapRow(Track(withIcon), Track(warnBtn), Track(errBtn))),
            GallerySectionHelper.Section("工具栏按钮", GallerySectionHelper.WrapRow(
                GallerySectionHelper.Labeled("icon", Track(iconBtn)),
                GallerySectionHelper.Labeled("icon-action", Track(iconActionBtn)),
                GallerySectionHelper.Labeled("action", Track(actionBtn)))));
    }

    private const string DocsMarkdown = """
        ### 样式类

        | `Classes` | 说明 |
        | :--- | :--- |
        | *(默认)* | Outlined 描边按钮 |
        | `default` | 主操作实心蓝按钮 |
        | `slim` | `24px` 紧凑高度 |
        | `icon` | `24×24` 可聚焦图标按钮 |
        | `icon-action` / `action` | 工具栏无框按钮（仅键盘 Tab 显示焦点环） |

        ```xaml
        <Button Classes="default"
                Content="Run"
                jewel:ButtonAssist.Icon="{x:Static jewel:AllIconsKeys+Actions.RunAll}" />

        <Button Classes="icon-action" ToolTip.Tip="Copy">
            <jewel:Icon Key="{x:Static jewel:AllIconsKeys+General.Copy}" />
        </Button>
        ```
        """;
}
