using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Noqaro.Jewel.Controls;
using Noqaro.Jewel.Gallery.Controls;
using Noqaro.Jewel.Icons;

namespace Noqaro.Jewel.Gallery.Pages;

public sealed class ToolTipGotItPage : GalleryPageView
{
    public ToolTipGotItPage()
        : base(
            "ToolTip, GotIt & Tour",
            "Feedback & Content",
            "悬浮提示框、炭灰/靛蓝双变体 GotIt 气泡（支持内联 <kbd>、动态追踪箭头、呼吸环与丝滑镂空聚光灯）以及多步 GotItTour 编排器。",
            BuildPlayground(),
            DocsMarkdown)
    {
    }

    private static Control BuildPlayground()
    {
        var variantCombo = new ComboBox
        {
            ItemsSource = Enum.GetValues<GotItVariant>(),
            SelectedItem = GotItVariant.Default,
            Width = 110,
        };
        var placementCombo = new ComboBox
        {
            ItemsSource = Enum.GetValues<GotItPlacement>(),
            SelectedItem = GotItPlacement.Auto,
            Width = 110,
        };
        var highlightCombo = new ComboBox
        {
            ItemsSource = Enum.GetValues<GotItHighlightMode>(),
            SelectedItem = GotItHighlightMode.Auto,
            Width = 120,
        };
        var illustrationCheck = new CheckBox { Content = "顶部插画", IsChecked = true };
        var statusText = new TextBlock
        {
            Text = "状态: 点击按钮或开启多步巡游体验",
            Classes = { "small", "info" },
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.NoWrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };

        var leftAnchorBtn = new Button
        {
            Content = "单步 GotIt (左侧目标)",
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        var capsuleChip = new Chip
        {
            Content = "⚡ 范围过滤胶囊 (999px)",
        };
        var rightAnchorBtn = new IconActionButton
        {
            Icon = AllIconsKeys.Actions.Deploy,
            Label = "部署项目 (右侧小图标)",
            IsLabelVisible = true,
            HorizontalAlignment = HorizontalAlignment.Right,
        };

        var singleFlyout = new GotItFlyout
        {
            StepText = "01",
            Header = "快捷作用域与命令检索",
            Text = "按 <kbd>Primary+Shift+P</kbd> 打开命令面板，输入 `>` 过滤命令或使用 **范围胶囊** 快速切换。",
            LinkText = "Read more",
            IsExternalLink = true,
        };
        singleFlyout.ClosedWithReason += (_, e) =>
            statusText.Text = $"单步关闭原因: GotItCloseReason.{e.Reason}";

        void OpenSingleAt(Control target)
        {
            singleFlyout.Variant = variantCombo.SelectedItem is GotItVariant v ? v : GotItVariant.Default;
            singleFlyout.BalloonPlacement = placementCombo.SelectedItem is GotItPlacement p ? p : GotItPlacement.Auto;
            singleFlyout.HighlightMode = highlightCombo.SelectedItem is GotItHighlightMode h ? h : GotItHighlightMode.Auto;
            singleFlyout.ImageContent = illustrationCheck.IsChecked == true
                ? BuildDemoIllustration(singleFlyout.Variant == GotItVariant.Tour)
                : null;
            singleFlyout.ShowAt(target);
        }

        leftAnchorBtn.Click += (_, _) =>
        {
            if (!singleFlyout.IsOpen)
            {
                OpenSingleAt(leftAnchorBtn);
            }
        };
        capsuleChip.Click += (_, _) =>
        {
            if (!singleFlyout.IsOpen)
            {
                OpenSingleAt(capsuleChip);
            }
        };
        rightAnchorBtn.Click += (_, _) =>
        {
            if (!singleFlyout.IsOpen)
            {
                OpenSingleAt(rightAnchorBtn);
            }
        };

        var startTourBtn = new Button
        {
            Content = "🚀 启动 3 步 GotItTour (聚光灯丝滑形变)",
            Classes = { "default" },
        };

        startTourBtn.Click += async (_, _) =>
        {
            singleFlyout.Hide();
            var tour = new GotItTour(
            [
                new GotItStep
                {
                    Target = leftAnchorBtn,
                    Header = "全局命令入口",
                    Text = "按 <kbd>Primary+Shift+P</kbd> 唤起全局检索，支持 **模糊首字母** 匹配。",
                    ImageFactory = illustrationCheck.IsChecked == true ? () => BuildDemoIllustration(isTour: true) : null,
                    LinkText = "查看快捷键",
                    IsExternalLink = true,
                },
                new GotItStep
                {
                    Target = capsuleChip,
                    Header = "同心圆角胶囊过滤",
                    Text = "按 <kbd>Tab</kbd> 或直接点击此胶囊即可进入下一步（注意聚光灯已平滑变为 `999px` 胶囊轮廓）。",
                },
                new GotItStep
                {
                    Target = rightAnchorBtn,
                    Header = "一键运行与动态箭头追踪",
                    Text = "即使目标位于右侧边缘，气泡箭头也会精准指向目标中心。按 <kbd>Shift+F10</kbd> 立即启动。",
                },
            ]);

            statusText.Text = "正在运行 GotItTour (支持 ← / → 方向键、点击镂空目标推进或 Esc 退出)...";
            var result = await tour.RunAsync();
            statusText.Text = $"Tour 结束: Status={result.Status}, LastStep={result.LastStepIndex + 1}/{result.TotalSteps}";
        };

        var targetBar = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
            Margin = new Thickness(0, 6, 0, 0),
            Children =
            {
                leftAnchorBtn,
                new StackPanel
                {
                    [Grid.ColumnProperty] = 1,
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Children = { capsuleChip },
                },
                new StackPanel
                {
                    [Grid.ColumnProperty] = 2,
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Children = { rightAnchorBtn },
                },
            },
        };

        var tooltipBtn = new Button { Content = "Hover 带 Kbd 的 ToolTip" };
        ToolTip.SetTip(tooltipBtn, new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Children =
            {
                new TextBlock { Text = "重新生成解决方案", VerticalAlignment = VerticalAlignment.Center },
                new Kbd { Keys = "Primary+Shift+B", Classes = { "compact" } },
            },
        });

