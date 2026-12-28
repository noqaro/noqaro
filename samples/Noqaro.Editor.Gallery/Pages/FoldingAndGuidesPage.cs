using Avalonia.Controls;
using Noqaro.Controls.Editor.TreeSitter;
using Noqaro.Editor.Gallery.Controls;
using Noqaro.Text;

namespace Noqaro.Editor.Gallery.Pages;

public sealed class FoldingAndGuidesPage : EditorGalleryPageView
{
    private readonly EditorSession _session;
    private readonly EditorView _editor;
    private readonly EditorTelemetryStrip _telemetry;

    public FoldingAndGuidesPage()
    {
        _session = EditorSession.Create(new ReplicaId(1), Rope.FromChars(SampleCode));
        Disposables.Add(_session);
        Disposables.Add(new TreeSitterService(_session.Document, EditorGalleryControls.TryGrammar("csharp")));

        _editor = new EditorView
        {
            Session = _session,
            Options = EditorViewOptions.Default with
            {
                FontSize = 13.5,
                ShowIndentGuides = true,
                ColorizeBracketPairs = true
            }
        };
        _telemetry = new EditorTelemetryStrip(_editor, "就绪");
        Disposables.Add(_telemetry);

        var indentCheck = new CheckBox { Content = "缩进引导线", IsChecked = true };
        indentCheck.IsCheckedChanged += (_, _) =>
            _editor.Options = _editor.Options with { ShowIndentGuides = indentCheck.IsChecked == true };

        var rainbowCheck = new CheckBox { Content = "彩虹括号", IsChecked = true };
        rainbowCheck.IsCheckedChanged += (_, _) =>
            _editor.Options = _editor.Options with { ColorizeBracketPairs = rainbowCheck.IsChecked == true };

        Button foldAllBtn = EditorGalleryControls.ActionButton("全部折叠", null, () =>
        {
            _session.FoldAll();
            _telemetry.ReportResult("已折叠所有代码块");
        });

        Button unfoldAllBtn = EditorGalleryControls.ActionButton("全部展开", null, () =>
        {
            _session.UnfoldAll();
            _telemetry.ReportResult("已展开所有代码块");
        });

        Control controlsCard = EditorGalleryControls.SurfaceCard(
            EditorGalleryControls.WrapRow(indentCheck, rainbowCheck, foldAllBtn, unfoldAllBtn));

        InitializePage(
            "代码折叠与括号辅助",
            "排版与导航",
            "支持按代码块折叠与展开，并可开启缩进引导线与嵌套括号配色。",
            controlsCard,
            _editor,
            _telemetry,
            DocsMarkdown);
    }

    private const string SampleCode = """
        namespace Noqaro.Samples;

        public sealed class ExpressionEvaluator
        {
            public int Evaluate(int[] values)
            {
                int result = 0;
                if (values.Length > 0)
                {
                    for (int i = 0; i < values.Length; i++)
                    {
                        if ((values[i] > 0) && ((values[i] % 2) == 0))
                        {
                            result += ((values[i] * (i + 1)) + 2);
                        }
                    }
                }
                return result;
            }

            public static bool IsBalanced(string text)
            {
                int depth = 0;
                foreach (char ch in text)
                {
                    if (ch == '(') depth++;
                    else if (ch == ')') depth--;
                    if (depth < 0) return false;
                }
                return depth == 0;
            }
        }
        """;

    private const string DocsMarkdown = """
        ### 用法

        接入 `new TreeSitterService(session.Document, grammar)` 后会自动提供代码折叠区间，也可以通过文档手动设置自定义折叠区间：

        ```csharp
        DocumentSnapshot snap = session.Document.Current;
        session.Document.SetFoldRegions(snap.Bind([
            new FoldRegion(new Interval<ByteOffset>(startOffset, endOffset))
        ]));

        // 批量折叠或展开
        session.FoldAll();
        session.UnfoldAll();
        ```

        #### 开启视觉辅助

        ```csharp
        editor.Options = EditorViewOptions.Default with
        {
            ShowIndentGuides = true,
            ColorizeBracketPairs = true
        };
        ```
        """;
}
