using Avalonia.Controls;
using Noqaro.Controls.Editor.TreeSitter;
using Noqaro.Editor.Gallery.Controls;
using Noqaro.Jewel.Controls;
using Noqaro.Text;

namespace Noqaro.Editor.Gallery.Pages;

public sealed class DiffEditorPage : EditorGalleryPageView
{
    private readonly DiffSession _diffSession;
    private readonly DiffEditorView _diffView;
    private readonly Badge _statusBadge;

    public DiffEditorPage()
    {
        _diffSession = DiffSession.Create(Rope.FromChars(OriginalCode), Rope.FromChars(ModifiedCode));
        Disposables.Add(_diffSession);
        Disposables.Add(new TreeSitterService(_diffSession.OriginalDocument, EditorGalleryControls.TryGrammar("csharp")));
        Disposables.Add(new TreeSitterService(_diffSession.ModifiedDocument, EditorGalleryControls.TryGrammar("csharp")));

        _diffView = new DiffEditorView
        {
            Session = _diffSession,
            Options = EditorViewOptions.Default with { FontSize = 13.0 }
        };

        _statusBadge = new Badge { Classes = { "blue-secondary" }, Text = $"共 {_diffSession.Hunks.Length} 处差异块" };

        var modeSeg = new SegmentedControl
        {
            ItemsSource = new[] { "并排对比", "内联对比" },
            SelectedIndex = 0
        };
        modeSeg.SelectionChanged += (_, _) =>
            _diffSession.SetViewMode(modeSeg.SelectedIndex == 1 ? DiffViewMode.Inline : DiffViewMode.SideBySide);

        var ignoreWsCheck = new CheckBox { Content = "忽略空白差异" };
        ignoreWsCheck.IsCheckedChanged += (_, _) =>
        {
            _diffSession.SetIgnoreWhitespace(ignoreWsCheck.IsChecked == true);
            RefreshBadge();
        };

        Button prevBtn = EditorGalleryControls.ActionButton("上一差异", "Alt+F5", () =>
        {
            _diffSession.NavigatePreviousHunk();
            RefreshBadge();
        });

        Button nextBtn = EditorGalleryControls.ActionButton("下一差异", "F5", () =>
        {
            _diffSession.NavigateNextHunk();
            RefreshBadge();
        });

        Button revertBtn = EditorGalleryControls.ActionButton("还原当前块", null, () =>
        {
            bool changed = _diffSession.RevertHunkAtCaret();
            RefreshBadge(changed ? "已还原当前差异块" : "请先将光标定位到差异块内");
        });

        Button acceptBtn = EditorGalleryControls.ActionButton("接受当前块", null, () =>
        {
            bool changed = _diffSession.AcceptHunkAtCaret();
            RefreshBadge(changed ? "已接受当前差异块" : "请先将光标定位到差异块内");
        });

        Control controlsCard = EditorGalleryControls.SurfaceCard(
            EditorGalleryControls.WrapRow(modeSeg, ignoreWsCheck, prevBtn, nextBtn, revertBtn, acceptBtn));

        var footer = EditorGalleryControls.SurfaceCard(
            EditorGalleryControls.WrapRow(_statusBadge),
            new Avalonia.Thickness(14, 7));

        InitializePage(
            "差异对比视图",
            "搜索与差异",
            "使用 DiffEditorView 与 DiffSession 对比两份文档，支持并排/内联切换、忽略空白与逐块还原或接受。",
            controlsCard,
            _diffView,
            footer,
            DocsMarkdown,
            splitFraction: 0.64);
    }

    private void RefreshBadge(string? message = null)
    {
        int count = _diffSession.Hunks.Length;
        _statusBadge.Text = message is null ? $"共 {count} 处差异块" : $"{message}（剩余 {count} 处）";
    }

    private const string OriginalCode = """
        public sealed class CachePolicy
        {
            public TimeSpan SlidingExpiration { get; init; } = TimeSpan.FromMinutes(5);
            public int MaxEntries { get; init; } = 512;

            public bool ShouldEvict(int currentCount)
            {
                return currentCount > MaxEntries;
            }
        }
        """;

    private const string ModifiedCode = """
        public sealed class CachePolicy
        {
            public TimeSpan SlidingExpiration { get; init; } = TimeSpan.FromMinutes(15);
            public TimeSpan AbsoluteExpiration { get; init; } = TimeSpan.FromHours(1);
            public int MaxEntries { get; init; } = 2048;

            public bool ShouldEvict(int currentCount, bool isMemoryPressure)
            {
                return isMemoryPressure || currentCount >= MaxEntries;
            }
        }
        """;

    private const string DocsMarkdown = """
        ### 用法

        ```csharp
        var diffSession = DiffSession.Create(
            Rope.FromChars(originalText),
            Rope.FromChars(modifiedText));

        var diffView = new DiffEditorView
        {
            Session = diffSession
        };

        // 切换模式与空白选项
        diffSession.SetViewMode(DiffViewMode.Inline);
        diffSession.SetIgnoreWhitespace(true);

        // 导航与逐块处理
        diffSession.NavigateNextHunk();
        diffSession.RevertHunkAtCaret();
        diffSession.AcceptHunkAtCaret();
        ```
        """;
}
