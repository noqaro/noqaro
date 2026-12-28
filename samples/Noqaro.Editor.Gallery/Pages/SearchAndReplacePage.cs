using Avalonia.Controls;
using Noqaro.Controls.Editor.TreeSitter;
using Noqaro.Editor.Gallery.Controls;
using Noqaro.Text;

namespace Noqaro.Editor.Gallery.Pages;

public sealed class SearchAndReplacePage : EditorGalleryPageView
{
    private readonly EditorSession _session;
    private readonly EditorView _editor;
    private readonly EditorTelemetryStrip _telemetry;

    public SearchAndReplacePage()
    {
        _session = EditorSession.Create(new ReplicaId(1), Rope.FromChars(SampleCode));
        Disposables.Add(_session);
        Disposables.Add(new TreeSitterService(_session.Document, EditorGalleryControls.TryGrammar("csharp")));

        _editor = new EditorView
        {
            Session = _session,
            Options = EditorViewOptions.Default with { FontSize = 13.5 }
        };
        _telemetry = new EditorTelemetryStrip(_editor, "按 Ctrl+F / Ctrl+H 打开查找替换条");
        Disposables.Add(_telemetry);

        Button openFindBtn = EditorGalleryControls.ActionButton("打开查找", "Ctrl+F", () =>
        {
            _session.OpenSearch(expandReplace: false);
            _telemetry.ReportResult("已打开查找栏");
        });

        Button regexBtn = EditorGalleryControls.ActionButton("正则捕获组示例", null, () =>
        {
            _session.OpenSearch(expandReplace: true);
            _session.SetSearchOptions(new SearchOptions(UseRegex: true));
            _session.SetSearchQuery(@"(\w+)Count\b");
            _session.SetSearchReplacement("$1Total");
            int count = _session.Current.Search.Value is SearchOpen open ? open.Matches.Length : 0;
            _telemetry.ReportResult($"正则匹配 {count} 处，可替换为 $1Total");
        });

        Button preserveCaseBtn = EditorGalleryControls.ActionButton("保留大小写替换", null, () =>
        {
            _session.OpenSearch(expandReplace: true);
            _session.SetSearchOptions(new SearchOptions(MatchCase: false, PreserveCase: true));
            _session.SetSearchQuery("order");
            _session.SetSearchReplacement("invoice");
            _session.ReplaceAllMatches();
            _telemetry.ReportResult("order / Order / ORDER 已按原大小写替换为 invoice / Invoice / INVOICE");
        });

        Button inSelectionBtn = EditorGalleryControls.ActionButton("仅在选区内查找", null, () =>
        {
            Rope text = _session.Current.Text;
            var scope = new Interval<ByteOffset>(text.GetLineSpan(3).Start, text.GetLineSpan(8).End);
            _session.Execute(new SetSelections(SelectionSet.Single(new SelectionRange(scope.Start, scope.End))));
            _session.OpenSearch(expandReplace: false);
            _session.SetSearchOptions(new SearchOptions(SearchInSelection: true));
            _session.SetSearchQuery("Count");
            int count = _session.Current.Search.Value is SearchOpen open ? open.Matches.Length : 0;
            _telemetry.ReportResult($"选区内命中 {count} 处");
        });

        Button resetBtn = EditorGalleryControls.ActionButton("重置文本", null, () =>
        {
            _session.CloseSearch();
            _session.Execute(SelectAllText.Instance);
            _session.Execute(new InsertText(Rope.FromChars(SampleCode)));
            _telemetry.ReportResult("已重置");
        });

        Control controlsCard = EditorGalleryControls.SurfaceCard(
            EditorGalleryControls.WrapRow(openFindBtn, regexBtn, preserveCaseBtn, inSelectionBtn, resetBtn));

        InitializePage(
            "查找与替换",
            "搜索与差异",
            "内置查找与替换工具栏，支持大小写匹配、全词匹配、正则表达式捕获组、保留大小写替换与选区限定搜索。",
            controlsCard,
            _editor,
            _telemetry,
            DocsMarkdown);
    }

    private const string SampleCode = """
        public sealed class OrderTracker
        {
            public const string DEFAULT_ORDER_TAG = "ORDER_PRIMARY";

            public int orderCount = 12;
            public int itemCount = 34;
            public int retryCount = 3;

            public string DescribeOrder(string orderName)
            {
                return $"{DEFAULT_ORDER_TAG}: {orderName} (orderCount={orderCount})";
            }
        }
        """;

    private const string DocsMarkdown = """
        ### 用法

        ```csharp
        // 打开内置查找/替换条
        session.OpenSearch(expandReplace: true);

        // 配置查找选项并执行替换
        session.SetSearchOptions(new SearchOptions(
            MatchCase: false,
            WholeWord: false,
            UseRegex: true,
            PreserveCase: true,
            SearchInSelection: false));
        session.SetSearchQuery(@"(\w+)Count\b");
        session.SetSearchReplacement("$1Total");
        session.ReplaceAllMatches();
        ```
        """;
}
