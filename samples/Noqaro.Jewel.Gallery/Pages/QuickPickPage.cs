using Avalonia.Controls;
using Noqaro.Jewel.Controls;
using Noqaro.Jewel.Gallery.Controls;
using Noqaro.Jewel.Icons;

namespace Noqaro.Jewel.Gallery.Pages;

public sealed class QuickPickPage : GalleryPageView
{
    public QuickPickPage()
        : base(
            "QuickPick",
            "Inputs & Selection",
            "对齐 JetBrains Int UI 规范的快速选择器与 Action Popup：100% 复用官方 ListBox / ListBoxItem / PopupAd 主题，零新增资源键，支持居中标题、分组与图标槽对齐、禁用项跳过及原地异步反馈。",
            BuildPlayground(),
            DocsMarkdown)
    {
    }

    private static Control BuildPlayground()
    {
        var status = new TextBlock
        {
            Text = "点击任意演示按钮呼出无标题栏浮层（失焦或按 Esc 自动关闭），也可直接在下方内联预览中交互。",
            Classes = { "small", "info" },
        };

        // 1. Action Popup (Compact, Centered Title, No Search)
        var actionBtn = new Button { Content = "1. Action Popup（新建文件）", Classes = { "default" } };
        actionBtn.Click += async (_, _) =>
        {
            var picked = await QuickPick.ShowAsync(
                CreateNewFileItems(),
                owner: actionBtn,
                options: new QuickPickOptions<string>
                {
                    Title = "新建文件",
                    FilterMode = QuickPickFilterMode.Auto,
                    Width = 300,
                });
            status.Text = picked is not null ? $"[Action Popup] 已选择：{picked.Title} ({picked.Value})" : "已取消";
        };

        // 2. Grouped Action Popup + Icon Gutter + PopupAd (VCS style)
        var groupedBtn = new Button { Content = "2. 分组 + 图标槽 + PopupAd" };
        groupedBtn.Click += async (_, _) =>
        {
            var picked = await QuickPick.ShowAsync(
                CreateVcsItems(),
                owner: groupedBtn,
                options: new QuickPickOptions<string>
                {
                    Title = "VCS Operations",
                    AdText = "Hold Shift to run with additional options",
                    FilterMode = QuickPickFilterMode.Never,
                    Width = 310,
                });
            status.Text = picked is not null ? $"[Grouped Popup] 已执行：{picked.Title}" : "已取消";
        };

        // 3. Pure Searchable Popup (Tool Windows style)
        var searchBtn = new Button { Content = "3. 纯搜索选择（无标题）" };
        searchBtn.Click += async (_, _) =>
        {
            var picked = await QuickPick.ShowAsync(
                CreateToolWindowItems(),
                owner: searchBtn,
                options: new QuickPickOptions<string>
                {
                    SearchPlaceholder = "Search tool windows...",
                    FilterMode = QuickPickFilterMode.Always,
                    Width = 320,
                });
            status.Text = picked is not null ? $"[Search Popup] 已打开：{picked.Title}" : "已取消";
        };

        // 4. Titled Searchable Popup + Disabled Item + In-Place Feedback + PopupAd (Open With style)
        var feedbackBtn = new Button { Content = "4. 打开方式（原地反馈 + 禁用项）" };
        feedbackBtn.Click += async (_, _) =>
        {
            var picked = await QuickPick.ShowAsync(
                CreateOpenWithItems(),
                owner: feedbackBtn,
                options: new QuickPickOptions<string>
                {
                    Title = "打开方式",
                    Subtitle = "Untitled-1.txt",
                    SearchPlaceholder = "筛选编辑器…",
                    AdText = "可在「设置 → 文件类型」中配置默认打开方式",
                    FilterMode = QuickPickFilterMode.Always,
                    Width = 420,
                    OnSelectAsync = (item, _) => item.Value switch
                    {
                        "todo" => ValueTask.FromResult<QuickPickFeedback?>(
                            QuickPickFeedback.Warning("该文件已由文本编辑器打开，不同文档模型无法同时同步状态。")),
                        "broken" => ValueTask.FromResult<QuickPickFeedback?>(
                            QuickPickFeedback.Error("解码器无法解析此文件，已从候选中移除。", removeSelectedItem: true)),
                        _ => ValueTask.FromResult<QuickPickFeedback?>(null),
                    },
                });
            status.Text = picked is not null ? $"[Open With] 已打开：{picked.Title}" : "已取消";
        };

        // Inline live previews side-by-side (QuickPick renders its own official PopupContainer frame & shadow)
        var previewAction = new QuickPick
        {
            Title = "新建文件",
            FilterMode = QuickPickFilterMode.Auto,
            Width = 280,
        };
        previewAction.SetItems(CreateNewFileItems());
        previewAction.Completed += (_, item) =>
            status.Text = item is not null ? $"[内联 Action Popup] 选中：{item.Title}" : "内联预览：Esc";

        var previewVcs = new QuickPick
        {
            Title = "VCS Operations",
            AdText = "Hold Shift to run with options",
            FilterMode = QuickPickFilterMode.Never,
            Width = 300,
        };
        previewVcs.SetItems(CreateVcsItems());
        previewVcs.Completed += (_, item) =>
            status.Text = item is not null ? $"[内联分组 Popup] 选中：{item.Title}" : "内联预览：Esc";

        return GallerySectionHelper.PageStack(
            GallerySectionHelper.Section(
                "交互弹层（点击呼出真实无标题栏浮层）",
                new StackPanel
                {
                    Spacing = 12,
                    Children =
                    {
                        GallerySectionHelper.WrapRow(actionBtn, groupedBtn, searchBtn, feedbackBtn),
                        status,
                    },
                }),
            GallerySectionHelper.Section(
                "内联静态形态预览（嵌入 PopupContainer）",
                GallerySectionHelper.WrapRow(
                    new PopupContainer { Content = previewAction },
                    new PopupContainer { Content = previewVcs })));
    }

