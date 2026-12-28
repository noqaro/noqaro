using System.Collections.Immutable;
using Avalonia.Controls;
using Noqaro.Controls.Editor.TreeSitter;
using Noqaro.Editor.Gallery.Controls;
using Noqaro.Text;

namespace Noqaro.Editor.Gallery.Pages;

public sealed class InlayAndCodeLensPage : EditorGalleryPageView
{
    private readonly EditorSession _session;
    private readonly EditorView _editor;
    private readonly EditorTelemetryStrip _telemetry;

    public InlayAndCodeLensPage()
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
                ShowCodeLens = true
            }
        };
        _telemetry = new EditorTelemetryStrip(_editor, "点击行内提示或行上 CodeLens 触发回调");
        Disposables.Add(_telemetry);

        _editor.InlayHintInvoked += hint =>
            _telemetry.ReportResult($"点击了 InlayHint：{hint.Text}（Tag: {hint.Tag}）");

        _editor.CodeLensInvoked += lens =>
            _telemetry.ReportResult($"触发了 CodeLens：{lens.Title}（Command: {lens.CommandId}）");

        var showInlays = new CheckBox { Content = "显示内联提示", IsChecked = true };
        showInlays.IsCheckedChanged += (_, _) =>
        {
            if (showInlays.IsChecked == true) ApplyInlays();
            else _session.Document.ClearInlayHints();
        };

        var showLens = new CheckBox { Content = "显示 CodeLens", IsChecked = true };
        showLens.IsCheckedChanged += (_, _) =>
            _editor.Options = _editor.Options with { ShowCodeLens = showLens.IsChecked == true };

        Control controlsCard = EditorGalleryControls.SurfaceCard(
            EditorGalleryControls.WrapRow(showInlays, showLens));

        ApplyInlays();
        ApplyCodeLenses();

        InitializePage(
            "内联提示与 CodeLens",
            "装饰与行内扩展",
            "在代码行内插入参数名/类型提示（InlayHint），或在声明上方展示可点击的 CodeLens 操作项。",
            controlsCard,
            _editor,
            _telemetry,
            DocsMarkdown);
    }

    private void ApplyInlays()
    {
        DocumentSnapshot snap = _session.Document.Current;
        Rope text = snap.Text;
        var builder = ImmutableArray.CreateBuilder<InlayHint>();

        if (text.TryFindNext("3000"u8, ByteOffset.Zero, wrapAround: false, out Interval<ByteOffset> timeout))
            builder.Add(new InlayHint(timeout.Start, "timeoutMs:", Affinity.Backward, "param:timeoutMs"));
        if (text.TryFindNext("true"u8, ByteOffset.Zero, wrapAround: false, out Interval<ByteOffset> retry))
            builder.Add(new InlayHint(retry.Start, "retryOnFailure:", Affinity.Backward, "param:retry"));
        if (text.TryFindNext("var client"u8, ByteOffset.Zero, wrapAround: false, out Interval<ByteOffset> varDecl))
            builder.Add(new InlayHint(varDecl.End, ": HttpClient", Affinity.Forward, "type:HttpClient"));

        _session.Document.SetInlayHints(snap.Bind(builder.ToImmutable()));
    }

    private void ApplyCodeLenses()
    {
        DocumentSnapshot snap = _session.Document.Current;
        Rope text = snap.Text;
        _session.Document.SetCodeLenses(snap.Bind([
            new CodeLens(text.GetLineSpan(0).Start, "4 references", "editor.showReferences"),
            new CodeLens(text.GetLineSpan(2).Start, "Run Test", "test.run"),
            new CodeLens(text.GetLineSpan(2).Start, "Debug Test", "test.debug")
        ]));
    }

    private const string SampleCode = """
        public sealed class ApiClientTests
        {
            public void Connect_ShouldRespectTimeout()
            {
                var client = CreateClient(3000, true);
                client.Ping();
            }

            private static object CreateClient(int timeoutMs, bool retryOnFailure) => new();
        }
        """;

    private const string DocsMarkdown = """
        ### 用法

        ```csharp
        DocumentSnapshot snap = session.Document.Current;

        // 添加行内参数或类型提示
        session.Document.SetInlayHints(snap.Bind([
            new InlayHint(offset, "timeoutMs:", Affinity.Backward, Tag: "param:timeoutMs")
        ]));

        // 添加行上 CodeLens
        session.Document.SetCodeLenses(snap.Bind([
            new CodeLens(snap.Text.GetLineSpan(2).Start, Title: "Run Test", CommandId: "test.run")
        ]));

        // 响应点击事件
        editor.InlayHintInvoked += hint => HandleInlay(hint);
        editor.CodeLensInvoked += lens => HandleLens(lens);
        ```
        """;
}
