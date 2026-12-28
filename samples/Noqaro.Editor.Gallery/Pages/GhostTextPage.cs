using Avalonia.Controls;
using Noqaro.Controls.Editor.TreeSitter;
using Noqaro.Editor.Gallery.Controls;
using Noqaro.Text;

namespace Noqaro.Editor.Gallery.Pages;

public sealed class GhostTextPage : EditorGalleryPageView
{
    private readonly EditorSession _session;
    private readonly EditorView _editor;
    private readonly EditorTelemetryStrip _telemetry;

    public GhostTextPage()
    {
        _session = EditorSession.Create(new ReplicaId(1), Rope.FromChars(SampleCode));
        Disposables.Add(_session);
        Disposables.Add(new TreeSitterService(_session.Document, EditorGalleryControls.TryGrammar("csharp")));

        _editor = new EditorView
        {
            Session = _session,
            Options = EditorViewOptions.Default with { FontSize = 13.5 }
        };
        _telemetry = new EditorTelemetryStrip(_editor, "按 Tab 全部采纳，或按 Ctrl+Right 逐词采纳");
        Disposables.Add(_telemetry);

        Button singleLineBtn = EditorGalleryControls.ActionButton("单行建议", null, () =>
        {
            PlaceCaretOnReturnLine();
            _session.SetGhostText(new GhostText(_session.Current.Selections.Primary.Head, "items.Where(x => x > 0).Sum();"));
            _editor.FocusSurface();
            _telemetry.ReportResult("已展示单行幽灵文本");
        });

        Button multiLineBtn = EditorGalleryControls.ActionButton("多行建议", null, () =>
        {
            PlaceCaretOnReturnLine();
            _session.SetGhostText(new GhostText(
                _session.Current.Selections.Primary.Head,
                "items\n            .Where(static x => x > 0)\n            .Sum();"));
            _editor.FocusSurface();
            _telemetry.ReportResult("已展示多行幽灵文本");
        });

        Button acceptWordBtn = EditorGalleryControls.ActionButton("逐词采纳", "Ctrl+Right", () =>
        {
            _session.AcceptNextGhostWord();
            _editor.FocusSurface();
            _telemetry.ReportResult("已采纳一个词");
        });

        Button acceptAllBtn = EditorGalleryControls.ActionButton("全部采纳", "Tab", () =>
        {
            _session.AcceptGhostText();
            _editor.FocusSurface();
            _telemetry.ReportResult("已采纳全部建议");
        });

        Button clearBtn = EditorGalleryControls.ActionButton("清除建议", "Esc", () =>
        {
            _session.ClearGhostText();
            _editor.FocusSurface();
            _telemetry.ReportResult("已清除幽灵文本");
        });

        Control controlsCard = EditorGalleryControls.SurfaceCard(
            EditorGalleryControls.WrapRow(singleLineBtn, multiLineBtn, acceptWordBtn, acceptAllBtn, clearBtn));

        PlaceCaretOnReturnLine();
        _session.SetGhostText(new GhostText(
            _session.Current.Selections.Primary.Head,
            "items\n            .Where(static x => x > 0)\n            .Sum();"));

        InitializePage(
            "幽灵文本建议",
            "装饰与行内扩展",
            "在光标处以半透明虚拟文本呈现单行或多行补全建议，支持全部采纳、逐词采纳与一键取消。",
            controlsCard,
            _editor,
            _telemetry,
            DocsMarkdown);
    }

    private void PlaceCaretOnReturnLine()
    {
        Rope text = _session.Current.Text;
        Interval<ByteOffset> span = text.GetLineSpan(4);
        _session.Execute(new SetSelections(SelectionSet.Caret(span.End)));
    }

    private const string SampleCode = """
        public sealed class ScoreCalculator
        {
            public int SumPositive(IEnumerable<int> items)
            {
                return 
            }
        }
        """;

    private const string DocsMarkdown = """
        ### 用法

        ```csharp
        // 在指定偏移位置展示单行或多行幽灵文本
        ByteOffset caret = session.Current.Selections.Primary.Head;
        session.SetGhostText(new GhostText(
            caret,
            "items\n    .Where(x => x > 0)\n    .Sum();"));

        // 采纳或清除建议
        session.AcceptNextGhostWord(); // Ctrl+Right
        session.AcceptGhostText();     // Tab
        session.ClearGhostText();      // Esc
        ```
        """;
}
