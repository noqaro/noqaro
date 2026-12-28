using System.Collections.Immutable;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Threading;
using CsCheck;
using Noqaro.Controls.Editor.Display;
using Noqaro.Controls.Editor.Themes;
using Noqaro.Text;
using Xunit;

namespace Noqaro.Controls.Editor.Tests;

public sealed class EditorFuzzAndBranchTests
{
    private static bool IsScalarBoundary(Rope rope, ByteOffset offset) =>
        rope.SnapToScalarBoundary(offset, Affinity.Backward) == offset;

    private static Gen<string> GenFromAlphabet(string alphabet, int minLen, int maxLen) =>
        Gen.Int[0, alphabet.Length - 1].Array[minLen, maxLen].Select(indices =>
        {
            var chars = new char[indices.Length];
            for (int i = 0; i < indices.Length; i++)
                chars[i] = alphabet[indices[i]];
            return new string(chars);
        });

    [Fact]
    public void SearchEngine_HandlesRegexEdgeCasesStreamingChunkSeamsAndFuzzPatterns()
    {
        Rope doc = Rope.FromChars("alpha Beta ALPHA 中文🚀 alpha_1\nline two");

        var (exact, err1, _) = SearchEngine.FindMatches(doc, "alpha", new SearchOptions(MatchCase: true));
        Assert.Equal(string.Empty, err1);
        Assert.Equal(2, exact.Length);

        var (wholeWord, err2, _) = SearchEngine.FindMatches(doc, "alpha", new SearchOptions(MatchCase: false, WholeWord: true));
        Assert.Equal(string.Empty, err2);
        Assert.Equal(2, wholeWord.Length);

        // Streaming ASCII case-insensitive search across multi-chunk Rope boundaries
        Rope fragmented = Rope.Empty;
        for (int i = 0; i < 40; i++)
            fragmented += Rope.FromChars($"prefix_{i}_AlPh");
        fragmented += Rope.FromChars("A_tail_aLpHa");
        string fragOracle = fragmented.ToString();
        var (seamHits, seamErr, seamCapped) = SearchEngine.FindMatches(fragmented, "alpha", new SearchOptions(MatchCase: false));
        Assert.Equal(string.Empty, seamErr);
        Assert.False(seamCapped);
        Assert.Equal(2, seamHits.Length);
        Assert.Equal("AlPhA", fragmented.DecodeSlice(seamHits[0]));
        Assert.Equal("aLpHa", fragmented.DecodeSlice(seamHits[1]));
        Assert.Equal(fragOracle.IndexOf("AlPhA", StringComparison.Ordinal), seamHits[0].Start.Value);

        var (emptyMatchRx, err3, _) = SearchEngine.FindMatches(doc, "^", new SearchOptions(UseRegex: true));
        Assert.Equal(string.Empty, err3);
        Assert.Empty(emptyMatchRx);

        var (_, invalidErr, _) = SearchEngine.FindMatches(doc, "[unclosed", new SearchOptions(UseRegex: true));
        Assert.NotEmpty(invalidErr);

        GenFromAlphabet("a-zA-Z0-9\\^$.*+?()[]{}|中", 0, 12).Sample(pattern =>
        {
            var (matches, _, _) = SearchEngine.FindMatches(doc, pattern, new SearchOptions(UseRegex: true));
            ByteOffset prevEnd = ByteOffset.Zero;
            foreach (Interval<ByteOffset> m in matches)
            {
                Assert.True(m.Start >= prevEnd && m.Start < m.End && m.End <= doc.ByteLength);
                Assert.True(IsScalarBoundary(doc, m.Start));
                Assert.True(IsScalarBoundary(doc, m.End));
                prevEnd = m.End;
            }
        }, iter: 80);
    }

