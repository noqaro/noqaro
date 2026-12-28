using System.Collections.Immutable;
using Avalonia.Controls;
using Avalonia.Threading;
using Noqaro.Controls.Editor.TreeSitter;
using Noqaro.Editor.Gallery.Controls;
using Noqaro.Text;

namespace Noqaro.Editor.Gallery.Pages;

public sealed class DiagnosticsPage : EditorGalleryPageView
{
    private readonly EditorSession _session;
    private readonly EditorView _editor;
    private readonly EditorTelemetryStrip _telemetry;
    private CancellationTokenSource? _analysisCts;

    public DiagnosticsPage()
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
                ShowOverviewRuler = true
            }
        };
        _telemetry = new EditorTelemetryStrip(_editor, "就绪");
        Disposables.Add(_telemetry);

        Button applyAllBtn = EditorGalleryControls.ActionButton("展示各级别诊断", null, () =>
        {
            ApplyStaticDiagnostics();
            _telemetry.ReportResult("已展示 Error / Warning / Information / Deprecated / Unnecessary");
        });

        Button asyncBtn = EditorGalleryControls.ActionButton("模拟后台异步分析（1 秒）", null, RunAsyncAnalysis);

        Button clearBtn = EditorGalleryControls.ActionButton("清除诊断", null, () =>
        {
            _session.Document.ClearDiagnosticLayer(LayerKey<DiagnosticSpan>.PrimaryDiagnostics);
            _telemetry.ReportResult("已清除诊断");
        });

        Control controlsCard = EditorGalleryControls.SurfaceCard(
            EditorGalleryControls.WrapRow(applyAllBtn, asyncBtn, clearBtn));

        ApplyStaticDiagnostics();

        InitializePage(
            "诊断与异步标注",
            "装饰与行内扩展",
            "支持错误、警告、信息、弃用删除线与未使用淡化样式；异步分析结果绑定到快照版本后，提交时会自动对齐期间的编辑。",
            controlsCard,
            _editor,
            _telemetry,
            DocsMarkdown);
    }

    private void ApplyStaticDiagnostics()
    {
        DocumentSnapshot snap = _session.Document.Current;
        Rope text = snap.Text;
        var list = ImmutableArray.CreateBuilder<DiagnosticSpan>();

        if (text.TryFindNext("unusedVariable"u8, ByteOffset.Zero, wrapAround: false, out Interval<ByteOffset> unused))
            list.Add(new DiagnosticSpan(unused, DiagnosticSeverity.Hint, "局部变量未使用", "CS0168", Tags: DiagnosticTag.Unnecessary));

        if (text.TryFindNext("LegacyHash"u8, ByteOffset.Zero, wrapAround: false, out Interval<ByteOffset> deprecated))
            list.Add(new DiagnosticSpan(deprecated, DiagnosticSeverity.Warning, "LegacyHash 已弃用，请改用 SHA256", "CS0618", Tags: DiagnosticTag.Deprecated));

        if (text.TryFindNext("missingSymbol"u8, ByteOffset.Zero, wrapAround: false, out Interval<ByteOffset> err))
            list.Add(new DiagnosticSpan(err, DiagnosticSeverity.Error, "当前上下文中不存在名称 missingSymbol", "CS0103"));

        if (text.TryFindNext("TODO"u8, ByteOffset.Zero, wrapAround: false, out Interval<ByteOffset> info))
            list.Add(new DiagnosticSpan(info, DiagnosticSeverity.Information, "待办事项", "INFO01"));

        _session.Document.SetDiagnosticLayer(LayerKey<DiagnosticSpan>.PrimaryDiagnostics, snap.Bind(list.ToImmutable()));
    }

    private async void RunAsyncAnalysis()
    {
        _analysisCts?.Cancel();
        _analysisCts?.Dispose();
        var cts = new CancellationTokenSource();
        _analysisCts = cts;

        DocumentSnapshot captured = _session.Document.Current;
        _telemetry.ReportResult($"已捕获快照 Rev #{captured.Version.Revision}，请在 1 秒内随意增删上方空行...");

        try
        {
            ImmutableArray<DiagnosticSpan> computed = await Task.Run(async () =>
            {
                await Task.Delay(1000, cts.Token);
                var found = ImmutableArray.CreateBuilder<DiagnosticSpan>();
                if (captured.Text.TryFindNext("missingSymbol"u8, ByteOffset.Zero, wrapAround: false, out Interval<ByteOffset> span))
                    found.Add(new DiagnosticSpan(span, DiagnosticSeverity.Error, "后台分析：未定义标识符 missingSymbol", "CS0103"));
                return found.ToImmutable();
            }, cts.Token);

            Dispatcher.UIThread.Post(() =>
            {
                if (cts.IsCancellationRequested) return;
                _session.Document.SetDiagnosticLayer(LayerKey<DiagnosticSpan>.PrimaryDiagnostics, captured.Bind(computed));
                _telemetry.ReportResult($"已将 Rev #{captured.Version.Revision} 的分析结果对齐到当前 Rev #{_session.Document.Current.Version.Revision}");
            });
        }
        catch (OperationCanceledException)
        {
        }
    }

    public override void Dispose()
    {
        _analysisCts?.Cancel();
        _analysisCts?.Dispose();
        base.Dispose();
    }

    private const string SampleCode = """
        public sealed class DiagnosticsSample
        {
            public int Compute(string input)
            {
                // TODO: 补充空字符串校验
                int unusedVariable = 0;
                int hash = LegacyHash(input);
                return hash + missingSymbol;
            }

            [Obsolete]
            private static int LegacyHash(string s) => s.GetHashCode();
        }
        """;

    private const string DocsMarkdown = """
        ### 用法

        在后台线程分析文本时，先读取 `DocumentSnapshot`，分析完成后通过 `snapshot.Bind(...)` 提交即可，无需手动换算偏移量：

        ```csharp
        DocumentSnapshot snapshot = session.Document.Current;

        var diagnostics = await Task.Run(() => Analyze(snapshot.Text));

        session.Document.SetDiagnosticLayer(
            LayerKey<DiagnosticSpan>.PrimaryDiagnostics,
            snapshot.Bind(diagnostics));
        ```

        ### 支持的诊断级别与标签

        - `DiagnosticSeverity`：`Error`、`Warning`、`Information`、`Hint`
        - `DiagnosticTag`：`Unnecessary`（淡化显示）、`Deprecated`（删除线）
        """;
}
