using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Noqaro.Controls.Editor.TreeSitter;
using Noqaro.Editor.Gallery.Controls;
using Noqaro.Jewel.Controls;
using Noqaro.Text;

namespace Noqaro.Editor.Gallery.Pages;

public sealed class SharedDocumentPage : EditorGalleryPageView
{
    private readonly EditorDocument _document;
    private readonly EditorSession _leftSession;
    private readonly EditorSession _rightSession;

    public SharedDocumentPage()
    {
        _document = EditorDocument.Create(new ReplicaId(1), Rope.FromChars(SampleCode));
        _leftSession = new EditorSession(_document);
        _rightSession = new EditorSession(_document);
        Disposables.Add(_leftSession);
        Disposables.Add(_rightSession);
        Disposables.Add(_document);
        Disposables.Add(new TreeSitterService(_document, EditorGalleryControls.TryGrammar("csharp")));

        var leftEditor = new EditorView
        {
            Session = _leftSession,
            Options = EditorViewOptions.Default with { FontSize = 13.0 }
        };
        var rightEditor = new EditorView
        {
            Session = _rightSession,
            Options = EditorViewOptions.Default with { FontSize = 13.0 }
        };

        var telemetry = new EditorTelemetryStrip(leftEditor, "两个视图共享同一 EditorDocument");
        Disposables.Add(telemetry);

        var split = new SplitLayout
        {
            Orientation = Orientation.Horizontal,
            SplitFraction = 0.5,
            MinFirstSize = 200,
            MinSecondSize = 200,
            First = leftEditor,
            Second = rightEditor
        };

        var hintBar = EditorGalleryControls.SurfaceCard(
            new TextBlock
            {
                Text = "在左侧或右侧任意编辑器中输入，另一侧会实时同步文档内容，同时保留各自独立的游标、选区与滚动位置。",
                Classes = { "info" },
                TextWrapping = Avalonia.Media.TextWrapping.Wrap
            },
            new Thickness(14, 10));

        InitializePage(
            "文档共享与分屏",
            "基础编辑",
            "多个 EditorSession 可绑定到同一个 EditorDocument，用于实现分屏编辑或多视图联动。",
            hintBar,
            split,
            telemetry,
            DocsMarkdown,
            splitFraction: 0.62);
    }

    private const string SampleCode = """
        namespace Noqaro.Samples;

        public sealed class DocumentViewSample
        {
            private readonly List<string> _items = [];

            public void Add(string item)
            {
                if (!string.IsNullOrWhiteSpace(item))
                    _items.Add(item.Trim());
            }

            public IReadOnlyList<string> Snapshot() => _items.AsReadOnly();
        }
        """;

    private const string DocsMarkdown = """
        ### 用法

        先创建一个共享的 `EditorDocument`，再为每个视图创建独立的 `EditorSession`：

        ```csharp
        var document = EditorDocument.Create(
            new ReplicaId(1),
            Rope.FromChars(sourceText));

        var leftSession = new EditorSession(document);
        var rightSession = new EditorSession(document);

        leftEditor.Session = leftSession;
        rightEditor.Session = rightSession;
        ```

        - 文档内容、语法高亮、诊断与折叠定义由 `EditorDocument` 共享。
        - 光标、选区、搜索状态与滚动位置由各自的 `EditorSession` 与 `EditorView` 独立维护。
        """;
}
