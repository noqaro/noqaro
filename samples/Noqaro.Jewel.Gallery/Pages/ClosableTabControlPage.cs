using Avalonia;
using Avalonia.Controls;
using Noqaro.Jewel.Controls;
using Noqaro.Jewel.Gallery.Controls;
using Noqaro.Jewel.Icons;

namespace Noqaro.Jewel.Gallery.Pages;

public sealed class ClosableTabControlPage : GalleryPageView
{
    public ClosableTabControlPage()
        : base(
            "ClosableTabControl",
            "Collections & Navigation",
            "支持关闭、固定（Pin）、未保存圆点（Pinned 时自动转为图钉右上角角标）与滚轮横向滚动。",
            BuildPlayground(),
            DocsMarkdown)
    {
    }

    private static Control BuildPlayground()
    {
        var seq = 5;
        var editorTabs = new ClosableTabControl
        {
            Variant = TabVariant.Editor,
            Height = 155,
            Padding = new Thickness(14),
        };

        var addBtn = new Button
        {
            Classes = { "icon-action" },
            Content = new Icon { Key = AllIconsKeys.Actions.AddFile },
        };
        ToolTip.SetTip(addBtn, "New Tab");
        editorTabs.RightContent = addBtn;

        editorTabs.Items.Add(CreateTab("Program.cs", AllIconsKeys.Actions.Generated, pinned: true, dirty: true, "固定且已修改：图钉右上角显示透明镂空圆点角标。"));
        editorTabs.Items.Add(CreateTab("App.axaml", AllIconsKeys.Actions.AddFile, pinned: true, dirty: false, "仅固定未修改。"));
        editorTabs.Items.Add(CreateTab("JewelBorder.cs", AllIconsKeys.Actions.Generated, pinned: false, dirty: true, "未保存圆点（鼠标悬停时切换为关闭按钮）。"));
        editorTabs.Items.Add(CreateTab("Readme.md", AllIconsKeys.Actions.AddFile, pinned: false, dirty: false, "常规可关闭标签（点击 × 或鼠标中键关闭）。"));

        addBtn.Click += (_, _) =>
        {
            var item = CreateTab($"File{seq++}.cs", AllIconsKeys.Actions.AddFile, false, false, "新标签页。");
            editorTabs.Items.Add(item);
            editorTabs.SelectedItem = item;
        };

        var defaultTabs = new ClosableTabControl
        {
            Variant = TabVariant.Default,
            Height = 120,
            Padding = new Thickness(14),
            Items =
            {
                CreateTab("Build", AllIconsKeys.Actions.RunAll, false, false, "Default 模式：关闭按钮常驻显示。"),
                CreateTab("Debug", AllIconsKeys.Actions.Lightning, false, false, "调试会话面板。"),
            },
        };

        return GallerySectionHelper.PageStack(
            GallerySectionHelper.Section("Editor 模式", GallerySectionHelper.PanelFrame(editorTabs)),
            GallerySectionHelper.Section("Default 模式", GallerySectionHelper.PanelFrame(defaultTabs)));
    }

    private static ClosableTabItem CreateTab(string title, IconKey icon, bool pinned, bool dirty, string desc)
    {
        var pinCheck = new CheckBox { Content = "IsPinned", IsChecked = pinned };
        var dirtyCheck = new CheckBox { Content = "IsDirty", IsChecked = dirty };

        var tab = new ClosableTabItem
        {
            Header = title,
            IconKey = icon,
            IsPinned = pinned,
            IsDirty = dirty,
            Content = new StackPanel
            {
                Spacing = 8,
                Children =
                {
                    new TextBlock { Text = desc, Classes = { "info" } },
                    GallerySectionHelper.WrapRow(pinCheck, dirtyCheck),
                },
            },
        };

        pinCheck.IsCheckedChanged += (_, _) => tab.IsPinned = pinCheck.IsChecked == true;
        dirtyCheck.IsCheckedChanged += (_, _) => tab.IsDirty = dirtyCheck.IsChecked == true;
        return tab;
    }

    private const string DocsMarkdown = """
        ### 用法

        ```xaml
        <jewel:ClosableTabControl Variant="Editor">
            <jewel:ClosableTabItem Header="Program.cs"
                                   IconKey="{x:Static jewel:AllIconsKeys+Actions.Generated}"
                                   IsPinned="{Binding IsPinned}"
                                   IsDirty="{Binding IsDirty}"
                                   Closing="OnTabClosing" />
        </jewel:ClosableTabControl>
        ```

        - `IsPinned="True"` 且 `IsDirty="True"` 时自动在图钉右上角渲染镂空角标。
        - 在 `Closing` 事件中设 `e.Cancel = true` 可拦截关闭。
        """;
}
