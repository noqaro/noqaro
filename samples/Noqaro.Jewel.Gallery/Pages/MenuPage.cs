using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Noqaro.Jewel.Controls;
using Noqaro.Jewel.Gallery.Controls;
using Noqaro.Jewel.Icons;

namespace Noqaro.Jewel.Gallery.Pages;

public sealed class MenuPage : GalleryPageView
{
    public MenuPage()
        : base(
            "Menu & ContextMenu",
            "Collections & Navigation",
            "顶栏主菜单与多级弹出菜单：支持常驻助记符下划线、单列图标/勾选对齐及快捷键右对齐。",
            BuildPlayground(),
            DocsMarkdown)
    {
    }

    private static Control BuildPlayground()
    {
        var status = new TextBlock { Text = "就绪（支持鼠标悬停横扫或 Alt+F / Alt+W 助记符）", Classes = { "medium", "info" } };

        MenuItem ActionItem(string header, IconKey? icon = null, KeyGesture? gesture = null, bool enabled = true)
        {
            var mi = new MenuItem
            {
                Header = header,
                InputGesture = gesture,
                IsEnabled = enabled,
                Icon = icon is { } k ? new Icon { Key = k, IconSize = 16 } : null,
            };
            mi.Click += (_, _) => status.Text = $"触发: {header.Replace("_", string.Empty)}";
            return mi;
        }

        var topMenu = new Menu
        {
            Items =
            {
                new MenuItem
                {
                    Header = "文件(_F)",
                    Items =
                    {
                        ActionItem("新建解决方案..."),
                        new MenuItem
                        {
                            Header = "打开",
                            Items =
                            {
                                ActionItem("解决方案或项目...", AllIconsKeys.Actions.ProjectDirectory),
                                ActionItem("文件夹...", AllIconsKeys.General.Open),
                            },
                        },
                        ActionItem("关闭解决方案"),
                        new Separator(),
                        ActionItem("连接到远程..."),
                        new Separator(),
                        ActionItem("全部保存(_S)", AllIconsKeys.General.Save, new KeyGesture(Key.S, KeyModifiers.Control | KeyModifiers.Shift)),
                        ActionItem("从磁盘全部重新加载", AllIconsKeys.General.Refresh, new KeyGesture(Key.Y, KeyModifiers.Control | KeyModifiers.Alt)),
                        new Separator(),
                        new MenuItem
                        {
                            Header = "导出",
                            Items = { ActionItem("导出为 HTML..."), ActionItem("导出设置...") },
                        },
                        ActionItem("打印(_P)...", AllIconsKeys.General.Print, new KeyGesture(Key.P, KeyModifiers.Control)),
                        ActionItem("文件编码", enabled: false),
                        new MenuItem
                        {
                            Header = "行分隔符",
                            Items = { ActionItem("CRLF - Windows (\\r\\n)"), ActionItem("LF - Unix (\\n)") },
                        },
                        ActionItem("使目录只读"),
                        new Separator(),
                        ActionItem("设置(_T)...", AllIconsKeys.General.Settings, new KeyGesture(Key.S, KeyModifiers.Control | KeyModifiers.Alt)),
                        new MenuItem
                        {
                            Header = "管理 IDE 设置",
                            Items = { ActionItem("导入设置..."), ActionItem("恢复默认设置...") },
                        },
                        new Separator(),
                        ActionItem("省电模式"),
                        new Separator(),
                        ActionItem("退出(_X)"),
                    },
                },
                new MenuItem
                {
                    Header = "编辑(_E)",
                    Items =
                    {
                        ActionItem("撤销(_U)", AllIconsKeys.General.Undo, new KeyGesture(Key.Z, KeyModifiers.Control)),
                        ActionItem("重做(_R)", AllIconsKeys.General.Redo, new KeyGesture(Key.Z, KeyModifiers.Control | KeyModifiers.Shift)),
                        new Separator(),
                        ActionItem("剪切(_T)", AllIconsKeys.General.Cut, new KeyGesture(Key.X, KeyModifiers.Control)),
                        ActionItem("复制(_C)", AllIconsKeys.General.Copy, new KeyGesture(Key.C, KeyModifiers.Control)),
                        ActionItem("粘贴(_P)", AllIconsKeys.General.Paste, new KeyGesture(Key.V, KeyModifiers.Control)),
                    },
                },
                new MenuItem
                {
                    Header = "视图(_V)",
                    Items =
                    {
                        new MenuItem { Header = "工具窗口栏", ToggleType = MenuItemToggleType.CheckBox, IsChecked = true },
                        new MenuItem { Header = "状态栏", ToggleType = MenuItemToggleType.CheckBox, IsChecked = true },
                        new MenuItem { Header = "导航栏", ToggleType = MenuItemToggleType.CheckBox },
                    },
                },
                new MenuItem
                {
                    Header = "窗口(_W)",
                    Items =
                    {
                        new MenuItem
                        {
                            Header = "布局设置",
                            Items = { ActionItem("默认布局"), ActionItem("保存当前布局...") },
                        },
                        new MenuItem
                        {
                            Header = "有效工具窗口",
                            Items = { ActionItem("全部隐藏", gesture: new KeyGesture(Key.F12, KeyModifiers.Control | KeyModifiers.Shift)) },
                        },
                        new MenuItem
                        {
                            Header = "编辑器标签页(_T)",
                            Items =
                            {
                                ActionItem("向右拆分", AllIconsKeys.General.SplitHorizontally),
                                ActionItem("向下拆分", AllIconsKeys.General.SplitVertically),
                            },
                        },
                        new MenuItem
                        {
                            Header = "通知",
                            Items = { ActionItem("事件日志"), ActionItem("清除全部") },
                        },
                        new MenuItem
                        {
                            Header = "进程",
                            Items = { ActionItem("后台任务") },
                        },
                        new Separator(),
                        ActionItem("下一个解决方案窗口", gesture: new KeyGesture(Key.OemCloseBrackets, KeyModifiers.Control | KeyModifiers.Alt), enabled: false),
                        ActionItem("上一个解决方案窗口", gesture: new KeyGesture(Key.OemOpenBrackets, KeyModifiers.Control | KeyModifiers.Alt), enabled: false),
                    },
                },
                new MenuItem
                {
                    Header = "帮助(_H)",
                    Items =
                    {
                        ActionItem("查找操作(_A)...", AllIconsKeys.General.Search, new KeyGesture(Key.A, KeyModifiers.Control | KeyModifiers.Shift)),
                        new Separator(),
                        ActionItem("关于 Noqaro.Jewel"),
                    },
                },
            },
        };

        var contextCard = GallerySectionHelper.SurfaceCard(
            new TextBlock
            {
                Text = "在此区域右键打开工具栏配置 ContextMenu（演示图标 + 勾选单列对齐与贴边子菜单）",
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 18),
            });

