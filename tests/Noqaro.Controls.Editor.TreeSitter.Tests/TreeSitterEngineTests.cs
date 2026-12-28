using System.Collections.Immutable;
using System.Text;
using CsCheck;
using Noqaro.Text;
using R3;
using Xunit;

namespace Noqaro.Controls.Editor.TreeSitter.Tests;

public sealed class TreeSitterEngineTests
{
    [Fact]
    public void ZeroCopyRopeTsInput_ParsesMultiChunkUtf8CSharpAndExtractsHighlightsAndFolds()
    {
        Assert.True(TreeSitterRegistry.Default.TryGetByLanguageId("csharp", out TreeSitterGrammar? csharp));
        using var parser = new TreeSitterParser(csharp!);

        var sb = new StringBuilder();
        sb.AppendLine("using System;");
        sb.AppendLine("namespace Demo.Engine;");
        sb.AppendLine("public sealed class HighThroughputParser");
        sb.AppendLine("{");
        for (int i = 0; i < 60; i++)
        {
            sb.AppendLine($"    // 第 {i} 个方法 🚀 UTF-8 多字节跨块验证");
            sb.AppendLine($"    public int Compute_{i}(int alpha, string label)");
            sb.AppendLine("    {");
            sb.AppendLine($"        if (alpha > {i}) return alpha + 42;");
            sb.AppendLine("        return label.Length;");
            sb.AppendLine("    }");
        }
        sb.AppendLine("}");

        Rope rope = Rope.FromChars(sb.ToString());
        Assert.True(rope.ByteLength.Value > 4096);

        using SyntaxTreeSnapshot tree = parser.Parse(rope);
        Assert.Equal("compilation_unit", tree.RootNodeType);
        Assert.False(tree.HasSyntaxErrors);

        ImmutableArray<StyleSpan> highlights = parser.QueryHighlights(tree);
        Assert.NotEmpty(highlights);
        Assert.Contains(highlights, h => h.StyleClass == StyleClassId.Keyword && rope.DecodeSlice(h.Span) == "namespace");
        Assert.Contains(highlights, h => h.StyleClass == StyleClassId.Type && rope.DecodeSlice(h.Span) == "HighThroughputParser");
        Assert.Contains(highlights, h => h.StyleClass == StyleClassId.Function && rope.DecodeSlice(h.Span) == "Compute_0");
        Assert.Contains(highlights, h => h.StyleClass == StyleClassId.Comment && rope.DecodeSlice(h.Span).Contains("UTF-8 多字节"));

        ImmutableArray<FoldRegion> folds = parser.QueryFolds(tree);
        Assert.True(folds.Length >= 61);
    }

    [Fact]
    public void IncrementalTsTreeEdit_MatchesFreshFullParseAcrossMultiByteEdits()
    {
        Assert.True(TreeSitterRegistry.Default.TryGetByLanguageId("csharp", out TreeSitterGrammar? csharp));
        using var parser = new TreeSitterParser(csharp!);

        const string initialCode = """
            namespace Sample;
            public class Calculator
            {
                public int Add(int x, int y)
                {
                    var sum = x + y;
                    return sum;
                }
            }
            """;

        Gen.Int[1, 500].Array[1, 10].Sample(numbers =>
        {
            Rope currentRope = Rope.FromChars(initialCode);
            SyntaxTreeSnapshot incrementalTree = parser.Parse(currentRope);

            try
            {
                foreach (int num in numbers)
                {
                    Assert.True(currentRope.TryFindNext("return "u8, ByteOffset.Zero, wrapAround: false, out Interval<ByteOffset> hit));

                    Rope inserted = Rope.FromChars($"/* 注释_{num} 🚀 */ ");
                    var change = ChangeSet.Single(
                        currentRope.ByteLength,
                        new Splice(hit.Start, Rope.Empty, inserted));

                    Rope nextRope = currentRope.Apply(change);
                    SyntaxTreeSnapshot nextIncremental = parser.Parse(nextRope, incrementalTree, change);
                    using SyntaxTreeSnapshot freshOracle = parser.Parse(nextRope);

                    Assert.False(nextIncremental.HasSyntaxErrors);
                    Assert.Equal(
                        parser.QueryHighlights(freshOracle),
                        parser.QueryHighlights(nextIncremental));
                    Assert.Equal(
                        parser.QueryFolds(freshOracle),
                        parser.QueryFolds(nextIncremental));

                    incrementalTree.Dispose();
                    incrementalTree = nextIncremental;
                    currentRope = nextRope;
                }
            }
            finally
            {
                incrementalTree.Dispose();
            }
        }, iter: 20);
    }

