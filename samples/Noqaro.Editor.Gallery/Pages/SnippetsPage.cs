using Avalonia.Controls;
using Noqaro.Controls.Editor.TreeSitter;
using Noqaro.Editor.Gallery.Controls;
using Noqaro.Text;

namespace Noqaro.Editor.Gallery.Pages;

public sealed class SnippetsPage : EditorGalleryPageView
{
    private readonly EditorSession _session;
    private readonly EditorView _editor;
    private readonly EditorTelemetryStrip _telemetry;

    public SnippetsPage()
    {
        _session = EditorSession.Create(new ReplicaId(1), Rope.FromChars(SampleCode));
        Disposables.Add(_session);
        Disposables.Add(new TreeSitterService(_session.Document, EditorGalleryControls.TryGrammar("csharp")));

        _editor = new EditorView
        {
            Session = _session,
            Options = EditorViewOptions.Default with { FontSize = 13.5 }
        };
        _telemetry = new EditorTelemetryStrip(_editor, "就绪");
        Disposables.Add(_telemetry);

        Button snippetBtn = EditorGalleryControls.ActionButton("插入方法代码片段", "Tab 跳转", () =>
        {
            Rope text = _session.Current.Text;
            ByteOffset insertAt = text.GetLineSpan(text.LineCount - 1).Start;
            _session.Execute(new SetSelections(SelectionSet.Caret(insertAt)));
            _session.InsertSnippet(
                "\n    public ${1:Task<int>} ${2:ExecuteAsync}(${3:CancellationToken ct})\n    {\n        $0\n    }\n");
            _editor.FocusSurface();
            _telemetry.ReportResult("已进入片段编辑：按 Tab / Shift+Tab 切换占位符");
        });

        Button linkedBtn = EditorGalleryControls.ActionButton("联动编辑变量名", "同步修改", () =>
        {
            Rope text = _session.Current.Text;
            var spans = new List<Interval<ByteOffset>>();
            ByteOffset cursor = ByteOffset.Zero;
            while (text.TryFindNext("totalCount"u8, cursor, wrapAround: false, out Interval<ByteOffset> hit))
            {
                spans.Add(hit);
                cursor = hit.End;
            }

            if (spans.Count > 0)
            {
                _session.BeginLinkedEdit([.. spans]);
                _editor.FocusSurface();
                _telemetry.ReportResult($"已联动 {spans.Count} 处标识符，直接键入即可同步修改");
            }
        });

        Button nextStopBtn = EditorGalleryControls.ActionButton("下一占位符", "Tab", () =>
        {
            _session.StepTabstop(1);
            _editor.FocusSurface();
        });

        Button exitBtn = EditorGalleryControls.ActionButton("结束联动 / 片段", "Esc", () =>
        {
            _session.CancelTabstops();
            _editor.FocusSurface();
            _telemetry.ReportResult("已退出片段模式");
        });

        Control controlsCard = EditorGalleryControls.SurfaceCard(
            EditorGalleryControls.WrapRow(snippetBtn, linkedBtn, nextStopBtn, exitBtn));

        InitializePage(
            "代码片段与联动编辑",
            "基础编辑",
            "通过 InsertSnippet 插入带占位符的代码模板，或用 BeginLinkedEdit 同步修改多处关联文本。",
            controlsCard,
            _editor,
            _telemetry,
            DocsMarkdown);
    }

    private const string SampleCode = """
        public sealed class BatchProcessor
        {
            public int Process(int totalCount)
            {
                int remaining = totalCount;
                while (remaining > 0)
                    remaining--;

                return totalCount;
            }
        }
        """;

    private const string DocsMarkdown = """
        ### 用法

        #### 插入代码片段

        ```csharp
        session.InsertSnippet(
            "public ${1:void} ${2:Run}(${3:int value})\n{\n    $0\n}");
        ```

        插入后，用户可按 `Tab` / `Shift+Tab` 在占位符间跳转，按 `Esc` 退出。

        #### 联动编辑

        ```csharp
        session.BeginLinkedEdit([span1, span2, span3]);
        ```

        修改其中任意一处区间时，其余关联区间会自动保持同步。
        """;
}
