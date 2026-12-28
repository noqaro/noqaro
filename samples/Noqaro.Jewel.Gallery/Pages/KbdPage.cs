using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Noqaro.Jewel.Controls;
using Noqaro.Jewel.Gallery.Controls;

namespace Noqaro.Jewel.Gallery.Pages;

public sealed class KbdPage : GalleryPageView
{
    public KbdPage()
        : base(
            "Kbd",
            "Feedback & Content",
            "轻量键盘快捷键与键帽控件，支持单键、组合键、和弦（Chord）、跨平台 Primary 映射与 ToolTip 暗色自适应。",
            BuildPlayground(),
            DocsMarkdown)
    {
    }

    private static Control BuildPlayground()
    {
        var basic = GallerySectionHelper.WrapRow(
            GallerySectionHelper.Labeled("单键", new Kbd { Keys = "Esc" }),
            GallerySectionHelper.Labeled("方向键", new Kbd { Keys = "Up+Down+Left+Right" }),
            GallerySectionHelper.Labeled("组合键 (Primary)", new Kbd { Keys = "Primary+Shift+P" }),
            GallerySectionHelper.Labeled("KeyGesture", new Kbd { Gesture = new KeyGesture(Key.S, KeyModifiers.Control) }),
            GallerySectionHelper.Labeled("字面量 + / ,", GallerySectionHelper.WrapRow(
                new Kbd { Keys = "Primary++" },
                new Kbd { Keys = "Primary+," })));

        var chords = GallerySectionHelper.WrapRow(
            GallerySectionHelper.Labeled("默认间距和弦", new Kbd { Keys = "Primary+K, Primary+S" }),
            GallerySectionHelper.Labeled("显式 + 连接符", new Kbd { Keys = "Ctrl+Shift+P", DisplayStyle = KbdDisplayStyle.Text, ShowSeparator = true }),
            GallerySectionHelper.Labeled("带和弦词 (then)", new Kbd { Keys = "Primary+K, Primary+C", ChordSeparator = "then" }));

        var variants = GallerySectionHelper.WrapRow(
            GallerySectionHelper.Labeled("Default", new Kbd { Keys = "Primary+Shift+F" }),
            GallerySectionHelper.Labeled("Compact", new Kbd { Keys = "Primary+Shift+F", Classes = { "compact" } }),
            GallerySectionHelper.Labeled("Subtle", new Kbd { Keys = "Primary+Shift+F", Classes = { "subtle" } }),
            GallerySectionHelper.Labeled("Subtle + Compact", new Kbd { Keys = "Primary+Shift+F", Classes = { "subtle", "compact" } }),
            GallerySectionHelper.Labeled("Sans", new Kbd { Keys = "Ctrl+Alt+Del", Classes = { "sans" } }),
            GallerySectionHelper.Labeled("Disabled", new Kbd { Keys = "Primary+S", IsEnabled = false }));

        var styles = GallerySectionHelper.WrapRow(
            GallerySectionHelper.Labeled("Auto (按当前 OS)", new Kbd { Keys = "Primary+Alt+Enter", DisplayStyle = KbdDisplayStyle.Auto }),
            GallerySectionHelper.Labeled("Text", new Kbd { Keys = "Ctrl+Alt+Enter", DisplayStyle = KbdDisplayStyle.Text }),
            GallerySectionHelper.Labeled("Symbols", new Kbd { Keys = "Cmd+Opt+Shift+Enter", DisplayStyle = KbdDisplayStyle.Symbols }));

        // 交互式实时预览
        var liveKbd = new Kbd { Keys = "Primary+Shift+P" };
        var keysInput = new TextBox { Text = "Primary+Shift+P", Width = 200, PlaceholderText = "输入快捷键，如 Ctrl+K, Ctrl+S" };
        var styleCombo = new ComboBox
        {
            ItemsSource = Enum.GetValues<KbdDisplayStyle>(),
            SelectedItem = KbdDisplayStyle.Auto,
            Width = 110,
        };
        var sepCheck = new CheckBox { Content = "ShowSeparator" };
        var compactCheck = new CheckBox { Content = "compact" };
        var subtleCheck = new CheckBox { Content = "subtle" };

        keysInput.TextChanged += (_, _) => liveKbd.Keys = keysInput.Text;
        styleCombo.SelectionChanged += (_, _) =>
        {
            if (styleCombo.SelectedItem is KbdDisplayStyle s)
            {
                liveKbd.DisplayStyle = s;
            }
        };
        sepCheck.IsCheckedChanged += (_, _) => liveKbd.ShowSeparator = sepCheck.IsChecked == true;
        compactCheck.IsCheckedChanged += (_, _) => liveKbd.Classes.Set("compact", compactCheck.IsChecked == true);
        subtleCheck.IsCheckedChanged += (_, _) => liveKbd.Classes.Set("subtle", subtleCheck.IsChecked == true);

        var tooltipButton = new Button { Content = "悬停查看带 Kbd 的 ToolTip" };
        ToolTip.SetTip(tooltipButton, new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Children =
            {
                new TextBlock { Text = "打开命令面板", VerticalAlignment = VerticalAlignment.Center },
                new Kbd { Keys = "Primary+Shift+P", Classes = { "compact" } },
            },
        });

        var interactive = new StackPanel
        {
            Spacing = 12,
            Children =
            {
                GallerySectionHelper.WrapRow(keysInput, styleCombo, sepCheck, compactCheck, subtleCheck),
                GallerySectionHelper.WrapRow(
                    new TextBlock { Text = "实时预览：", VerticalAlignment = VerticalAlignment.Center, Classes = { "info" } },
                    liveKbd,
                    tooltipButton),
            },
        };

        return GallerySectionHelper.PageStack(
            GallerySectionHelper.Section("单键、组合键与 KeyGesture", basic),
            GallerySectionHelper.Section("和弦与分隔符", chords),
            GallerySectionHelper.Section("样式类变体", variants),
            GallerySectionHelper.Section("跨平台显示风格", styles),
            GallerySectionHelper.Section("交互体验与 ToolTip 自适应", interactive));
    }

    private const string DocsMarkdown = """
        ### 样式类

        | `Classes` | 说明 |
        | :--- | :--- |
        | *(默认)* | 22px 等宽字体键帽，1px 描边 + 1.5px 底边立体压痕（与 `MarkdownDocumentView` 一致） |
        | `compact` | 18px 紧凑键帽，适合 ToolTip、CommandPalette 与快捷键设置表 |
        | `subtle` | 无边框无阴影半透明底色，适合高密度列表 |
        | `sans` | 切换为 `JewelFontDefault` 无衬线字体 |

        ```xaml
        <jewel:Kbd Keys="Primary+Shift+P" />
        <jewel:Kbd Gesture="{Binding SaveGesture}" Classes="compact" />
        <jewel:Kbd Keys="Primary+K, Primary+S" Classes="subtle compact" />
        <jewel:Kbd Keys="Ctrl+K, Ctrl+S" ShowSeparator="True" ChordSeparator="then" />
        ```
        """;
}