    [Fact]
    public void SnippetParser_FuzzesMalformedSurrogatesAndOverflowSafely()
    {
        ParsedSnippet huge = SnippetParser.Parse("$99999999999999 ${99999999999999:ok}");
        Assert.Empty(huge.Tabstops);

        ParsedSnippet emojiCrlf = SnippetParser.Parse("a\r\n🚀${1:中文🚀}b$0");
        Assert.Equal(2, emojiCrlf.Tabstops.Length);
        var buf = CollaborativeBuffer.Create(new ReplicaId(1), emojiCrlf.ExpandedText);
        Assert.True(ActiveTabstops.FromParsedSnippet(buf, emojiCrlf, ByteOffset.Zero).IsActive);

        GenFromAlphabet("$01239{}:\\abc\r\n中", 0, 28).Sample(raw =>
        {
            string withEmoji = raw.Length > 2 ? raw.Insert(raw.Length / 2, "🚀") : raw;
            ParsedSnippet parsed = SnippetParser.Parse(withEmoji);
            Rope expanded = parsed.ExpandedText;
            var localBuf = CollaborativeBuffer.Create(new ReplicaId(1), expanded);

            foreach (ParsedSnippetTabstop stop in parsed.Tabstops)
            {
                Assert.True(stop.Span.Start >= ByteOffset.Zero && stop.Span.Start <= stop.Span.End && stop.Span.End <= expanded.ByteLength);
                Assert.True(IsScalarBoundary(expanded, stop.Span.Start));
                Assert.True(IsScalarBoundary(expanded, stop.Span.End));
            }

            _ = ActiveTabstops.FromParsedSnippet(localBuf, parsed, ByteOffset.Zero);
        }, iter: 120);
    }

    [Fact]
    public void BracketAnalyzer_FuzzesMultiByteUtf8AndSkipsStringsAndComments()
    {
        Rope code = Rope.FromChars("var s = \"(\"; // )\nfn(中文🚀[1])");
        MarkerTree<StylePayload> styles = MarkerTree<StylePayload>.BuildIntervals([
            new MarkerEntry<StylePayload>(new Interval<ByteOffset>(new ByteOffset(8), new ByteOffset(11)), new StylePayload(StyleClassId.String)),
            new MarkerEntry<StylePayload>(new Interval<ByteOffset>(new ByteOffset(13), new ByteOffset(17)), new StylePayload(StyleClassId.Comment)),
        ]);
        ImmutableArray<DecorationLayer<StyleSpan, StylePayload>> layers = [new(LayerKey<StyleSpan>.Syntax, styles)];

        Assert.False(BracketAnalyzer.TryFindMatchingPair(code, new ByteOffset(9), layers, out _, out _));
        Assert.True(code.TryFindNext("("u8, new ByteOffset(18), wrapAround: false, out Interval<ByteOffset> openHit));
        Assert.True(BracketAnalyzer.TryFindMatchingPair(code, openHit.Start, layers, out ByteOffset matchedOpen, out ByteOffset matchedClose));
        Assert.Equal(openHit.Start, matchedOpen);
        Assert.True(matchedClose > matchedOpen);

        GenFromAlphabet("()[]{}a中\n", 1, 24).Sample(s =>
        {
            Rope r = Rope.FromChars(s.Replace("a", "🚀"));
            ByteOffset pos = ByteOffset.Zero;
            while (pos <= r.ByteLength)
            {
                _ = BracketAnalyzer.TryFindMatchingPair(r, pos, [], out _, out _);
                if (pos == r.ByteLength)
                    break;
                pos = TextSegmentation.Step(r, pos, StepDirection.Forward, TextUnit.Grapheme);
            }
        }, iter: 60);
    }

    [Fact]
    public void DisplayMap_FuzzesOverlappingFoldsAndBlocksMonotonicTimelineInvariants()
    {
        Gen.Int[2, 30].SelectMany(
            lineCount => Gen.Int[0, lineCount - 1].Select(Gen.Int[0, lineCount - 1]).Array[0, 6],
            (lineCount, rawFolds) => (lineCount, rawFolds)).Sample(data =>
        {
            string doc = string.Join('\n', Enumerable.Range(0, data.lineCount).Select(i => $"line_{i}_中"));
            using var session = EditorSession.Create(new ReplicaId(1), Rope.FromChars(doc));
            Rope rope = session.Current.Text;
            DocumentSnapshot snap = session.Document.Current;

            var foldRegions = ImmutableArray.CreateBuilder<FoldRegion>();
            foreach (var (a, b) in data.rawFolds)
            {
                int s = Math.Min(a, b);
                int e = Math.Max(a, b);
                if (e > s)
                    foldRegions.Add(new FoldRegion(new Interval<ByteOffset>(rope.GetLineSpan(s).Start, rope.GetLineSpan(e).End)));
            }

            session.Document.SetFoldRegions(snap.Bind(foldRegions.ToImmutable()));
            session.FoldAll();
            session.SetBlocks(snap.Bind([new BlockZone("blk", data.lineCount / 2, BlockPlacement.BelowLine, "payload")]));

            DisplayMap map = DisplayMap.Build(new DisplayMapRequest(
                State: session.Current,
                LineHeight: 20.0,
                WrapColumns: 0,
                ShowCodeLens: false,
                ScrollBeyondLastLine: false,
                ViewportHeight: 300.0));

            Assert.InRange(map.RowCount, 1, data.lineCount);
            int prevRow = 0;
            for (double y = 0; y <= map.TotalHeight + 20.0; y += 17.0)
            {
                int rowIdx = map.FindRowAtY(y);
                Assert.InRange(rowIdx, prevRow, map.RowCount - 1);
                prevRow = rowIdx;
            }
        }, iter: 60);
    }

