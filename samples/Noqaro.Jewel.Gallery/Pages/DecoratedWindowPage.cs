using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Noqaro.Jewel.Controls;
using Noqaro.Jewel.Gallery.Controls;
using Noqaro.Jewel.Icons;

namespace Noqaro.Jewel.Gallery.Pages;

public sealed class DecoratedWindowPage : GalleryPageView
{
    public DecoratedWindowPage()
        : base(
            "DecoratedWindow",
            "Layout & Window",
            "自绘标题栏窗口，支持独立深色顶栏、品牌渐变与左/中/右通用自定义插槽。",
            BuildPlayground(),
            DocsMarkdown)
    {
    }

    private static Control BuildPlayground()
    {
        var modeCombo = new ComboBox
        {
            ItemsSource = Enum.GetValues<TitleBarMode>(),
            SelectedItem = TitleBarMode.DarkHeader,
            Width = 160,
        };

        var openBtn = new Button { Content = "打开子窗口预览", Classes = { "default" } };
        openBtn.Click += (_, _) =>
        {
            var mode = modeCombo.SelectedItem is TitleBarMode m ? m : TitleBarMode.DarkHeader;
            var win = CreatePreviewWindow(mode);

            if (TopLevel.GetTopLevel(openBtn) is Window owner)
            {
                win.Show(owner);
            }
            else
            {
                win.Show();
            }
        };

        return GallerySectionHelper.PageStack(
            GallerySectionHelper.Section("子窗口测试", GallerySectionHelper.WrapRow(
                GallerySectionHelper.Labeled("TitleBarMode", modeCombo),
                openBtn)));
    }

    public static DecoratedWindow CreatePreviewWindow(TitleBarMode mode)
    {
        var status = new TextBlock
        {
            Text = $"TitleBarMode = {mode}（左上角通过 TitleBarLeftContent 组合图标、CompactMenu 与工具栏按钮）",
            Classes = { "h3" },
            TextWrapping = TextWrapping.Wrap,
        };

        return new DecoratedWindow
        {
            Title = string.Empty,
            Width = 860,
            Height = 360,
            TitleBarMode = mode,
            TitleBarGradientStartColor = Color.Parse("#4D834DF0"),
            TitleBarLeftContent = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    new Border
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
                    },
                    CompactMenuPage.CreateSampleCompactMenu(cmd => status.Text = $"触发菜单：{cmd}"),
                    IconBtn(AllIconsKeys.General.Left),
                    IconBtn(AllIconsKeys.General.Right),
                    IconBtn(AllIconsKeys.General.Save),
                    new Badge { Text = "Noqaro", Classes = { "purple-secondary" }, Margin = new Thickness(4, 0) },
                },
            },
            TitleBarRightContent = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 4,
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    IconBtn(AllIconsKeys.Gutter.Run),
                    IconBtn(AllIconsKeys.Run.Debug),
                    IconBtn(AllIconsKeys.General.MoreVertical),
                },
            },
            Padding = new Thickness(24),
            Content = status,
        };
    }

    private static Button IconBtn(IconKey icon) =>
        new()
        {
            Classes = { "icon" },
            Width = 28,
            Height = 28,
            Content = new Icon { Key = icon, IconSize = 16 },
        };

    private const string DocsMarkdown = """
        ### 用法

        `DecoratedWindow` 提供通用 `TitleBarLeftContent`、`TitleBarCenterContent`、`TitleBarRightContent` 插槽，可自由组合应用图标、`CompactMenu` 与工具栏按钮：

        ```xaml
        <jewel:DecoratedWindow Title="Workbench"
                               TitleBarMode="DarkHeader"
                               TitleBarGradientStartColor="#4D3574F0">
            <jewel:DecoratedWindow.TitleBarLeftContent>
                <StackPanel Orientation="Horizontal" Spacing="6">
                    <jewel:CompactMenu>
                        <MenuItem Header="文件(_F)" />
                        <MenuItem Header="视图(_V)" />
                    </jewel:CompactMenu>
                    <Button Classes="icon" />
                </StackPanel>
            </jewel:DecoratedWindow.TitleBarLeftContent>
        </jewel:DecoratedWindow>
        ```
        """;
}
