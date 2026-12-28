using System.Collections.Immutable;
using Avalonia.Controls;
using Noqaro.Controls.Editor.TreeSitter;
using Noqaro.Editor.Gallery.Controls;
using Noqaro.Text;

namespace Noqaro.Editor.Gallery.Pages;

public sealed class CompletionAndHoverPage : EditorGalleryPageView
{
    private readonly EditorSession _session;
    private readonly EditorView _editor;
    private readonly EditorTelemetryStrip _telemetry;
    private readonly CompletionFeature _completion;
    private readonly SignatureHelpFeature _signatureHelp;

    public CompletionAndHoverPage()
    {
        _session = EditorSession.Create(new ReplicaId(1), Rope.FromChars(SampleCode));
        Disposables.Add(_session);
        Disposables.Add(new TreeSitterService(_session.Document, EditorGalleryControls.TryGrammar("csharp")));

        _editor = new EditorView
        {
            Session = _session,
            Options = EditorViewOptions.Default with { FontSize = 13.5 }
        };
        _telemetry = new EditorTelemetryStrip(_editor, "输入 . 或按 Ctrl+Space 触发补全，悬停符号查看文档");
        Disposables.Add(_telemetry);

        _completion = new CompletionFeature(new DemoCompletionSource());
        _signatureHelp = new SignatureHelpFeature(new DemoSignatureHelpSource());
        var hover = new HoverFeature(new DemoHoverSource());

        _editor.InstallFeature(_completion);
        _editor.InstallFeature(_signatureHelp);
        _editor.InstallFeature(hover);

        Button completeBtn = EditorGalleryControls.ActionButton("触发补全", "Ctrl+Space", () =>
        {
            Rope text = _session.Current.Text;
            if (text.TryFindNext("client."u8, ByteOffset.Zero, wrapAround: false, out Interval<ByteOffset> hit))
            {
                _session.Execute(new SetSelections(SelectionSet.Caret(hit.End)));
                _editor.FocusSurface();
                _completion.Trigger(CompletionTriggerKind.Invoked);
                _telemetry.ReportResult("已触发补全列表");
            }
        });

        Button signatureBtn = EditorGalleryControls.ActionButton("触发参数签名", "Ctrl+Shift+Space", () =>
        {
            Rope text = _session.Current.Text;
            if (text.TryFindNext("SendAsync("u8, ByteOffset.Zero, wrapAround: false, out Interval<ByteOffset> hit))
            {
                _session.Execute(new SetSelections(SelectionSet.Caret(hit.End)));
                _editor.FocusSurface();
                _signatureHelp.Trigger();
                _telemetry.ReportResult("已触发签名提示");
            }
        });

        Control controlsCard = EditorGalleryControls.SurfaceCard(
            EditorGalleryControls.WrapRow(completeBtn, signatureBtn));

        InitializePage(
            "补全、悬停与签名",
            "代码智能与扩展",
            "通过可插拔的 CompletionFeature、HoverFeature 与 SignatureHelpFeature 为编辑器接入代码智能体验。",
            controlsCard,
            _editor,
            _telemetry,
            DocsMarkdown);
    }

    private sealed class DemoCompletionSource : ICompletionSource
    {
        public Task<CompletionResponse> ProvideCompletionsAsync(CompletionContext context, CancellationToken cancellationToken = default)
        {
            Interval<ByteOffset> word = TextSegmentation.WordAt(context.Document.Text, context.CaretOffset);
            Interval<ByteOffset> span = word.IsEmpty ? Interval<ByteOffset>.EmptyAt(context.CaretOffset) : word;
            ImmutableArray<CompletionItem> items =
            [
                new("SendAsync", CompletionItemKind.Method, "Task<Response>", "发送异步请求并返回响应。", Insert: CompletionInsertText.Snippet("SendAsync(${1:path}, ${2:ct})$0")),
                new("GetStringAsync", CompletionItemKind.Method, "Task<string>", "获取文本响应内容。", Insert: CompletionInsertText.Snippet("GetStringAsync(${1:path})$0")),
                new("Timeout", CompletionItemKind.Property, "TimeSpan", "请求超时时间。"),
                new("BaseAddress", CompletionItemKind.Property, "Uri?", "服务基础地址。")
            ];
            return Task.FromResult(new CompletionResponse(span, items));
        }
    }

    private sealed class DemoSignatureHelpSource : ISignatureHelpSource
    {
        public Task<SignatureHelpResult> ProvideSignatureHelpAsync(DocumentSnapshot document, ByteOffset caretOffset, CancellationToken cancellationToken = default)
        {
            var sig = new SignatureInformation(
                "Task<Response> SendAsync(string path, CancellationToken ct = default)",
                "向指定路径发送 HTTP 请求。",
                [
                    new ParameterDocumentation("string path", "相对或绝对请求路径。"),
                    new ParameterDocumentation("CancellationToken ct = default", "取消令牌。")
                ]);
            return Task.FromResult<SignatureHelpResult>(new SignatureHelpFound(new SignatureHelp([sig], 0, 0)));
        }
    }

    private sealed class DemoHoverSource : IHoverSource
    {
        public Task<HoverResult> ProvideHoverAsync(DocumentSnapshot document, ByteOffset offset, CancellationToken cancellationToken = default)
        {
            Rope text = document.Text;
            Interval<ByteOffset> word = TextSegmentation.WordAt(text, offset);
            if (word.IsEmpty)
                return Task.FromResult(HoverResult.None);

            string token = text.DecodeSlice(word);
            HoverSection? section = token switch
            {
                "SendAsync" => new HoverSection("ApiClient.SendAsync", "向远端服务发送请求并异步等待响应。", "Task<Response> SendAsync(string path, CancellationToken ct = default)"),
                "ApiClient" => new HoverSection("ApiClient", "封装连接池与重试策略的 HTTP 客户端。", "public sealed class ApiClient"),
                _ => null
            };

            return Task.FromResult<HoverResult>(section is not null
                ? new HoverFound(new HoverInfo(word, [section]))
                : HoverResult.None);
        }
    }

    private const string SampleCode = """
        public sealed class HealthCheck
        {
            public async Task RunAsync(ApiClient client, CancellationToken ct)
            {
                await client.SendAsync("/health", ct);
            }
        }
        """;

    private const string DocsMarkdown = """
        ### 用法

        实现对应的数据源接口并通过 `editor.InstallFeature(...)` 注册即可：

        ```csharp
        editor.InstallFeature(new CompletionFeature(completionSource));
        editor.InstallFeature(new SignatureHelpFeature(signatureHelpSource));
        editor.InstallFeature(new HoverFeature(hoverSource));
        ```

        - 补全项支持代码片段（`CompletionInsertText.Snippet(...)`）与模糊筛选高亮。
        - 悬停卡片支持多段标题、正文与代码签名展示。
        """;
}