    [AvaloniaFact]
    public void LineLayoutEngine_FuzzesAllNativeRunsAndCoordinateRoundtrips()
    {
        var engine = new LineLayoutEngine(EditorViewOptions.Default, EditorPalette.Dark);
        var diagLayer = LayerKey<DiagnosticSpan>.PrimaryDiagnostics;

        GenFromAlphabet("ab\t中() ", 0, 24).Sample(raw =>
        {
            string textStr = raw.Length > 3 ? raw.Insert(2, "🚀") : raw;
            Rope rope = Rope.FromChars(textStr);
            using var session = EditorSession.Create(new ReplicaId(1), rope);

            if (rope.ByteLength.Value > 0)
            {
                DocumentSnapshot snap = session.Document.Current;
                ByteOffset mid = rope.SnapToScalarBoundary(new ByteOffset(rope.ByteLength.Value / 2), Affinity.Backward);
                session.Document.SetStyleLayer(
                    LayerKey<StyleSpan>.Syntax,
                    snap.Bind([new StyleSpan(new Interval<ByteOffset>(ByteOffset.Zero, mid), StyleClassId.Keyword, StyleModifiers.Bold | StyleModifiers.Italic)]));
                session.Document.SetDiagnosticLayer(
                    diagLayer,
                    snap.Bind([new DiagnosticSpan(new Interval<ByteOffset>(mid, rope.ByteLength), DiagnosticSeverity.Warning, "w", Tags: DiagnosticTag.Unnecessary | DiagnosticTag.Deprecated)]));
                session.Document.SetInlayHints(
                    snap.Bind([new InlayHint(mid, "hint", Affinity.Forward, "i1")]));
                session.SetGhostText(new GhostText(rope.ByteLength, "ghost"));
            }

            EditorSessionState state = session.Current;
            bool hasGhost = state.TryResolveGhostText(out GhostText resolvedGhost);
            var desc = new DisplayRowDescriptor(0, 0, 0, 0, false, rope.GetLineSpan(0), string.Empty, 4.0, 4.0, 24.0);
            FormattedVisualRow formatted = engine.FormatRow(desc, state, hasGhost, resolvedGhost, EditorPalette.Dark, showWhitespace: true);

            FormattedVisualRow rebound = formatted.WithDescriptor(desc with { TopY = 44.0, TextTopY = 44.0, BottomY = 64.0 });
            for (double x = -10.0; x <= rebound.Width + 20.0; x += 9.5)
            {
                ByteOffset hit = rebound.XToByteOffset(x, rope);
                Assert.True(hit >= ByteOffset.Zero && hit <= rope.ByteLength);
                Assert.True(IsScalarBoundary(rope, hit));
            }

            // Position-independent ShapedRowCacheKey must remain identical when row shifts vertically
            ShapedRowCacheKey k1 = engine.BuildRowCacheKey(desc, state, hasGhost, resolvedGhost, showWhitespace: true, bracketDepths: null);
            ShapedRowCacheKey k2 = engine.BuildRowCacheKey(desc with { RowIndex = 99, DocumentLine = 99, TopY = 2000.0 }, state, hasGhost, resolvedGhost, showWhitespace: true, bracketDepths: null);
            Assert.Equal(k1, k2);

            formatted.TextLine.Dispose();
        }, iter: 40, threads: 1);
    }