    private static QuickPickItem<string>[] CreateNewFileItems() =>
    [
        new(".txt", "文本文档", AllIconsKeys.General.Edit, Detail: ".txt"),
        new(".noqtodo", "待办清单", AllIconsKeys.General.ShowAsTree, Detail: ".noqtodo"),
        new(".locked", "只读归档（禁用）", AllIconsKeys.Status.Warning, Detail: ".arc", IsEnabled: false, Tooltip: "当前工作区不支持创建只读归档"),
    ];

    private static QuickPickItem<string>[] CreateVcsItems() =>
    [
        new("commit", "Commit...", AllIconsKeys.General.Edit, Detail: "Ctrl+K", Group: "Git"),
        new("commit-file", "Commit File...", Icon: null, Group: "Git"),
        new("rollback", "Rollback...", AllIconsKeys.General.Undo, Detail: "Ctrl+Alt+Z", Group: "Git"),
        new("history", "Show History...", AllIconsKeys.General.Refresh, Group: "Local History"),
        new("label", "Put Label...", Icon: null, Group: "Local History"),
    ];

    private static QuickPickItem<string>[] CreateToolWindowItems() =>
    [
        new("explorer", "Explorer", AllIconsKeys.General.ShowAsTree, Detail: "Alt+1"),
        new("terminal", "Terminal", AllIconsKeys.General.Layout, Detail: "Alt+2"),
        new("search", "Search", AllIconsKeys.General.Search, Detail: "Ctrl+Shift+F"),
        new("settings", "Settings", AllIconsKeys.General.Settings, Detail: "Ctrl+,"),
    ];

    private static QuickPickItem<string>[] CreateOpenWithItems() =>
    [
        new("text", "文本编辑器", AllIconsKeys.General.Edit, Detail: "内置", Group: "匹配此文件"),
        new("todo", "待办看板（模拟冲突）", AllIconsKeys.General.ShowAsTree, Detail: "Todo 扩展", Group: "其他编辑器"),
        new("broken", "损坏解码器（选中后移除）", AllIconsKeys.Status.Warning, Detail: "实验性", Group: "其他编辑器"),
        new("summary", "待办统计（只读禁用）", AllIconsKeys.General.EditorPreview, Detail: "Todo 扩展", Group: "其他编辑器", IsEnabled: false, Tooltip: "只读视图不支持新建或编辑"),
    ];

    private const string DocsMarkdown = """
        ```csharp
        // 1. 轻量 Action Popup（≤6 项自动隐藏搜索框，居中标题无分割线）
        var picked = await dialogs.PickAsync(
            [
                new QuickPickItem<string>(".txt", "文本文档", AllIconsKeys.General.Edit, Detail: ".txt"),
                new QuickPickItem<string>(".noqtodo", "待办清单", AllIconsKeys.General.ShowAsTree, Detail: ".noqtodo"),
            ],
            new QuickPickOptions<string>
            {
                Title = "新建文件",
                FilterMode = QuickPickFilterMode.Auto,
            });

        // 2. 分组 + PopupAd + 原地异步反馈
        var editor = await dialogs.PickAsync(
            items,
            new QuickPickOptions<EditorId>
            {
                Title = "打开方式",
                Subtitle = "Untitled-1.txt",
                AdText = "可在「设置 → 文件类型」中配置默认打开方式",
                FilterMode = QuickPickFilterMode.Always,
                Width = 420,
                OnSelectAsync = async (item, ct) => await TryOpenAsync(item.Value, ct),
            });
        ```
        """;
}
