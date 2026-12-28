using System.Collections.Immutable;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using BenchmarkDotNet.Attributes;
using Noqaro.Controls.Editor;
using Noqaro.Controls.Editor.TreeSitter;
using Noqaro.Text;

namespace Noqaro.Editor.Benchmarks;

[MemoryDiagnoser]
public class EditorHeadlessBenchmarks
{
    private Window _window = null!;
    private EditorView _editor = null!;
    private EditorSession _session = null!;
    private ScrollViewer _scrollViewer = null!;
    private RenderTargetBitmap _frameTarget = null!;
    private CompletionFeature _completion = null!;
    private ImmutableArray<CompletionItem> _completionItems;

    private TreeSitterParser _tsParser = null!;
    private SyntaxTreeSnapshot _tsBaseTree = null!;
    private Rope _tsBaseRope = null!;
    private ByteOffset _tsEditOffset;

    private int _scrollRow;

    [GlobalSetup]
    public void Setup()
    {
        HeadlessBenchHost.RunOnUi(() =>
        {
            Rope largeDoc = GenerateCSharpDocument(50_000);
            _session = EditorSession.Create(new ReplicaId(1), largeDoc);
            _editor = new EditorView { Session = _session };
            _completionItems = CreateCompletionItems();
            _completion = new CompletionFeature(new BenchCompletionSource(_completionItems));
            _editor.InstallFeature(_completion);

            _window = new Window
            {
                Width = 1280,
                Height = 800,
                Content = _editor,
            };
            _window.Show();
            HeadlessBenchHost.FlushUi();

            _scrollViewer = _editor.GetVisualDescendants().OfType<ScrollViewer>().First();
            _frameTarget = new RenderTargetBitmap(new PixelSize(1280, 800), new Vector(96, 96));
            _frameTarget.Render(_editor);
        });

        if (!TreeSitterRegistry.Default.TryGetByLanguageId("csharp", out TreeSitterGrammar? grammar) || grammar is null)
            throw new InvalidOperationException("C# Tree-sitter grammar not registered.");

        _tsParser = new TreeSitterParser(grammar);
        _tsBaseRope = GenerateCSharpDocument(2_000);
        _tsBaseTree = _tsParser.Parse(_tsBaseRope);
        _tsEditOffset = _tsBaseRope.GetLineSpan(1_000).Start;
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        HeadlessBenchHost.RunOnUi(() =>
        {
            _completion.Dismiss();
            _window.Close();
            _frameTarget.Dispose();
        });
        _tsBaseTree.Dispose();
        _tsParser.Dispose();
    }

    [Benchmark(Description = "50k lines: Scroll 1 line (Layout/Frame only, cached rows)")]
    public void ScrollSingleLineLayoutOnly() => HeadlessBenchHost.RunOnUi(() =>
    {
        _scrollRow = (_scrollRow + 1) % 45_000;
        _scrollViewer.Offset = new Vector(0, _scrollRow * 20.0);
        _window.UpdateLayout();
        HeadlessBenchHost.FlushUi();
    });

    [Benchmark(Description = "50k lines: Move caret (Layered invalidation, zero row reshape)")]
    public void MoveCaretLayeredInvalidation() => HeadlessBenchHost.RunOnUi(() =>
    {
        int col = (_scrollRow++ % 40) + 1;
        _session.Execute(new SetSelections(SelectionSet.Caret(new ByteOffset(col))));
        _window.UpdateLayout();
        HeadlessBenchHost.FlushUi();
    });

    [Benchmark(Description = "50k lines: Scroll 1 line + Layout + Skia Render")]
    public void ScrollSingleLineAndRender() => HeadlessBenchHost.RunOnUi(() =>
    {
        _scrollRow = (_scrollRow + 1) % 45_000;
        _scrollViewer.Offset = new Vector(0, _scrollRow * 20.0);
        _window.UpdateLayout();
        HeadlessBenchHost.FlushUi();
        _frameTarget.Render(_editor);
    });