    [AvaloniaFact]
    public void EditorSurface_GutterLanes_AndUnalignedOverlayAnchors_WorkCleanlyInHeadless()
    {
        using var session = EditorSession.Create(new ReplicaId(1), Rope.FromChars("public void Foo(int a)\n{\n    // 中文🚀 TODO\n    return;\n}"));
        var editor = new EditorView { Session = session };
        editor.GutterLanes.AddLane(new TestMarkerLane());

        var window = new Window { Width = 900, Height = 600, Content = editor };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        for (int i = 0; i < 6; i++)
        {
            session.Execute(new InsertText(Rope.FromChars("x")));
            DocumentSnapshot snap = session.Document.Current;
            session.Document.SetStyleLayer(
                LayerKey<StyleSpan>.Syntax,
                snap.Bind([new StyleSpan(new Interval<ByteOffset>(ByteOffset.Zero, new ByteOffset(1)), StyleClassId.Keyword)]));
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            Assert.NotEqual(EditorHitResult.Empty, editor.HitTestSurface(new Point(80, 14)));
        }

        // Unaligned multi-byte offset inside "中文" snaps cleanly to scalar boundary without throwing
        Assert.True(session.Current.Text.TryFindNext("中文"u8, ByteOffset.Zero, wrapAround: false, out Interval<ByteOffset> cjkHit));
        ByteOffset unalignedMidUtf8 = cjkHit.Start + 1;
        using OverlayHandle handle = editor.Overlays.Show(
            new Border { Width = 40, Height = 20 },
            new OffsetOverlayAnchor(unalignedMidUtf8));
        handle.UpdateAnchor(new OffsetOverlayAnchor(unalignedMidUtf8));
        Assert.True(handle.IsOpen);

        window.Close();
    }

    [Fact]
    public void OverviewRuler_GeometryInvariants_HoldAcrossExtremeDocumentAndTrackHeights()
    {
        Gen.Select(
            Gen.Double[0.0, 2000.0],
            Gen.Double[0.0, 2000.0],
            Gen.Double[0.0, 2_500_000.0],
            Gen.Double[-500.0, 2_500_500.0])
        .Sample((trackHeight, viewportHeight, contentHeight, scrollOffsetY) =>
        {
            EditorOverviewRuler.ViewportLens lens = EditorOverviewRuler.ComputeViewportLens(
                trackHeight, viewportHeight, contentHeight, scrollOffsetY);

            Assert.True(double.IsFinite(lens.Top) && double.IsFinite(lens.Height));
            Assert.True(lens.Top >= 0.0);
            Assert.True(lens.Height >= 0.0);
            Assert.True(lens.Height <= trackHeight + 1e-6);
            Assert.True(lens.Top + lens.Height <= trackHeight + 1e-6);

            double safeContent = Math.Max(1.0, contentHeight);
            double safeViewport = Math.Clamp(viewportHeight, 0.0, safeContent);
            double maxScroll = safeContent - safeViewport;
            if (trackHeight > 0.0 && maxScroll > 0.0 && trackHeight > lens.Height + 1e-6)
            {
                double clampedScroll = Math.Clamp(scrollOffsetY, 0.0, maxScroll);
                double roundTripped = EditorOverviewRuler.ComputeScrollOffsetFromTrackY(
                    lens.Top + (lens.Height * 0.5),
                    trackHeight,
                    viewportHeight,
                    contentHeight);
                Assert.True(Math.Abs(roundTripped - clampedScroll) <= Math.Max(1e-3, maxScroll * 1e-6));
            }
        }, iter: 500);

        EditorOverviewRuler.ViewportLens bottomLens = EditorOverviewRuler.ComputeViewportLens(
            trackHeight: 706.0,
            viewportHeight: 706.0,
            contentHeight: 1_000_670.0,
            scrollOffsetY: 999_964.0);
        Assert.Equal(8.0, bottomLens.Height, precision: 6);
        Assert.Equal(698.0, bottomLens.Top, precision: 6);
    }

    private sealed class TestMarkerLane : IGutterLane
    {
        public string Id => "test.marker";
        public int Order => 50;
        public double MeasureWidth(in GutterLaneContext context) => 12.0;
        public void Render(DrawingContext drawingContext, Rect laneBounds, in GutterLaneContext context) { }
    }
}
