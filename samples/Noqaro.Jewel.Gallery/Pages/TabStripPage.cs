using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Noqaro.Jewel.Assists;
using Noqaro.Jewel.Controls;
using Noqaro.Jewel.Gallery.Controls;
using Noqaro.Jewel.Icons;

namespace Noqaro.Jewel.Gallery.Pages;

public sealed class TabStripPage : GalleryPageView
{
    public TabStripPage()
        : base(
            "TabStrip & ClosableTabStrip",
            "Collections & Navigation",
            "无内容区承载的轻量标签条与可关闭标签条，支持 Editor/Default 变体、固定、修改态、拦截关闭与焦点激活态。",
            BuildPlayground(),
            DocsMarkdown)
    {
    }

    private static Control BuildPlayground() =>
        GallerySectionHelper.PageStack(
            BuildPlainTabStripSection(),
            BuildEditorClosableTabStripSection(),
            BuildDefaultClosableTabStripSection());

    private static Control BuildPlainTabStripSection()
    {
        var activeCheck = new CheckBox { Content = "IsActive", IsChecked = true };
        var dividerCheck = new CheckBox { Content = "ShowDivider", IsChecked = true };
        var status = new TextBlock { Text = "当前选中：Console", Classes = { "medium", "info" } };

        var strip = new TabStrip
        {
            Items =
            {
                new TabStripItem { Content = "Console" },
                new TabStripItem { Content = "Problems" },
                new TabStripItem { Content = "Terminal" },
                new TabStripItem { Content = "Disabled", IsEnabled = false },
            },
            SelectedIndex = 0,
        };

        var clearBtn = new Button
        {
            Classes = { "icon-action" },
            Content = new Icon { Key = AllIconsKeys.General.Refresh },
        };
        ToolTip.SetTip(clearBtn, "Reset Selection");
        clearBtn.Click += (_, _) => strip.SelectedIndex = 0;
        TabAssist.SetRightContent(strip, clearBtn);

        strip.SelectionChanged += (_, _) =>
        {
            if (strip.SelectedItem is TabStripItem item)
                status.Text = $"当前选中：{item.Content}";
        };

        activeCheck.IsCheckedChanged += (_, _) => TabAssist.SetIsActive(strip, activeCheck.IsChecked == true);
        dividerCheck.IsCheckedChanged += (_, _) => TabAssist.SetShowDivider(strip, dividerCheck.IsChecked == true);

        var body = new StackPanel
        {
            Spacing = 10,
            Children =
            {
                GallerySectionHelper.PanelFrame(strip),
                GallerySectionHelper.WrapRow(activeCheck, dividerCheck),
            },
        };

        return GallerySectionHelper.Section("TabStrip（不可关闭 + TabAssist）", body, status);
    }