    [Fact]
    public async Task TreeSitterServiceActor_CoalescesBurstEditsAndSupportsAstExpandShrinkSelection()
    {
        Assert.True(TreeSitterRegistry.Default.TryGetByLanguageId("csharp", out TreeSitterGrammar? csharp));

        const string source = """
            namespace Demo;
            public sealed class Engine
            {
                public int Execute(int count)
                {
                    return Math.Max(count, 10);
                }
            }
            """;

        using var editor = EditorSession.Create(new ReplicaId(1), Rope.FromChars(source));
        await using var service = new TreeSitterService(editor.Document, csharp!);
        var astSelection = new AstSelectionController(editor, service);

        editor.Execute(new SetSelections(SelectionSet.Origin));
        editor.Execute(new InsertText(Rope.FromChars("// burst 1\n")));
        editor.Execute(new InsertText(Rope.FromChars("// burst 2 🚀\n")));

        await service.FlushPendingAsync(TestContext.Current.CancellationToken);

        MarkerTree<StylePayload> syntaxTree = Assert.Single(editor.Current.Document.StyleLayers).Tree;
        Assert.True(syntaxTree.Count > 10);

        Rope currentText = editor.Current.Text;
        Assert.True(currentText.TryFindNext("count, 10"u8, ByteOffset.Zero, wrapAround: false, out Interval<ByteOffset> countMatch));

        editor.Execute(new SetSelections(SelectionSet.Caret(countMatch.Start)));

        Assert.True(astSelection.ExpandSelection());
        Assert.Equal("count", currentText.DecodeSlice(editor.State.CurrentValue.Selections.Primary.Span));

        var visitedTexts = new List<string>();
        while (astSelection.ExpandSelection())
        {
            visitedTexts.Add(currentText.DecodeSlice(editor.State.CurrentValue.Selections.Primary.Span));
        }

        Assert.Contains("Math.Max(count, 10)", visitedTexts);
        Assert.Contains("return Math.Max(count, 10);", visitedTexts);

        int shrinkSteps = 0;
        while (astSelection.ShrinkSelection())
            shrinkSteps++;

        Assert.True(shrinkSteps >= 3);
        Assert.True(editor.State.CurrentValue.Selections.IsSingleCaret);
        Assert.Equal(countMatch.Start, editor.State.CurrentValue.Selections.Primary.Head);
    }

    [Fact]
    public async Task TreeSitterService_MarshalsBackgroundUpdatesOntoCapturedSynchronizationContext_AndHoistsAllmanFolds()
    {
        Assert.True(TreeSitterRegistry.Default.TryGetByLanguageId("csharp", out TreeSitterGrammar? csharp));

        var postedCallbacks = new System.Collections.Concurrent.ConcurrentQueue<Action>();
        var customSyncCtx = new QueuedTestSyncContext(postedCallbacks);

        const string allmanCode = """
            namespace Demo;
            public sealed class Sample
            {
                public int Run()
                {
                    return 1;
                }
            }
            """;

        var document = EditorDocument.Create(
            new ReplicaId(1),
            Rope.FromChars(allmanCode),
            uiContext: customSyncCtx);

        using var editor = new EditorSession(document, ownsDocument: true);
        await using var service = new TreeSitterService(editor.Document, csharp!);

        while (postedCallbacks.TryDequeue(out Action? seedWork))
            seedWork();

        editor.ToggleFoldAtLine(3);
        Assert.NotEmpty(editor.State.CurrentValue.CollapsedFolds);
        editor.ToggleFoldAtLine(3);
        Assert.Empty(editor.State.CurrentValue.CollapsedFolds);

        int postedDeliveryCount = 0;
        int callbackThreadViolationCount = 0;
        using var sub = document.Snapshot.Skip(1).Subscribe(_ =>
        {
            if (!editor.Document.IsOnUiThread)
                Interlocked.Increment(ref callbackThreadViolationCount);
        });

        document.PostToUi(() => editor.Execute(new InsertText(Rope.FromChars("// top\n"))));
        while (postedCallbacks.TryDequeue(out Action? editWork))
            editWork();

        Task flushTask = service.FlushPendingAsync(TestContext.Current.CancellationToken);
        while (!flushTask.IsCompleted)
        {
            while (postedCallbacks.TryDequeue(out Action? work))
            {
                postedDeliveryCount++;
                work();
            }

            await Task.Delay(5, TestContext.Current.CancellationToken);
        }

        while (postedCallbacks.TryDequeue(out Action? remainingWork))
        {
            postedDeliveryCount++;
            remainingWork();
        }

        await flushTask;
        Assert.True(postedDeliveryCount >= 1);
        Assert.Equal(0, callbackThreadViolationCount);
    }

