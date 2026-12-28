using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Noqaro.Jewel.Controls;
using Noqaro.Jewel.Gallery.Controls;
using Noqaro.Jewel.Icons;

namespace Noqaro.Jewel.Gallery.Pages;

public sealed class CompactMenuPage : GalleryPageView
{
    public CompactMenuPage()
        : base(
            "CompactMenu",
            "Collections & Navigation",
            "恒定汉堡按钮尺寸的折叠式主菜单：常态不占工具栏空间，展开时透明透出顶栏与项目渐变并自动隐藏重叠相邻控件。",
            BuildPlayground(),
            DocsMarkdown)
    {
    }

    private static Control BuildPlayground()
    {
        var status = new TextBlock
        {
            Text = "就绪（点击 ≡ 按钮，或按 Alt+. / Alt+F / Alt+W 直接展开）",
            Classes = { "medium", "info" },
        };

        var compactMenu = CreateSampleCompactMenu(header => status.Text = $"执行菜单项：{header}");

        var toolbarGrid = new Grid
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
                        CreateProjectLogo(),
                        compactMenu,
                        ToolbarIconBtn(AllIconsKeys.General.Left),
                        ToolbarIconBtn(AllIconsKeys.General.Right),
                        ToolbarIconBtn(AllIconsKeys.General.Save),
                        new StackPanel
                        {
                            Orientation = Orientation.Horizontal,
                            Spacing = 6,
                            Margin = new Thickness(6, 0),
                            VerticalAlignment = VerticalAlignment.Center,
                            Children =
                            {
                                new Badge { Text = "N", Classes = { "purple-secondary" } },
                                new TextBlock { Text = "Noqaro", VerticalAlignment = VerticalAlignment.Center },
                                new Icon { Key = AllIconsKeys.General.ChevronDown, IconSize = 14 },
                            },
                        },
                        new StackPanel
                        {
                            Orientation = Orientation.Horizontal,
                            Spacing = 4,
                            VerticalAlignment = VerticalAlignment.Center,
                            Children =
                            {
                                new Icon { Key = AllIconsKeys.General.Vcs, IconSize = 16 },
                                new TextBlock { Text = "main", VerticalAlignment = VerticalAlignment.Center },
                                new Icon { Key = AllIconsKeys.General.ChevronDown, IconSize = 14 },
                            },
                        },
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
                        ToolbarIconBtn(AllIconsKeys.Build.BuildIcon),
                        ToolbarIconBtn(AllIconsKeys.Gutter.Run),
                        ToolbarIconBtn(AllIconsKeys.Run.Debug),
                        ToolbarIconBtn(AllIconsKeys.General.MoreVertical),
                    },
                },
            },
        };
        CompactMenu.SetIsOcclusionScope(toolbarGrid, true);

        var toolbarStrip = CreateIdeHeaderStrip(toolbarGrid);

        return GallerySectionHelper.PageStack(
            GallerySectionHelper.Section("工具栏内嵌预览", toolbarStrip, status));
    }

    internal static Border CreateIdeHeaderStrip(Control content)
    {
        var strip = new Border
        {
            Height = 40,
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            ClipToBounds = true,
            Child = new Panel
            {
                Children =
                {
                    new Border
                    {
                        HorizontalAlignment = HorizontalAlignment.Left,
                        Width = 420,
                        Margin = new Thickness(36, 0, 0, 0),
                        IsHitTestVisible = false,
                        Background = new LinearGradientBrush
                        {
                            StartPoint = new RelativePoint(0, 0.5, RelativeUnit.Relative),
                            EndPoint = new RelativePoint(1, 0.5, RelativeUnit.Relative),
                            GradientStops =
                            {
                                new GradientStop(Color.Parse("#00834DF0"), 0.0),
                                new GradientStop(Color.Parse("#4D834DF0"), 0.25),
                                new GradientStop(Color.Parse("#2A834DF0"), 0.6),
                                new GradientStop(Color.Parse("#00834DF0"), 1.0),
                            },
                        },
                    },
                    content,
                },
            },
        };
        strip.Bind(Border.BackgroundProperty, strip.GetResourceObservable("JewelTitleBarBackgroundBrush"));
        strip.Bind(Border.BorderBrushProperty, strip.GetResourceObservable("JewelSubtleSeparatorBrush"));
        return strip;
    }

    internal static Border CreateProjectLogo() =>
        new()
        {
            Width = 22,
            Height = 22,
            CornerRadius = new CornerRadius(5),
            Background = new SolidColorBrush(Color.Parse("#834DF0")),
            Child = new TextBlock
            {
                Text = "N",
                FontWeight = FontWeight.Bold,
                Foreground = Brushes.White,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };

    internal static Button ToolbarIconBtn(IconKey icon) =>
        new()
        {
            Classes = { "icon" },
            Width = 28,
            Height = 28,
            Content = new Icon { Key = icon, IconSize = 16 },
        };

    public static CompactMenu CreateSampleCompactMenu(Action<string>? onCommand = null)
    {
        MenuItem ActionItem(string header, IconKey? icon = null, KeyGesture? gesture = null, bool enabled = true)
        {
            var mi = new MenuItem
            {
                Header = header,
                InputGesture = gesture,
                IsEnabled = enabled,
                Icon = icon is { } k ? new Icon { Key = k, IconSize = 16 } : null,
            };
            mi.Click += (_, _) => onCommand?.Invoke(header.Replace("_", string.Empty));
            return mi;
        }

        return new CompactMenu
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
                        ActionItem("文件编码"),
                        new MenuItem
                        {
                            Header = "行分隔符",
                            Items = { ActionItem("CRLF - Windows (\\r\\n)"), ActionItem("LF - Unix (\\n)") },
                        },
                        ActionItem("将文件设为只读"),
                        new Separator(),
                        ActionItem("设置(_T)...", AllIconsKeys.General.Settings, new KeyGesture(Key.S, KeyModifiers.Control | KeyModifiers.Alt)),
                        new MenuItem
                        {
                            Header = "新建项目设置",
                            Items = { ActionItem("新项目的设置...") },
                        },
                        new MenuItem
                        {
                            Header = "管理 IDE 设置",
                            Items = { ActionItem("导入设置..."), ActionItem("恢复默认设置...") },
                        },
                        new Separator(),
                        ActionItem("省电模式"),
                        new Separator(),
                        ActionItem("使缓存失效..."),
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
                    },
                },
                new MenuItem { Header = "导航(_N)", Items = { ActionItem("随处搜索...") } },
                new MenuItem { Header = "代码(_C)", Items = { ActionItem("重新格式化代码", AllIconsKeys.Actions.ReformatCode) } },
                new MenuItem { Header = "重构(_R)", Items = { ActionItem("重命名...") } },
                new MenuItem { Header = "构建(_B)", Items = { ActionItem("构建解决方案", AllIconsKeys.Build.BuildIcon) } },
                new MenuItem { Header = "运行(_U)", Items = { ActionItem("运行", AllIconsKeys.Gutter.Run) } },
                new MenuItem { Header = "测试(_T)", Items = { ActionItem("运行全部测试") } },
                new MenuItem { Header = "工具(_L)", Items = { ActionItem("NuGet 包管理器") } },
                new MenuItem { Header = "Git(_G)", Items = { ActionItem("提交...", AllIconsKeys.General.Vcs) } },
                new MenuItem
                {
                    Header = "窗口(_W)",
                    Items =
                    {
                        new MenuItem { Header = "编辑器标签页(_T)", Items = { ActionItem("向右拆分") } },
                        new Separator(),
                        ActionItem("下一个解决方案窗口", gesture: new KeyGesture(Key.OemCloseBrackets, KeyModifiers.Control | KeyModifiers.Alt), enabled: false),
                    },
                },
                new MenuItem { Header = "帮助(_H)", Items = { ActionItem("关于") } },
            },
        };
    }

    private const string DocsMarkdown = """
        ### 用法

        `CompactMenu` 继承自 `Menu`，常态下始终保持 `28×28` 汉堡按钮占位；点击按钮、按下 `ToggleGesture`（默认 `Alt+.`）或按下 `Alt+<助记符>` 时，以透明浮层展开水平菜单条（完整透出顶栏底色与项目渐变），并将同一作用域内被菜单水平覆盖的相邻工具栏控件临时隐藏（`Opacity=0`），收起后立即恢复。

        ```xaml
        <Grid ColumnDefinitions="Auto,*,Auto"
              jewel:CompactMenu.IsOcclusionScope="True">
            <StackPanel Grid.Column="0" Orientation="Horizontal" Spacing="6">
                <jewel:CompactMenu ToolTipHeader="主菜单" ToggleGesture="Alt+OemPeriod">
                    <MenuItem Header="文件(_F)">
                        <MenuItem Header="全部保存(_S)" InputGesture="Ctrl+Shift+S" />
                        <Separator />
                        <MenuItem Header="退出(_X)" />
                    </MenuItem>
                    <MenuItem Header="视图(_V)" />
                    <MenuItem Header="窗口(_W)" />
                </jewel:CompactMenu>

                <!-- 展开期间若与菜单重叠将自动临时淡出，不重叠的右侧按钮保持可见 -->
                <Button Classes="icon" />
            </StackPanel>
        </Grid>
        ```
        """;
}
