using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Noqaro.Jewel.Assists;
using Noqaro.Jewel.Controls;
using Noqaro.Jewel.Gallery.Controls;
using Noqaro.Jewel.Icons;

namespace Noqaro.Jewel.Gallery.Pages;

public sealed class TabStripPage : GalleryPageView
{
    public TabStripPage()
        : base(
            "TabStrip & AdvancedTabStrip",
            "Collections & Navigation",
            "无内容区承载的轻量标签条与高级标签条，支持左侧 Sticky Pin 冻结容器、弹性占比封顶双视口独立滚动、分区内横向拖拽调序、拦截关闭与焦点激活态。",
            BuildPlayground(),
            DocsMarkdown)
    {
    }

    private static Control BuildPlayground() =>
        GallerySectionHelper.PageStack(
            BuildEditorAdvancedTabStripSection(),
            BuildDefaultAdvancedTabStripSection(),
            BuildPlainTabStripSection());

    private static Control BuildEditorAdvancedTabStripSection()
    {
        var seq = 10;
        var activeCheck = new CheckBox { Content = "IsActive", IsChecked = true };
        var dividerCheck = new CheckBox { Content = "ShowDivider", IsChecked = true };
        var reorderCheck = new CheckBox { Content = "CanReorderTabs", IsChecked = true };
        var leftSlotCheck = new CheckBox { Content = "LeftContent", IsChecked = false };
        var guardDirtyCheck = new CheckBox { Content = "拦截未保存关闭 (e.Cancel)", IsChecked = false };

        var pinCheck = new CheckBox { Content = "IsPinned" };
        var dirtyCheck = new CheckBox { Content = "IsDirty" };
        var closableCheck = new CheckBox { Content = "IsClosable" };

        var ratioReadout = new TextBlock
        {
            Text = "0.50",
            Classes = { "medium", "info" },
            VerticalAlignment = VerticalAlignment.Center,
        };
        var ratioSlider = new Slider
        {
            Minimum = 0.25,
            Maximum = 0.75,
            Value = 0.50,
            Width = 120,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var eventLog = new TextBlock
        {
            Text = "按住标签水平拖动调序（Esc 取消 · Alt+←/→ 键盘调序 · 左右双视口独立滚轮）",
            Classes = { "medium", "info" },
        };

        var strip = new AdvancedTabStrip
        {
            Variant = TabVariant.Editor,
            MaxPinnedWidthRatio = 0.50,
        };

        var navPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 2,
            Children =
            {
                new IconActionButton { Icon = AllIconsKeys.General.Left, IconSize = 14 },
                new IconActionButton { Icon = AllIconsKeys.General.Right, IconSize = 14 },
            },
        };

        var addBtn = new Button
        {
            Classes = { "icon-action" },
            Content = new Icon { Key = AllIconsKeys.Actions.AddFile },
        };
        ToolTip.SetTip(addBtn, "New Tab");
        strip.RightContent = addBtn;

        var syncing = false;
        void SyncSelectedItemControls()
        {
            syncing = true;
            try
            {
                var selected = strip.SelectedItem as AdvancedTabStripItem;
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

        void LoadStandardPreset()
        {
            strip.Items.Clear();
            strip.Items.Add(CreateStripItem("Decorations.cs", AllIconsKeys.Actions.Generated, pinned: true, dirty: false));
            strip.Items.Add(CreateStripItem("Versions.props", AllIconsKeys.Actions.AddFile, pinned: true, dirty: true));
            strip.Items.Add(CreateStripItem("Preview README.md", AllIconsKeys.Actions.AddFile, pinned: false, dirty: false));
            strip.Items.Add(CreateStripItem("FileExplorer.axaml.cs", AllIconsKeys.Actions.Generated, pinned: false, dirty: false));
            strip.Items.Add(CreateStripItem("AdvancedTabStrip.cs", AllIconsKeys.Actions.Generated, pinned: false, dirty: true));
            strip.Items.Add(CreateStripItem("AdvancedTabStripPanel.cs", AllIconsKeys.Actions.Generated, pinned: false, dirty: false));
            strip.Items.Add(CreateStripItem("TabScrollViewer.cs", AllIconsKeys.Actions.AddFile, pinned: false, dirty: false));
            strip.Items.Add(CreateStripItem("JewelTheme.axaml", AllIconsKeys.Actions.Highlighting, pinned: false, dirty: false));
            strip.SelectedIndex = 0;
            SyncSelectedItemControls();
            eventLog.Text = "已加载常规预设（2 个固定标签 + 6 个可滚动普通标签）";
        }

        void LoadManyPinnedPreset()
        {
            strip.Items.Clear();
            strip.Items.Add(CreateStripItem("AGENTS.md", AllIconsKeys.Actions.AddFile, pinned: true, dirty: false));
            strip.Items.Add(CreateStripItem("Versions.props", AllIconsKeys.Actions.AddFile, pinned: true, dirty: true));
            strip.Items.Add(CreateStripItem("Decorations.cs", AllIconsKeys.Actions.Generated, pinned: true, dirty: false));
            strip.Items.Add(CreateStripItem("AdvancedTabStrip.cs", AllIconsKeys.Actions.Generated, pinned: true, dirty: true));
            strip.Items.Add(CreateStripItem("AdvancedTabStripPanel.cs", AllIconsKeys.Actions.Generated, pinned: true, dirty: false));
            strip.Items.Add(CreateStripItem("JewelTheme.axaml", AllIconsKeys.Actions.Highlighting, pinned: true, dirty: false));
            strip.Items.Add(CreateStripItem("Preview README.md", AllIconsKeys.Actions.AddFile, pinned: false, dirty: false));
            strip.Items.Add(CreateStripItem("FileExplorer.axaml.cs", AllIconsKeys.Actions.Generated, pinned: false, dirty: false));
            strip.Items.Add(CreateStripItem("WorkbenchTabHost.cs", AllIconsKeys.Actions.Generated, pinned: false, dirty: true));
            strip.Items.Add(CreateStripItem("DocumentTabs.axaml", AllIconsKeys.Actions.AddFile, pinned: false, dirty: false));
            strip.Items.Add(CreateStripItem("JewelDockLayout.cs", AllIconsKeys.Actions.Generated, pinned: false, dirty: false));
            strip.SelectedIndex = 0;
            SyncSelectedItemControls();
            eventLog.Text = "已加载多 Pin 溢出预设（两侧均溢出，固定区按比例封顶并支持独立滚轮/拖拽滚屏）";
        }

        void LoadElasticBorrowPreset()
        {
            strip.Items.Clear();
            strip.Items.Add(CreateStripItem("AGENTS.md", AllIconsKeys.Actions.AddFile, pinned: true, dirty: false));
            strip.Items.Add(CreateStripItem("Decorations.cs", AllIconsKeys.Actions.Generated, pinned: true, dirty: false));
            strip.Items.Add(CreateStripItem("AdvancedTabStrip.cs", AllIconsKeys.Actions.Generated, pinned: true, dirty: true));
            strip.Items.Add(CreateStripItem("WorkbenchTabHost.cs", AllIconsKeys.Actions.Generated, pinned: true, dirty: false));
            strip.Items.Add(CreateStripItem("Notes.txt", AllIconsKeys.Actions.AddFile, pinned: false, dirty: false));
            strip.SelectedIndex = 0;
            SyncSelectedItemControls();
            eventLog.Text = "已加载少普通项预设（普通区较短，固定区弹性借用右侧空闲宽度）";
        }

        var btnPresetStandard = new Button { Content = "常规预设 (2 Pin)" };
        btnPresetStandard.Click += (_, _) => LoadStandardPreset();

        var btnPresetManyPin = new Button { Content = "多 Pin 溢出预设 (6 Pin)" };
        btnPresetManyPin.Click += (_, _) => LoadManyPinnedPreset();

        var btnPresetElastic = new Button { Content = "弹性借宽预设 (4 Pin + 1 普通)" };
        btnPresetElastic.Click += (_, _) => LoadElasticBorrowPreset();

        strip.SelectionChanged += (_, _) => SyncSelectedItemControls();

        pinCheck.IsCheckedChanged += (_, _) =>
        {
            if (!syncing && strip.SelectedItem is AdvancedTabStripItem item)
                item.IsPinned = pinCheck.IsChecked == true;
        };

        dirtyCheck.IsCheckedChanged += (_, _) =>
        {
            if (!syncing && strip.SelectedItem is AdvancedTabStripItem item)
                item.IsDirty = dirtyCheck.IsChecked == true;
        };

        closableCheck.IsCheckedChanged += (_, _) =>
        {
            if (!syncing && strip.SelectedItem is AdvancedTabStripItem item)
                item.IsClosable = closableCheck.IsChecked == true;
        };

        activeCheck.IsCheckedChanged += (_, _) => strip.IsActive = activeCheck.IsChecked == true;
        dividerCheck.IsCheckedChanged += (_, _) => strip.ShowDivider = dividerCheck.IsChecked == true;
        reorderCheck.IsCheckedChanged += (_, _) => strip.CanReorderTabs = reorderCheck.IsChecked == true;
        leftSlotCheck.IsCheckedChanged += (_, _) => strip.LeftContent = leftSlotCheck.IsChecked == true ? navPanel : null;

        ratioSlider.PropertyChanged += (_, e) =>
        {
            if (e.Property == RangeBase.ValueProperty)
            {
                strip.MaxPinnedWidthRatio = ratioSlider.Value;
                ratioReadout.Text = ratioSlider.Value.ToString("0.00");
            }
        };

        strip.TabClosing += (_, e) =>
        {
            if (guardDirtyCheck.IsChecked == true && e.Item is AdvancedTabStripItem { IsDirty: true } dirtyItem)
            {
                e.Cancel = true;
                eventLog.Text = $"已拦截关闭：{dirtyItem.Content}（存在未保存修改）";
            }
        };

        strip.TabClosed += (_, e) =>
        {
            var name = e.Item is AdvancedTabStripItem item ? item.Content?.ToString() : e.Item?.ToString();
            eventLog.Text = $"已关闭：{name ?? "(unknown)"}";
            SyncSelectedItemControls();
        };

        strip.TabReordered += (_, e) =>
        {
            var name = e.Item is AdvancedTabStripItem item ? item.Content?.ToString() : e.Item?.ToString();
            eventLog.Text = $"已调序：{name ?? "(item)"} (#{e.OldIndex} → #{e.NewIndex})";
            SyncSelectedItemControls();
        };

        addBtn.Click += (_, _) =>
        {
            var item = CreateStripItem($"Document{seq++}.cs", AllIconsKeys.Actions.AddFile, pinned: false, dirty: false);
            strip.Items.Add(item);
            strip.SelectedItem = item;
            eventLog.Text = $"已新建：{item.Content}";
        };

        LoadStandardPreset();

        var frame = GallerySectionHelper.PanelFrame(strip);
        frame.MaxWidth = 720;
        frame.HorizontalAlignment = HorizontalAlignment.Stretch;

        var body = new StackPanel
        {
            Spacing = 10,
            Children =
            {
                frame,
                GallerySectionHelper.WrapRow(btnPresetStandard, btnPresetManyPin, btnPresetElastic),
                GallerySectionHelper.WrapRow(
                    activeCheck,
                    dividerCheck,
                    reorderCheck,
                    leftSlotCheck,
                    guardDirtyCheck),
                GallerySectionHelper.WrapRow(
                    new TextBlock { Text = "MaxPinnedWidthRatio：", Classes = { "medium", "info" }, VerticalAlignment = VerticalAlignment.Center },
                    ratioSlider,
                    ratioReadout,
                    new TextBlock { Text = "  当前标签：", Classes = { "medium", "info" }, VerticalAlignment = VerticalAlignment.Center },
                    pinCheck,
                    dirtyCheck,
                    closableCheck),
            },
        };

        return GallerySectionHelper.Section("AdvancedTabStrip — Editor 模式（Sticky Pin + 横向拖拽）", body, eventLog);
    }

    private static Control BuildDefaultAdvancedTabStripSection()
    {
        var strip = new AdvancedTabStrip
        {
            Variant = TabVariant.Default,
        };

        void ResetItems()
        {
            strip.Items.Clear();
            strip.Items.Add(CreateStripItem("Build", AllIconsKeys.Actions.RunAll, pinned: true, dirty: false));
            strip.Items.Add(CreateStripItem("Debug", AllIconsKeys.Actions.Lightning, pinned: false, dirty: false));
            strip.Items.Add(CreateStripItem("Tests", AllIconsKeys.Actions.Generated, pinned: false, dirty: false));
            strip.Items.Add(CreateStripItem("Profiler", AllIconsKeys.Actions.Highlighting, pinned: false, dirty: false));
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
            "AdvancedTabStrip — Default 模式",
            GallerySectionHelper.PanelFrame(strip));
    }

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

        return GallerySectionHelper.Section("TabStrip（轻量不可关闭 + TabAssist）", body, status);
    }

    private static AdvancedTabStripItem CreateStripItem(string title, IconKey icon, bool pinned, bool dirty) =>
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
        <!-- 高级标签条：支持 Sticky Pin 冻结容器、弹性占比封顶与分区内横向拖拽调序 -->
        <jewel:AdvancedTabStrip Variant="Editor"
                                IsActive="{Binding IsGroupActive}"
                                CanReorderTabs="True"
                                MaxPinnedWidthRatio="0.5"
                                TabClosing="OnTabClosing"
                                TabClosed="OnTabClosed"
                                TabReordered="OnTabReordered">
            <jewel:AdvancedTabStripItem Content="Decorations.cs"
                                        IconKey="{x:Static jewel:AllIconsKeys+Actions.Generated}"
                                        IsPinned="{Binding IsPinned}"
                                        IsDirty="{Binding IsDirty}" />
        </jewel:AdvancedTabStrip>

        <!-- 不可关闭轻量标签条 + TabAssist -->
        <TabStrip jewel:TabAssist.ShowDivider="True"
                  jewel:TabAssist.IsActive="{Binding IsPaneFocused}"
                  ItemsSource="{Binding Views}"
                  SelectedIndex="0" />
        ```

        - `AdvancedTabStrip` 将 `IsPinned="True"` 的标签冻结在左侧固定容器并绘制 `1px` 竖向分隔线，普通标签在其右侧独立横向滚动并硬裁切穿过。
        - 当两侧标签同时过多时，固定区按 `MaxPinnedWidthRatio`（默认 `0.5`）弹性封顶，左右双视口支持各自独立的滚轮与拖拽边缘自动滚屏。
        - 支持分区内左键横向拖拽换位（`Esc` 无损回滚）、`Alt + Left/Right` 键盘调序、中键关闭、`TabClosing` / `TabClosed` / `TabReordered` 事件及可选 `LeftContent` / `RightContent`。
        """;
}