    private static Control BuildEditorClosableTabStripSection()
    {
        var seq = 5;
        var activeCheck = new CheckBox { Content = "IsActive", IsChecked = true };
        var dividerCheck = new CheckBox { Content = "ShowDivider", IsChecked = true };
        var guardDirtyCheck = new CheckBox { Content = "拦截未保存标签关闭 (e.Cancel)", IsChecked = false };

        var pinCheck = new CheckBox { Content = "IsPinned" };
        var dirtyCheck = new CheckBox { Content = "IsDirty" };
        var closableCheck = new CheckBox { Content = "IsClosable" };

        var eventLog = new TextBlock { Text = "点击 × 或鼠标中键关闭标签", Classes = { "medium", "info" } };

        var strip = new ClosableTabStrip
        {
            Variant = TabVariant.Editor,
        };

        var addBtn = new Button
        {
            Classes = { "icon-action" },
            Content = new Icon { Key = AllIconsKeys.Actions.AddFile },
        };
        ToolTip.SetTip(addBtn, "New Tab");
        strip.RightContent = addBtn;

        strip.Items.Add(CreateStripItem("Program.cs", AllIconsKeys.Actions.Generated, pinned: true, dirty: true));
        strip.Items.Add(CreateStripItem("App.axaml", AllIconsKeys.Actions.AddFile, pinned: true, dirty: false));
        strip.Items.Add(CreateStripItem("ClosableTabStrip.cs", AllIconsKeys.Actions.Generated, pinned: false, dirty: true));
        strip.Items.Add(CreateStripItem("README.md", AllIconsKeys.Actions.AddFile, pinned: false, dirty: false));
        strip.SelectedIndex = 0;

        var syncing = false;
        void SyncSelectedItemControls()
        {
            syncing = true;
            try
            {
                var selected = strip.SelectedItem as ClosableTabStripItem;
                var hasSelection = selected is not null;
                pinCheck.IsEnabled = hasSelection;
                dirtyCheck.IsEnabled = hasSelection;
                closableCheck.IsEnabled = hasSelection;

                if (selected is not null)
                {
                    pinCheck.IsChecked = selected.IsPinned;
                    dirtyCheck.IsChecked = selected.IsDirty;
                    closableCheck.IsChecked = selected.IsClosable;
                }
            }
            finally
            {
                syncing = false;
            }
        }

        strip.SelectionChanged += (_, _) => SyncSelectedItemControls();

        pinCheck.IsCheckedChanged += (_, _) =>
        {
            if (!syncing && strip.SelectedItem is ClosableTabStripItem item)
                item.IsPinned = pinCheck.IsChecked == true;
        };

        dirtyCheck.IsCheckedChanged += (_, _) =>
        {
            if (!syncing && strip.SelectedItem is ClosableTabStripItem item)
                item.IsDirty = dirtyCheck.IsChecked == true;
        };

        closableCheck.IsCheckedChanged += (_, _) =>
        {
            if (!syncing && strip.SelectedItem is ClosableTabStripItem item)
                item.IsClosable = closableCheck.IsChecked == true;
        };

        activeCheck.IsCheckedChanged += (_, _) => strip.IsActive = activeCheck.IsChecked == true;
        dividerCheck.IsCheckedChanged += (_, _) => strip.ShowDivider = dividerCheck.IsChecked == true;

        strip.TabClosing += (_, e) =>
        {
            if (guardDirtyCheck.IsChecked == true && e.Item is ClosableTabStripItem { IsDirty: true } dirtyItem)
            {
                e.Cancel = true;
                eventLog.Text = $"已拦截关闭：{dirtyItem.Content}（存在未保存修改）";
            }
        };

        strip.TabClosed += (_, e) =>
        {
            var name = e.Item is ClosableTabStripItem item ? item.Content?.ToString() : e.Item?.ToString();
            eventLog.Text = $"已关闭：{name ?? "(unknown)"}";
            SyncSelectedItemControls();
        };

        addBtn.Click += (_, _) =>
        {
            var item = CreateStripItem($"Document{seq++}.cs", AllIconsKeys.Actions.AddFile, pinned: false, dirty: false);
            strip.Items.Add(item);
            strip.SelectedItem = item;
            eventLog.Text = $"已新建：{item.Content}";
        };

        SyncSelectedItemControls();

        var body = new StackPanel
        {
            Spacing = 10,
            Children =
            {
                GallerySectionHelper.PanelFrame(strip),
                GallerySectionHelper.WrapRow(activeCheck, dividerCheck, guardDirtyCheck),
                GallerySectionHelper.WrapRow(
                    new TextBlock { Text = "当前标签属性：", Classes = { "medium", "info" }, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center },
                    pinCheck,
                    dirtyCheck,
                    closableCheck),
            },
        };

        return GallerySectionHelper.Section("ClosableTabStrip — Editor 模式", body, eventLog);
    }

    private static Control BuildDefaultClosableTabStripSection()
    {
        var strip = new ClosableTabStrip
        {
            Variant = TabVariant.Default,
        };

        void ResetItems()
        {
            strip.Items.Clear();
            strip.Items.Add(CreateStripItem("Build", AllIconsKeys.Actions.RunAll, pinned: false, dirty: false));
            strip.Items.Add(CreateStripItem("Debug", AllIconsKeys.Actions.Lightning, pinned: false, dirty: false));
            strip.Items.Add(CreateStripItem("Tests", AllIconsKeys.Actions.Generated, pinned: false, dirty: false));
            strip.SelectedIndex = 0;
        }

        var resetBtn = new Button
        {
            Classes = { "icon-action" },
            Content = new Icon { Key = AllIconsKeys.General.Refresh },
        };
        ToolTip.SetTip(resetBtn, "Restore Default Tabs");
        resetBtn.Click += (_, _) => ResetItems();
        strip.RightContent = resetBtn;

        ResetItems();

        return GallerySectionHelper.Section(
            "ClosableTabStrip — Default 模式",
            GallerySectionHelper.PanelFrame(strip));
    }

    private static ClosableTabStripItem CreateStripItem(string title, IconKey icon, bool pinned, bool dirty) =>
        new()
        {
            Content = title,
            IconKey = icon,
            IsPinned = pinned,
            IsDirty = dirty,
        };

    private const string DocsMarkdown = """
        ### 用法

        ```xaml
        <!-- 不可关闭轻量标签条 + TabAssist -->
        <TabStrip jewel:TabAssist.ShowDivider="True"
                  jewel:TabAssist.IsActive="{Binding IsPaneFocused}"
                  ItemsSource="{Binding Views}"
                  SelectedIndex="0" />

        <!-- 可关闭标签条（无内容区，适合自管理内容宿主） -->
        <jewel:ClosableTabStrip Variant="Editor"
                                IsActive="{Binding IsGroupActive}"
                                TabClosing="OnTabClosing"
                                TabClosed="OnTabClosed">
            <jewel:ClosableTabStripItem Content="Program.cs"
                                        IconKey="{x:Static jewel:AllIconsKeys+Actions.Generated}"
                                        IsPinned="{Binding IsPinned}"
                                        IsDirty="{Binding IsDirty}" />
        </jewel:ClosableTabStrip>
        ```

        - `ClosableTabStrip` 仅渲染标签条，不承载 `ContentPresenter`，适合编辑器分栏、自定义内容宿主等场景。
        - 支持横向滚轮滚动、中键关闭、`TabClosing`（可设 `e.Cancel = true` 拦截）与 `TabClosed` 事件。
        """;
}
