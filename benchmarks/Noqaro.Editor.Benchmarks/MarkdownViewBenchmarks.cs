using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using BenchmarkDotNet.Attributes;
using Noqaro.Controls.Markdown;
using Noqaro.Controls.Markdown.Markdig;

namespace Noqaro.Editor.Benchmarks;

[MemoryDiagnoser]
public class MarkdownViewBenchmarks
{
    private Window _window = null!;
    private MarkdownDocumentView _incrementalView = null!;
    private MarkdownDocumentView _rebuildView = null!;
    private MarkdigIncrementalParser _incrementalParser = null!;
    private RenderTargetBitmap _frameTarget = null!;
    private string _baseMarkdown = null!;
    private string _appendedMarkdown = null!;
    private bool _toggle;

    [GlobalSetup]
    public void Setup() => HeadlessBenchHost.RunOnUi(() =>
    {
        var sb = new StringBuilder(4096);
        sb.AppendLine("# Streaming Benchmark");
        sb.AppendLine();
        sb.AppendLine("Comparing incremental document updates against full rebuilds.");
        sb.AppendLine();
        for (int i = 0; i < 6; i++)
        {
            sb.AppendLine($"## Section {i + 1}");
            sb.AppendLine($"Paragraph {i + 1} with **bold**, *italic*, and `inline_code_{i}`.");
            sb.AppendLine();
        }
        sb.AppendLine("```csharp");
        sb.AppendLine("public sealed record Sample(int Id, string Name);");
        _baseMarkdown = sb.ToString();
        _appendedMarkdown = _baseMarkdown + "var next = new Sample(42, \"streamed\");\n```";
        _baseMarkdown += "```";

        _incrementalParser = new MarkdigIncrementalParser();
        MdDocument initialDoc = _incrementalParser.Parse(_baseMarkdown);

        _incrementalView = new MarkdownDocumentView
        {
            Document = initialDoc,
        };
        _rebuildView = new MarkdownDocumentView
        {
            Document = MarkdigMarkdownParser.Parse(_baseMarkdown),
        };

        var panel = new Grid();
        panel.Children.Add(_incrementalView);
        panel.Children.Add(_rebuildView);

        _window = new Window
        {
            Width = 960,
            Height = 720,
            Content = panel,
        };
        _window.Show();
        HeadlessBenchHost.FlushUi();

        _frameTarget = new RenderTargetBitmap(new PixelSize(960, 720), new Vector(96, 96));
        _frameTarget.Render(_incrementalView);
    });

    [GlobalCleanup]
    public void Cleanup() => HeadlessBenchHost.RunOnUi(() =>
    {
        _window.Close();
        _frameTarget.Dispose();
    });

    [Benchmark(Baseline = true, Description = "MarkdownDocumentView: Incremental parse + diff layout")]
    public void StreamAppendIncrementalSync() => HeadlessBenchHost.RunOnUi(() =>
    {
        _toggle = !_toggle;
        _incrementalView.Document = _incrementalParser.Parse(_toggle ? _appendedMarkdown : _baseMarkdown);
        _window.UpdateLayout();
        HeadlessBenchHost.FlushUi();
    });

    [Benchmark(Description = "MarkdownDocumentView: Clear + Full parse + Layout")]
    public void FullDocumentRebuild() => HeadlessBenchHost.RunOnUi(() =>
    {
        _rebuildView.Document = MdDocument.Empty;
        _rebuildView.Document = MarkdigMarkdownParser.Parse(_appendedMarkdown);
        _window.UpdateLayout();
        HeadlessBenchHost.FlushUi();
    });
}
