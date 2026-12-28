using Avalonia.Controls;
using Noqaro.Controls.Editor.TreeSitter;
using Noqaro.Editor.Gallery.Controls;
using Noqaro.Text;

namespace Noqaro.Editor.Gallery.Pages;

public sealed class BasicEditorPage : EditorGalleryPageView
{
    private readonly EditorView _editor;
    private readonly EditorTelemetryStrip _telemetry;
    private IDisposable? _syntaxSub;

    private static readonly (string Name, string LanguageId, string Code)[] Languages =
    [
        ("C#", "csharp",
            """
            namespace Noqaro.Samples;

            public sealed class OrderService
            {
                public decimal CalculateTotal(ReadOnlySpan<decimal> items, decimal discount = 0m)
                {
                    decimal sum = 0m;
                    foreach (decimal price in items)
                        sum += price;

                    return Math.Max(0m, sum - discount);
                }
            }
            """),
        ("TypeScript", "typescript",
            """
            export interface RequestOptions {
                readonly timeoutMs: number;
                readonly retries?: number;
            }

            export async function fetchJson<T>(url: string, options: RequestOptions): Promise<T> {
                const response = await fetch(url);
                if (!response.ok) {
                    throw new Error(`Request failed: ${response.status}`);
                }
                return (await response.json()) as T;
            }
            """),
        ("Rust", "rust",
            """
            pub struct Counter {
                value: i64,
            }

            impl Counter {
                pub fn new(initial: i64) -> Self {
                    Self { value: initial }
                }

                pub fn increment(&mut self, delta: i64) -> i64 {
                    self.value += delta;
                    self.value
                }
            }
            """),
        ("Python", "python",
            """
            from dataclasses import dataclass

            @dataclass(frozen=True)
            class Metric:
                name: str
                value: float

            def summarize(metrics: list[Metric]) -> dict[str, float]:
                return {m.name: round(m.value, 2) for m in metrics}
            """),
        ("Go", "go",
            "package main\n\nimport \"fmt\"\n\ntype Task struct {\n\tID\tint\n\tTitle\tstring\n}\n\nfunc main() {\n\tt := Task{ID: 1, Title: \"Index workspace\"}\n\tfmt.Printf(\"#%d: %s\\n\", t.ID, t.Title)\n}\n"),
        ("JSON", "json",
            """
            {
              "editor": {
                "fontSize": 13.5,
                "tabSize": 4,
                "insertSpaces": true,
                "readOnly": false
              }
            }
            """)
    ];

    public BasicEditorPage()
    {
        _editor = new EditorView
        {
            Options = EditorViewOptions.Default with
            {
                FontSize = 13.5,
                ShowLineNumbers = true
            }
        };
        _telemetry = new EditorTelemetryStrip(_editor, "C#");
        Disposables.Add(_telemetry);

        var langPicker = new ComboBox
        {
            ItemsSource = Languages.Select(l => l.Name).ToArray(),
            SelectedIndex = 0,
            MinWidth = 130
        };
        langPicker.SelectionChanged += (_, _) =>
        {
            if (langPicker.SelectedIndex >= 0)
                LoadLanguage(langPicker.SelectedIndex);
        };

        var fontSizePicker = new ComboBox
        {
            ItemsSource = new[] { "12 px", "13.5 px", "15 px", "17 px" },
            SelectedIndex = 1,
            MinWidth = 96
        };
        fontSizePicker.SelectionChanged += (_, _) =>
        {
            double size = fontSizePicker.SelectedIndex switch { 0 => 12.0, 2 => 15.0, 3 => 17.0, _ => 13.5 };
            _editor.Options = _editor.Options with { FontSize = size };
        };

        var readOnlyToggle = new CheckBox { Content = "只读模式" };
        readOnlyToggle.IsCheckedChanged += (_, _) =>
        {
            _editor.Session.IsReadOnly = readOnlyToggle.IsChecked == true;
            _telemetry.ReportResult(readOnlyToggle.IsChecked == true ? "只读" : "可编辑");
        };

        var autoPairsToggle = new CheckBox { Content = "括号与引号自动补全", IsChecked = true };
        autoPairsToggle.IsCheckedChanged += (_, _) =>
            _editor.Session.EditingOptions = _editor.Session.EditingOptions with { AutoClosePairs = autoPairsToggle.IsChecked == true };

        Control controlsCard = EditorGalleryControls.SurfaceCard(
            EditorGalleryControls.WrapRow(
                new TextBlock { Text = "语言", Classes = { "small", "info" }, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center },
                langPicker,
                new TextBlock { Text = "字号", Classes = { "small", "info" }, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center },
                fontSizePicker,
                readOnlyToggle,
                autoPairsToggle));

        LoadLanguage(0);

        InitializePage(
            "基础编辑器",
            "基础编辑",
            "使用 EditorView 与 EditorSession 搭建代码编辑器，支持语法高亮、字号、只读模式与自动补全括号。",
            controlsCard,
            _editor,
            _telemetry,
            DocsMarkdown);
    }

    private void LoadLanguage(int index)
    {
        var (name, languageId, code) = Languages[index];
        _syntaxSub?.Dispose();

        EditorSession oldSession = _editor.Session;
        var session = EditorSession.Create(new ReplicaId(1), Rope.FromChars(code));
        _editor.Session = session;
        oldSession.Dispose();

        _syntaxSub = new TreeSitterService(session.Document, EditorGalleryControls.TryGrammar(languageId));
        _telemetry.ReportResult($"已切换语言：{name}");
    }

    public override void Dispose()
    {
        _syntaxSub?.Dispose();
        _editor.Session.Dispose();
        base.Dispose();
    }

    private const string DocsMarkdown = """
        ### 用法

        ```csharp
        var session = EditorSession.Create(
            new ReplicaId(1),
            Rope.FromChars("public class Demo { }"));

        session.IsReadOnly = false;
        session.EditingOptions = TextEditingOptions.Default with
        {
            TabSize = 4,
            AutoClosePairs = true
        };

        var editor = new EditorView
        {
            Session = session,
            Options = EditorViewOptions.Default with { FontSize = 13.5 }
        };

        // 可选：接入 Tree-sitter 语法高亮
        TreeSitterRegistry.Default.TryGetByLanguageId("csharp", out TreeSitterGrammar? grammar);
        using var syntax = new TreeSitterService(session.Document, grammar);
        ```
        """;
}