        var colorDot = new Border
        {
            Width = 14,
            Height = 14,
            CornerRadius = new CornerRadius(3),
            Background = new SolidColorBrush(Color.Parse("#955AE0")),
        };

        contextCard.ContextMenu = new ContextMenu
        {
            Items =
            {
                ActionItem("自定义工具栏...", AllIconsKeys.General.Settings),
                new MenuItem
                {
                    Header = "将操作添加到主工具栏",
                    Items = { ActionItem("运行操作..."), ActionItem("Git 操作...") },
                },
                new MenuItem
                {
                    Header = "主菜单",
                    Items =
                    {
                        new MenuItem { Header = "与主工具栏合并", ToggleType = MenuItemToggleType.Radio, GroupName = "MenuMode", IsChecked = true },
                        new MenuItem { Header = "显示在主工具栏上方", ToggleType = MenuItemToggleType.Radio, GroupName = "MenuMode" },
                    },
                },
                new Separator(),
                new MenuItem
                {
                    Header = "更改项目颜色",
                    Icon = colorDot,
                    Items =
                    {
                        ActionItem("Cobalt"),
                        ActionItem("Violet"),
                        ActionItem("Emerald"),
                    },
                },
                ActionItem("设置自定义项目图标..."),
                new MenuItem { Header = "显示项目渐变", ToggleType = MenuItemToggleType.CheckBox, IsChecked = true },
            },
        };

        var menuBarHost = CompactMenuPage.CreateIdeHeaderStrip(
            new Grid
            {
                Margin = new Thickness(10, 0),
                ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
                Children =
                {
                    new StackPanel
                    {
                        [Grid.ColumnProperty] = 0,
                        Orientation = Orientation.Horizontal,
                        Spacing = 6,
                        VerticalAlignment = VerticalAlignment.Center,
                        Children =
                        {
                            CompactMenuPage.CreateProjectLogo(),
                            topMenu,
                        },
                    },
                    new StackPanel
                    {
                        [Grid.ColumnProperty] = 2,
                        Orientation = Orientation.Horizontal,
                        Spacing = 4,
                        VerticalAlignment = VerticalAlignment.Center,
                        Children =
                        {
                            CompactMenuPage.ToolbarIconBtn(AllIconsKeys.Build.BuildIcon),
                            CompactMenuPage.ToolbarIconBtn(AllIconsKeys.Gutter.Run),
                            CompactMenuPage.ToolbarIconBtn(AllIconsKeys.Run.Debug),
                            CompactMenuPage.ToolbarIconBtn(AllIconsKeys.General.MoreVertical),
                        },
                    },
                },
            });

        return GallerySectionHelper.PageStack(
            GallerySectionHelper.Section("IDE 顶栏主菜单", menuBarHost, status),
            GallerySectionHelper.Section("工具栏右键菜单", contextCard));
    }

    private const string DocsMarkdown = """
        ### 用法

        `Header` 中使用 `_` 标记助记符（如 `文件(_F)`），默认常驻显示下划线并注册 `Alt` 快捷键；勾选框与图标自动共享 `16px` 前置列，快捷键与子菜单箭头自动右边缘对齐。

        ```xaml
        <Menu>
            <MenuItem Header="文件(_F)">
                <MenuItem Header="全部保存(_S)" InputGesture="Ctrl+Shift+S">
                    <MenuItem.Icon>
                        <jewel:Icon Key="{x:Static jewel:AllIconsKeys+General.Save}" />
                    </MenuItem.Icon>
                </MenuItem>
                <Separator />
                <MenuItem Header="退出(_X)" />
            </MenuItem>
        </Menu>
        ```

        如需改为仅在按住 `Alt` 时显示下划线，可在窗口或菜单上设置 `jewel:MenuAssist.AlwaysShowAccessKeys="False"`。
        """;
}