    [Fact]
    public async Task TreeSitterService_LargeDocumentViewportHighlights_AndNonBlockingDispose()
    {
        Assert.True(TreeSitterRegistry.Default.TryGetByLanguageId("csharp", out TreeSitterGrammar? csharp));

        var sb = new StringBuilder(64 * 1024);
        sb.AppendLine("namespace Big;");
        sb.AppendLine("public sealed class BigClass {");
        for (int i = 0; i < 700; i++)
            sb.AppendLine($"    public int Method_{i}(int x) => x + {i};");
        sb.AppendLine("}");

        using var editor = EditorSession.Create(new ReplicaId(1), Rope.FromChars(sb.ToString()));
        using var service = new TreeSitterService(editor.Document, csharp!, initialVisibleLines: 40);

        service.SetVisibleLineRange(500, 540);
        await service.FlushPendingAsync(TestContext.Current.CancellationToken);

        MarkerTree<StylePayload> syntax = Assert.Single(editor.State.CurrentValue.Document.StyleLayers).Tree;
        Interval<ByteOffset> line520 = editor.State.CurrentValue.Text.GetLineSpan(520);
        Interval<ByteOffset> line10 = editor.State.CurrentValue.Text.GetLineSpan(10);

        int hits520 = 0;
        foreach (var _ in syntax.QueryOverlapping(line520)) hits520++;
        int hits10 = 0;
        foreach (var _ in syntax.QueryOverlapping(line10)) hits10++;

        Assert.True(hits520 > 0);
        Assert.Equal(0, hits10);

        editor.Execute(new InsertText(Rope.FromChars("// fast close\n")));
        service.Dispose();
    }

    [Fact]
    public void TreeSitterRegistry_JsonGrammarAndPooledCodeHighlighter_WorkCleanly()
    {
        Assert.True(TreeSitterRegistry.Default.TryGetByFilePath("config.json", out TreeSitterGrammar? json));
        using var parser = new TreeSitterParser(json!);
        Rope rope = Rope.FromChars("{\n  \"name\": \"noqaro\",\n  \"count\": 42,\n  \"nested\": {\n    \"ok\": true\n  }\n}");
        using SyntaxTreeSnapshot tree = parser.Parse(rope);

        Assert.False(tree.HasSyntaxErrors);
        Assert.NotEmpty(parser.QueryHighlights(tree));
        Assert.NotEmpty(parser.QueryFolds(tree));

        var highlighter = new TreeSitterCodeHighlighter();
        var inlines = new Avalonia.Controls.Documents.InlineCollection();
        highlighter.PopulateInlines(inlines, "public int X => 1;", "csharp", isDarkTheme: true);
        Assert.NotEmpty(inlines);

        inlines.Clear();
        highlighter.PopulateInlines(inlines, "plain text", "unknown-lang", isDarkTheme: false);
        Assert.NotEmpty(inlines);
    }