    [Benchmark(Description = "50k lines: Page jump (200 lines) + Layout + Skia Render")]
    public void ScrollPageJumpAndRender() => HeadlessBenchHost.RunOnUi(() =>
    {
        _scrollRow = (_scrollRow + 200) % 45_000;
        _scrollViewer.Offset = new Vector(0, _scrollRow * 20.0);
        _window.UpdateLayout();
        HeadlessBenchHost.FlushUi();
        _frameTarget.Render(_editor);
    });

    [Benchmark(Description = "50k lines: Insert+Delete char + Layout + Skia Render")]
    public void TypeAndDeleteCharFullFrame() => HeadlessBenchHost.RunOnUi(() =>
    {
        _session.Execute(new InsertText(Rope.FromChars("a")));
        _window.UpdateLayout();
        HeadlessBenchHost.FlushUi();
        _frameTarget.Render(_editor);

        _session.Execute(new DeleteMotion(TextMotion.GraphemeLeft));
        _window.UpdateLayout();
        HeadlessBenchHost.FlushUi();
        _frameTarget.Render(_editor);
    });

    [Benchmark(Description = "2k lines: Tree-sitter incremental parse + viewport (50-line) highlight")]
    public int TreeSitterIncrementalParseAndHighlights()
    {
        ChangeSet change = ChangeSet.Single(
            _tsBaseRope.ByteLength,
            new Splice(_tsEditOffset, Rope.Empty, Rope.FromChars("/*x*/")));
        Rope edited = _tsBaseRope.Apply(change);

        using SyntaxTreeSnapshot updated = _tsParser.Parse(edited, _tsBaseTree, change);
        ByteOffset winStart = edited.GetLineSpan(975).Start;
        ByteOffset winEnd = edited.GetLineSpan(1_025).End;
        ImmutableArray<StyleSpan> spans = _tsParser.QueryHighlights(updated, new Interval<ByteOffset>(winStart, winEnd));
        return spans.Length;
    }

    [Benchmark(Description = "Completion popup: Show + Overlay layout + Skia Render + Dismiss")]
    public void CompletionPopupShowAndRender() => HeadlessBenchHost.RunOnUi(() =>
    {
        _completion.Trigger();
        HeadlessBenchHost.FlushUi();
        _window.UpdateLayout();
        _frameTarget.Render(_window);
        _completion.Dismiss();
        HeadlessBenchHost.FlushUi();
    });

    private static Rope GenerateCSharpDocument(int lines)
    {
        var sb = new StringBuilder(lines * 72);
        sb.AppendLine("using System;");
        sb.AppendLine("namespace Bench;");
        sb.AppendLine("public sealed class GeneratedBench");
        sb.AppendLine("{");
        for (int i = 0; i < lines - 5; i++)
        {
            sb.Append($"    public int Compute_{i:D5}(int x) => x * {(i % 13) + 1} + {i}; // 行 {i}\n");
        }
        sb.AppendLine("}");
        return Rope.FromChars(sb.ToString());
    }

    private static ImmutableArray<CompletionItem> CreateCompletionItems() =>
    [
        new CompletionItem("FindAll", CompletionItemKind.Method, "ImmutableArray<Interval<ByteOffset>>", "Collects all non-overlapping matches."),
        new CompletionItem("TryFindNext", CompletionItemKind.Method, "bool", "Finds the next match."),
        new CompletionItem("Slice", CompletionItemKind.Method, "Rope", "Zero-copy structural slice."),
        new CompletionItem("Summary", CompletionItemKind.Property, "TextSummary", "O(1) monoid summary."),
        new CompletionItem("ToPosition", CompletionItemKind.Method, "TextPosition", "Converts byte offset to line/column."),
        new CompletionItem("prop", CompletionItemKind.Snippet, "snippet", "Auto-property snippet.", Insert: CompletionInsertText.Snippet("public ${1:int} ${2:Name} { get; set; }$0")),
    ];

    private sealed class BenchCompletionSource(ImmutableArray<CompletionItem> items) : ICompletionSource
    {
        public Task<CompletionResponse> ProvideCompletionsAsync(CompletionContext context, CancellationToken cancellationToken = default) =>
            Task.FromResult(new CompletionResponse(Interval<ByteOffset>.EmptyAt(context.CaretOffset), items));
    }
}
