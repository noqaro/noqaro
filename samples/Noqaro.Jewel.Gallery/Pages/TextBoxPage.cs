using Avalonia.Controls;
using Noqaro.Jewel.Assists;
using Noqaro.Jewel.Controls;
using Noqaro.Jewel.Gallery.Controls;

namespace Noqaro.Jewel.Gallery.Pages;

public sealed class TextBoxPage : GalleryPageView
{
    public TextBoxPage()
        : base(
            "TextBox",
            "Inputs & Selection",
            "单行文本框：内置搜索、清除、密码显隐与校验轮廓，保留原生前后插槽。",
            BuildPlayground(),
            DocsMarkdown)
    {
    }

    private static Control BuildPlayground()
    {
        var warnBox = new TextBox { Text = "Deprecated path", Width = 190 };
        OutlineAssist.SetOutline(warnBox, OutlineKind.Warning);

        var errBox = new TextBox { Text = "Invalid port", Width = 190 };
        OutlineAssist.SetOutline(errBox, OutlineKind.Error);

        var historyBox = new TextBox
        {
            PlaceholderText = "Search history...",
            Classes = { "search", "clearButton" },
            Width = 220,
        };
        var historyMenu = new MenuFlyout();
        foreach (var q in new[] { "JewelBorder", "OutlineAssist", "SpeedSearch" })
        {
            var mi = new MenuItem { Header = q };
            mi.Click += (_, _) => historyBox.Text = q;
            historyMenu.Items.Add(mi);
        }

        SearchBoxAssist.SetHistoryFlyout(historyBox, historyMenu);

        var customSlotsBox = new TextBox
        {
            PlaceholderText = "0.00",
            Classes = { "clearButton" },
            Width = 200,
            InnerLeftContent = new TextBlock { Text = "¥", Classes = { "info" }, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center },
            InnerRightContent = new Badge { Text = "CNY", Classes = { "gray-secondary", "square" } },
        };

        return GallerySectionHelper.PageStack(
            GallerySectionHelper.Section("基础与校验态", GallerySectionHelper.WrapRow(
                GallerySectionHelper.Labeled("Normal", new TextBox { Text = "Noqaro.Jewel", Width = 190 }),
                GallerySectionHelper.Labeled("Placeholder", new TextBox { PlaceholderText = "Placeholder...", Width = 190 }),
                GallerySectionHelper.Labeled("Warning", warnBox),
                GallerySectionHelper.Labeled("Error", errBox),
                GallerySectionHelper.Labeled("ReadOnly", new TextBox { Text = "Read-only", IsReadOnly = true, Width = 190 }),
                GallerySectionHelper.Labeled("Undecorated", new TextBox { Text = "Undecorated", Classes = { "undecorated" }, Width = 160 }),
                GallerySectionHelper.Labeled("Disabled", new TextBox { Text = "Disabled", IsEnabled = false, Width = 160 }))),
            GallerySectionHelper.Section("搜索、密码与自定义插槽", GallerySectionHelper.WrapRow(
                GallerySectionHelper.Labeled("search + clearButton", new TextBox { PlaceholderText = "Search...", Classes = { "search", "clearButton" }, Width = 200 }),
                GallerySectionHelper.Labeled("HistoryFlyout", historyBox),
                GallerySectionHelper.Labeled("revealPasswordButton", new TextBox { Text = "Secret123", PasswordChar = '•', Classes = { "revealPasswordButton" }, Width = 200 }),
                GallerySectionHelper.Labeled("InnerLeft / Right", customSlotsBox))));
    }

    private const string DocsMarkdown = """
        ### 样式类与附加属性

        | 能力 | 写法 |
        | :--- | :--- |
        | 搜索图标 / 清空按钮 | `Classes="search clearButton"` |
        | 搜索历史菜单 | `jewel:SearchBoxAssist.HistoryFlyout` |
        | 密码显隐按钮 | `PasswordChar="•" Classes="revealPasswordButton"` |
        | 无边框内联输入 | `Classes="undecorated"` |
        | 警告 / 错误轮廓 | `jewel:OutlineAssist.Outline="Warning"` / `"Error"` |

        ```xaml
        <TextBox Classes="search clearButton" PlaceholderText="Filter..." />
        <TextBox jewel:OutlineAssist.Outline="Error" Text="{Binding Port}" />
        ```
        """;
}