    [Fact]
    public void AllBuiltInGrammars_CompileAllQueriesAndExtractHighlightsAndOutlines()
    {
        var samples = new (string LangId, string Code, string ExpectedSymbol)[]
        {
            ("csharp", "namespace Demo;\npublic class Engine {\n    public int Run() {\n        return 1;\n    }\n}", "Engine"),
            ("json", "{\n  \"service\": {\n    \"port\": 8080\n  }\n}", "\"service\""),
            ("toml", "[package]\nname = \"noqaro\"\nversion = \"0.1.0\"\n", "package"),
            ("javascript", "class Worker {\n  execute(x) {\n    return x + 1;\n  }\n}", "Worker"),
            ("typescript", "interface Config {\n  port: number;\n}\nfunction boot(c: Config) {\n  return c.port;\n}", "Config"),
            ("tsx", "function Card() {\n  return <div>Hello</div>;\n}", "Card"),
            ("html", "<html>\n  <body>\n    <h1>Hello</h1>\n  </body>\n</html>", "html"),
            ("css", ".card {\n  color: #fff;\n  padding: 8px;\n}", ".card"),
            ("python", "class Analyzer:\n    def parse(self, text):\n        return len(text)\n", "Analyzer"),
            ("rust", "pub struct Engine {\n    count: usize,\n}\nimpl Engine {\n    pub fn run(&self) -> usize {\n        self.count\n    }\n}", "Engine"),
            ("go", "package main\ntype Server struct {\n    Port int\n}\nfunc Start() int {\n    return 1\n}", "Server"),
            ("c", "struct Point {\n    int x;\n};\nint compute(int a) {\n    return a + 1;\n}", "compute"),
            ("cpp", "namespace core {\nclass Engine {\npublic:\n    int run() {\n        return 1;\n    }\n};\n}", "Engine"),
            ("bash", "deploy() {\n  local env=\"prod\"\n  echo \"$env\"\n}\n", "deploy"),
        };

        Assert.Equal(samples.Length, TreeSitterRegistry.Default.GetDescriptors().Length);

        var errors = new List<string>();
        foreach (var (langId, code, expectedSymbol) in samples)
        {
            // TreeSitter.DotNet 1.3.0 does not ship libtree-sitter-toml.so for Linux.
            if (langId == "toml" && OperatingSystem.IsLinux())
                continue;

            try
            {
                if (!TreeSitterRegistry.Default.TryGetByLanguageId(langId, out TreeSitterGrammar? grammar) || grammar is null)
                {
                    errors.Add($"{langId}: failed to load grammar");
                    continue;
                }

                using var parser = new TreeSitterParser(grammar);
                Rope rope = Rope.FromChars(code);
                using SyntaxTreeSnapshot snapshot = parser.Parse(rope);

                var highlights = parser.QueryHighlights(snapshot);
                if (highlights.Length == 0)
                    errors.Add($"{langId}: empty highlights");

                _ = parser.QueryFolds(snapshot);

                var outline = parser.QueryOutline(snapshot);
                var flat = SyntaxSymbolNode.Flatten(outline);
                if (!flat.Any(item => item.Symbol.Name.Contains(expectedSymbol, StringComparison.Ordinal)))
                    errors.Add($"{langId}: outline [{string.Join(", ", flat.Select(f => f.Symbol.Name))}] missing '{expectedSymbol}'");
            }
            catch (Exception ex)
            {
                errors.Add($"{langId}: {ex.Message}");
            }
        }

        Assert.True(errors.Count == 0, string.Join(Environment.NewLine, errors));

        Assert.True(TreeSitterRegistry.Default.TryGetByLanguageId("python", out TreeSitterGrammar? py));
        Assert.Equal("#", py!.EditingOptions.LineCommentPrefix);
        Assert.True(TreeSitterRegistry.Default.TryGetByLanguageId("rust", out TreeSitterGrammar? rs));
        Assert.DoesNotContain('\'', rs!.EditingOptions.AutoClosingPairs);
        Assert.True(TreeSitterRegistry.Default.TryGetByLanguageId("go", out TreeSitterGrammar? go));
        Assert.False(go!.EditingOptions.InsertSpaces);
    }

    [Fact]
    public async Task TreeSitterService_SupportsPlainTextNullGrammarAndDynamicSwitching()
    {
        var ct = TestContext.Current.CancellationToken;
        using var document = EditorDocument.Create(new ReplicaId(1), Rope.FromChars("public class Alpha {\n    public void Run() { }\n}"));
        await using var service = new TreeSitterService(document, initialGrammar: null);

        Assert.Null(service.SyntaxTree.CurrentValue);
        Assert.Empty(service.Outline.CurrentValue);
        Assert.Empty(document.Snapshot.CurrentValue.StyleLayers);

        Assert.True(TreeSitterRegistry.Default.TryGetByLanguageId("csharp", out TreeSitterGrammar? csharp));
        service.SetGrammar(csharp);
        await service.FlushPendingAsync(ct);

        Assert.NotNull(service.SyntaxTree.CurrentValue);
        Assert.NotEmpty(service.Outline.CurrentValue);
        var chain = SyntaxSymbolNode.FindEnclosingChain(service.Outline.CurrentValue, new ByteOffset(35));
        Assert.Equal(2, chain.Length);
        Assert.Equal("Alpha", chain[0].Symbol.Name);
        Assert.Equal("Run", chain[1].Symbol.Name);

        service.SetGrammar(null);
        await service.FlushPendingAsync(ct);

        Assert.Null(service.SyntaxTree.CurrentValue);
        Assert.Empty(service.Outline.CurrentValue);
    }

    private sealed class QueuedTestSyncContext(System.Collections.Concurrent.ConcurrentQueue<Action> queue) : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state) =>
            queue.Enqueue(() =>
            {
                SynchronizationContext? prev = Current;
                SetSynchronizationContext(this);
                try
                {
                    d(state);
                }
                finally
                {
                    SetSynchronizationContext(prev);
                }
            });
    }
}