        var popupCard = new PopupContainer
        {
            Width = 260,
            HorizontalAlignment = HorizontalAlignment.Left,
            AdContent = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children =
                {
                    new Kbd { Keys = "Alt+Enter", Classes = { "compact" } },
                    new TextBlock { Text = "显示快速修复", Classes = { "small", "info" }, VerticalAlignment = VerticalAlignment.Center },
                },
            },
            Content = new TextBlock { Text = "PopupContainer 内容区" },
        };

        var launchRow = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*"),
            ColumnSpacing = 12,
            MinHeight = 28,
            Children =
            {
                startTourBtn,
                new Border
                {
                    [Grid.ColumnProperty] = 1,
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = statusText,
                },
            },
        };

        return GallerySectionHelper.PageStack(
            GallerySectionHelper.Section("GotItFlyout & GotItTour 实验室", new StackPanel
            {
                Spacing = 12,
                Children =
                {
                    GallerySectionHelper.WrapRow(
                        GallerySectionHelper.Labeled("Variant", variantCombo),
                        GallerySectionHelper.Labeled("Placement", placementCombo),
                        GallerySectionHelper.Labeled("Highlight", highlightCombo),
                        illustrationCheck),
                    launchRow,
                    targetBar,
                },
            }),
            GallerySectionHelper.Section("ToolTip & PopupContainer", GallerySectionHelper.WrapRow(tooltipBtn, popupCard)));
    }

    private static Control BuildDemoIllustration(bool isTour)
    {
        var bg = isTour
            ? new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
                GradientStops =
                {
                    new GradientStop(Color.Parse("#FF1E3B7A"), 0),
                    new GradientStop(Color.Parse("#FF264994"), 1),
                },
            }
            : new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
                GradientStops =
                {
                    new GradientStop(Color.Parse("#FF1E1F24"), 0),
                    new GradientStop(Color.Parse("#FF2B2E38"), 1),
                },
            };

        return new Border
        {
            Height = 84,
            CornerRadius = new CornerRadius(6),
            Background = bg,
            Padding = new Thickness(14, 12),
            Child = new Border
            {
                Background = new SolidColorBrush(Color.Parse("#CC1E1F22")),
                BorderBrush = new SolidColorBrush(Color.Parse("#28FFFFFF")),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(10, 6),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new Grid
                {
                    ColumnDefinitions = new ColumnDefinitions("*,Auto"),
                    Children =
                    {
                        new TextBlock
                        {
                            Text = "> Toggle Color Theme",
                            FontSize = 12,
                            Foreground = Brushes.White,
                            VerticalAlignment = VerticalAlignment.Center,
                        },
                        new Kbd
                        {
                            [Grid.ColumnProperty] = 1,
                            Keys = "Primary+K",
                            Classes = { "compact" },
                        },
                    },
                },
            },
        };
    }

    private const string DocsMarkdown = """
        ### 单步 GotItFlyout（内联 `<kbd>` 与动态追踪箭头）

        ```xaml
        <jewel:GotItFlyout Header="快捷作用域前缀"
                           StepText="01"
                           Text="输入 `>` 搜命令，按 &lt;kbd&gt;Primary+Shift+P&lt;/kbd&gt; 唤起面板。"
                           LinkText="Read more"
                           IsExternalLink="True" />
        ```

        ### 多步 GotItTour（聚光灯遮罩平滑形变）

        ```csharp
        var tour = new GotItTour(
        [
            new GotItStep { Target = searchBox, Header = "全局检索", Text = "按 <kbd>Primary+Shift+P</kbd> 搜索。" },
            new GotItStep { Target = scopeChip, Header = "范围过滤", Text = "按 <kbd>Tab</kbd> 切换胶囊。" },
        ]);
        var result = await tour.RunAsync();
        ```
        """;
}
