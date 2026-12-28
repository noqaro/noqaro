using Avalonia.Controls;
using Noqaro.Controls.Editor.TreeSitter;
using Noqaro.Editor.Gallery.Controls;
using Noqaro.Text;

namespace Noqaro.Editor.Gallery.Pages;

public sealed class LayoutOptionsPage : EditorGalleryPageView
{
    private readonly EditorSession _session;
    private readonly EditorView _editor;
    private readonly EditorTelemetryStrip _telemetry;

    public LayoutOptionsPage()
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
                WrapMode = EditorWrapMode.Viewport,
                ShowWhitespace = true,
                Rulers = [60, 80]
            }
        };
        _telemetry = new EditorTelemetryStrip(_editor, "就绪");
        Disposables.Add(_telemetry);

        var wrapCheck = new CheckBox { Content = "自动折行", IsChecked = true };
        wrapCheck.IsCheckedChanged += (_, _) =>
            _editor.Options = _editor.Options with
            {
                WrapMode = wrapCheck.IsChecked == true ? EditorWrapMode.Viewport : EditorWrapMode.Off
            };

        var wsCheck = new CheckBox { Content = "显示空白字符", IsChecked = true };
        wsCheck.IsCheckedChanged += (_, _) =>
            _editor.Options = _editor.Options with { ShowWhitespace = wsCheck.IsChecked == true };

        var rulerCheck = new CheckBox { Content = "列标尺 (60 / 80)", IsChecked = true };
        rulerCheck.IsCheckedChanged += (_, _) =>
            _editor.Options = _editor.Options with { Rulers = rulerCheck.IsChecked == true ? [60, 80] : [] };

        var lineNumMode = new ComboBox
        {
            ItemsSource = new[] { "绝对行号", "相对行号", "隐藏行号" },
            SelectedIndex = 0,
            MinWidth = 110
        };
        lineNumMode.SelectionChanged += (_, _) =>
        {
            _editor.Options = lineNumMode.SelectedIndex switch
            {
                1 => _editor.Options with { ShowLineNumbers = true, RelativeLineNumbers = true },
                2 => _editor.Options with { ShowLineNumbers = false },
                _ => _editor.Options with { ShowLineNumbers = true, RelativeLineNumbers = false }
            };
        };

        Control controlsCard = EditorGalleryControls.SurfaceCard(
            EditorGalleryControls.WrapRow(wrapCheck, wsCheck, rulerCheck, lineNumMode));

        InitializePage(
            "折行、空白与标尺",
            "排版与导航",
            "通过 EditorViewOptions 配置自动折行、空白字符可见性、垂直列标尺以及绝对/相对行号。",
            controlsCard,
            _editor,
            _telemetry,
            DocsMarkdown);
    }

    private const string SampleCode =
        "public sealed class ReportFormatter\n" +
        "{\n" +
        "\tpublic string FormatSummary(string title, int totalItems, double elapsedMilliseconds)\n" +
        "\t{\n" +
        "\t\t// 超长注释行示例：开启自动折行后会根据当前视口宽度折行，并保持悬挂缩进对齐，便于阅读长表达式与说明文本。\n" +
        "\t\treturn $\"[{title}] processed {totalItems} items in {elapsedMilliseconds:F2} ms (status: OK)\";\n" +
        "\t}\n" +
        "}\n";

    private const string DocsMarkdown = """
        ### 用法

        ```csharp
        editor.Options = EditorViewOptions.Default with
        {
            WrapMode = EditorWrapMode.Viewport,
            ShowWhitespace = true,
            Rulers = [80, 120],
            ShowLineNumbers = true,
            RelativeLineNumbers = true
        };
        ```

        ### 选项说明

        | 属性 | 说明 |
        | :--- | :--- |
        | `WrapMode` | `Off`、`Viewport`（按视口折行）或 `Bounded`（按固定列宽折行） |
        | `ShowWhitespace` | 显示空格点与制表符箭头 |
        | `Rulers` | 在指定列宽处绘制垂直参考线 |
        | `RelativeLineNumbers` | 切换相对行号与绝对行号 |
        """;
}
