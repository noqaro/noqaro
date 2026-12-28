using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Noqaro.Controls.Editor.TreeSitter;
using Noqaro.Editor.Gallery.Controls;
using Noqaro.Jewel.Controls;
using Noqaro.Text;

namespace Noqaro.Editor.Gallery.Pages;

public sealed class BlockZonesPage : EditorGalleryPageView
{
    private readonly EditorSession _session;
    private readonly EditorView _editor;
    private readonly EditorTelemetryStrip _telemetry;
    private bool _showingBlocks = true;

    public BlockZonesPage()
    {
        _session = EditorSession.Create(new ReplicaId(1), Rope.FromChars(SampleCode));
        Disposables.Add(_session);
        Disposables.Add(new TreeSitterService(_session.Document, EditorGalleryControls.TryGrammar("csharp")));

        _editor = new EditorView
        {
            Session = _session,
            Options = EditorViewOptions.Default with { FontSize = 13.5 },
            BlockTemplate = new FuncDataTemplate<object>((payload, _) => payload switch
            {
                InlineReviewNote note => new Border
                {
                    Margin = new Thickness(0, 4, 16, 4),
                    Child = new InlineBanner
                    {
                        Severity = note.Severity,
                        Header = note.Header,
                        Text = note.Message,
                        IsClosable = false
                    }
                },
                _ => new TextBlock { Text = payload?.ToString() }
            })
        };
        _telemetry = new EditorTelemetryStrip(_editor, "行间区块随代码滚动自动布局");
        Disposables.Add(_telemetry);

        Button toggleBtn = EditorGalleryControls.ActionButton("显示 / 隐藏行间区块", null, () =>
        {
            _showingBlocks = !_showingBlocks;
            if (_showingBlocks) ApplyBlocks();
            else _session.ClearBlocks();
            _telemetry.ReportResult(_showingBlocks ? "已显示 2 个行间区块" : "已清除行间区块");
        });

        Control controlsCard = EditorGalleryControls.SurfaceCard(EditorGalleryControls.WrapRow(toggleBtn));

        ApplyBlocks();

        InitializePage(
            "行间自定义区块",
            "装饰与行内扩展",
            "在指定代码行的上方或下方嵌入任意 Avalonia 控件，适用于测试结果、审查评论或诊断详情卡片。",
            controlsCard,
            _editor,
            _telemetry,
            DocsMarkdown);
    }

    private void ApplyBlocks()
    {
        DocumentSnapshot snap = _session.Document.Current;
        _session.SetBlocks(snap.Bind([
            new BlockZone(
                "test-pass",
                2,
                BlockPlacement.AboveLine,
                new InlineReviewNote(BannerSeverity.Success, "测试通过", "ParseConfig_ValidInput 在 1.8 ms 内通过。")),
            new BlockZone(
                "review-note",
                6,
                BlockPlacement.BelowLine,
                new InlineReviewNote(BannerSeverity.Warning, "代码审查建议", "建议在此处校验 port 范围（1–65535），避免无效配置在运行时抛出异常。"))
        ]));
    }

    private sealed record InlineReviewNote(BannerSeverity Severity, string Header, string Message);

    private const string SampleCode = """
        public sealed class ConfigLoader
        {
            public ServerConfig ParseConfig(string host, int port)
            {
                if (string.IsNullOrWhiteSpace(host))
                    throw new ArgumentException("Host is required.", nameof(host));

                return new ServerConfig(host.Trim(), port);
            }
        }

        public sealed record ServerConfig(string Host, int Port);
        """;

    private const string DocsMarkdown = """
        ### 用法

        通过 `EditorView.BlockTemplate` 渲染区块内容，并通过 `session.SetBlocks(...)` 指定插入行与位置：

        ```csharp
        editor.BlockTemplate = new FuncDataTemplate<object>((payload, _) =>
            new InlineBanner
            {
                Severity = BannerSeverity.Information,
                Header = "审查评论",
                Text = payload?.ToString()
            });

        DocumentSnapshot snap = session.Document.Current;
        session.SetBlocks(snap.Bind([
            new BlockZone("note-1", 6, BlockPlacement.BelowLine, "建议补充参数边界校验。")
        ]));
        ```
        """;
}
