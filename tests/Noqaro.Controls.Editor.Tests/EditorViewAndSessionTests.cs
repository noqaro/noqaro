using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Noqaro.Controls.Editor.Display;
using Noqaro.Text;
using R3;
using Xunit;
using SelectionMode = Noqaro.Text.SelectionMode;

namespace Noqaro.Controls.Editor.Tests;

public sealed class EditorViewAndSessionTests
{
    [Fact]
    public void VersionedBatch_ProjectsAsyncDecorationsAcrossConcurrentEdits_AndRejectsForeignSnapshot()
    {
        using var doc = EditorDocument.Create(new ReplicaId(1), Rope.FromChars("int value = 42;"));
        using var foreignDoc = EditorDocument.Create(new ReplicaId(2), Rope.FromChars("int other = 0;"));
        using var session = new EditorSession(doc);

        // Capture snapshot before user types "// header\n" (10 bytes) at offset 0
        DocumentSnapshot staleBasis = doc.Current;
        VersionedBatch<StyleSpan> asyncHighlightBatch = staleBasis.Bind(
        [
            new StyleSpan(new Interval<ByteOffset>(new ByteOffset(0), new ByteOffset(3)), StyleClassId.Keyword),
            new StyleSpan(new Interval<ByteOffset>(new ByteOffset(4), new ByteOffset(9)), StyleClassId.Variable)
        ]);

        session.Execute(new SetSelections(SelectionSet.Origin));
        session.Execute(new InsertText(Rope.FromChars("// header\n")));

        // Apply async batch computed against staleBasis: delta ring automatically shifts spans by +10 bytes!
        doc.SetStyleLayer(LayerKey<StyleSpan>.Syntax, asyncHighlightBatch);

        MarkerTree<StylePayload> tree = Assert.Single(session.Current.Document.StyleLayers).Tree;
        var entries = new List<MarkerEntry<StylePayload>>();
        foreach (MarkerEntry<StylePayload> entry in tree.QueryOverlapping(new Interval<ByteOffset>(ByteOffset.Zero, session.Current.Text.ByteLength)))
            entries.Add(entry);

        Assert.Equal(2, entries.Count);
        Assert.Equal("int", session.Current.Text.DecodeSlice(entries[0].Span));
        Assert.Equal("value", session.Current.Text.DecodeSlice(entries[1].Span));

        // Foreign document snapshot batch must throw ArgumentException
        VersionedBatch<StyleSpan> foreignBatch = foreignDoc.Current.Bind(
            [new StyleSpan(new Interval<ByteOffset>(ByteOffset.Zero, new ByteOffset(3)), StyleClassId.Keyword)]);
        Assert.Throws<ArgumentException>(() => doc.SetStyleLayer(LayerKey<StyleSpan>.Syntax, foreignBatch));
    }

    [Fact]
    public void DisplayMap_UnifiesFoldsControlBlocksInterLineTimelineAndBinarySearch()
    {
        Rope seed = Rope.FromChars("line0\n{\n  line2\n  line3\n}\nline5");
        using var session = EditorSession.Create(new ReplicaId(1), seed);

        var foldSpan = new Interval<ByteOffset>(seed.GetLineSpan(1).Start, seed.GetLineSpan(4).End);
        DocumentSnapshot snap = session.Document.Current;
        session.Document.SetFoldRegions(snap.Bind([new FoldRegion(foldSpan, "{⋯}")]));
        session.Document.SetCodeLenses(snap.Bind([CodeLens.AtLine(seed, 5, "▶ Run")]));
        session.SetBlocks(snap.Bind([new BlockZone("b1", 5, BlockPlacement.AboveLine, "card", BlockHeightMode.Auto)]));
        session.ToggleFoldAtLine(1);

        var measured = new Dictionary<string, double> { ["b1"] = 72.0 };
        DisplayMap map = DisplayMap.Build(new DisplayMapRequest(
            State: session.Current,
            LineHeight: 20.0,
            WrapColumns: 0,
            ShowCodeLens: true,
            ScrollBeyondLastLine: false,
            ViewportHeight: 300.0,
            MeasuredBlockHeights: measured));

        Assert.Equal(3, map.RowCount);
        Assert.Single(map.ControlBlocks);
        Assert.Equal(72.0, map.ControlBlocks[0].EffectiveHeight);
        Assert.Equal(2, map.InterLineRows.Length); // ControlBlock + CodeLens above line 5

        Assert.Equal(0, map.GetRowRangeForDocumentLine(0).FirstRowIndex);
        Assert.Equal(1, map.GetRowRangeForDocumentLine(2).FirstRowIndex);
        Assert.Equal(2, map.GetRowRangeForDocumentLine(5).FirstRowIndex);

        int foundInterIdx = map.FindFirstInterLineAtOrAfterY(map.ControlBlocks[0].TopY + 5.0);
        Assert.Equal(0, foundInterIdx);
        Assert.Equal(2, map.FindRowAtY(map.ControlBlocks[0].TopY + 10.0));
    }

    [Fact]
    public void TabstopEngine_CrdtAnchors_SupportSnippetsAndLinkedEdits()
    {
        using var session = EditorSession.Create(new ReplicaId(1), Rope.FromChars("int x = 1;\nint y = x + x;"));

        ImmutableArray<Interval<ByteOffset>> xs = session.Current.Text.FindAll("x"u8);
        Assert.Equal(3, xs.Length);

        session.BeginLinkedEdit(xs);
        Assert.True(session.Current.Tabstops.IsActive);
        Assert.Equal(3, session.Current.Selections.Count);

        session.Execute(new InsertText(Rope.FromChars("value")));
        Assert.Equal("int value = 1;\nint y = value + value;", session.Current.Text.ToString());

        session.Execute(new SetSelections(SelectionSet.Caret(session.Current.Text.ByteLength)));
        session.InsertSnippet("\npublic ${1:string} ${2:Name} { get; init; }$0");

        Assert.True(session.Current.Tabstops.IsActive);
        Assert.Equal("string", session.Current.Text.DecodeSlice(session.Current.Selections.Primary.Span));

        session.Execute(new InsertText(Rope.FromChars("int")));
        session.StepTabstop(1);
        Assert.Equal("Name", session.Current.Text.DecodeSlice(session.Current.Selections.Primary.Span));

        session.Execute(new InsertText(Rope.FromChars("Count")));
        session.StepTabstop(1);
        Assert.False(session.Current.Tabstops.IsActive);
        Assert.Contains("public int Count { get; init; }", session.Current.Text.ToString());
    }

    [AvaloniaFact]
    public void InputPipeline_PriorityAndEscapeCascade_WorkDeterministically()
    {
        var pipeline = new EditorInputPipeline();
        var log = new List<string>();

        using IDisposable low = pipeline.Register(new TestHandler(100, () => { log.Add("feature"); return false; }));
        using IDisposable high = pipeline.Register(new TestHandler(300, () => { log.Add("overlay"); return true; }));

        using var session = EditorSession.Create(new ReplicaId(1), Rope.FromChars("hello world"));
        var view = new EditorView { Session = session };

        bool handled = pipeline.DispatchKeyDown(new EditorKeyContext(view, session, new KeyEventArgs { Key = Key.Enter }));
        Assert.True(handled);
        Assert.Equal(["overlay"], log);

        high.Dispose();
        log.Clear();
        handled = pipeline.DispatchKeyDown(new EditorKeyContext(view, session, new KeyEventArgs { Key = Key.Enter }));
        Assert.False(handled);
        Assert.Equal(["feature"], log);

        // Escape cascade: GhostText -> Tabstops -> Multi-caret -> Search
        session.OpenSearch();
        session.BeginLinkedEdit([new Interval<ByteOffset>(new ByteOffset(0), new ByteOffset(5)), new Interval<ByteOffset>(new ByteOffset(6), new ByteOffset(11))]);
        session.SetGhostText(new GhostText(new ByteOffset(5), " /* ghost */"));
        Assert.True(session.Current.GhostText.IsActive);
        Assert.True(session.Current.Tabstops.IsActive);
        Assert.Equal(2, session.Current.Selections.Count);

        session.Escape();
        Assert.False(session.Current.GhostText.IsActive);
        Assert.True(session.Current.Tabstops.IsActive);

        session.Escape();
        Assert.False(session.Current.Tabstops.IsActive);
        Assert.Equal(2, session.Current.Selections.Count);

        session.Escape();
        Assert.Equal(1, session.Current.Selections.Count);
        Assert.True(session.Current.Search.IsOpen);

        session.Escape();
        Assert.False(session.Current.Search.IsOpen);
    }

    [Fact]
    public void EditorDocument_AndSplitEditorSessions_ConvergeUnderConcurrentCollaborativeEdits()
    {
        Rope seed = Rope.FromChars("alpha beta alpha");
        var aliceBuf = CollaborativeBuffer.Create(new ReplicaId(1), seed);
        var bobBuf = aliceBuf.Fork(new ReplicaId(2));

        using var aliceDoc = new EditorDocument(aliceBuf);
        using var aliceView1 = new EditorSession(aliceDoc);
        using var aliceView2 = new EditorSession(aliceDoc);
        using var bob = new EditorSession(new EditorDocument(bobBuf), ownsDocument: true);

        var aliceOps = new List<CrdtOperation>();
        using IDisposable sub = aliceDoc.Transitions.Subscribe(tr => aliceOps.AddRange(tr.BroadcastOperations));

        aliceView1.SetSearchQuery("alpha");
        aliceView1.SetSearchReplacement("omega");
        EditorDispatchResult replaced = aliceView1.ReplaceAllMatches();
        Assert.IsType<DispatchReplaced>(replaced.Value);
        Assert.Equal("omega beta omega", aliceView2.Current.Text.ToString());

        bob.Document.IntegrateRemote(aliceOps.ToArray());
        Assert.Equal(aliceView1.Current.Text, bob.Current.Text);

        aliceView1.IsReadOnly = true;
        Assert.IsType<DispatchRejectedReadOnly>(aliceView1.Execute(new InsertText(Rope.FromChars("!"))).Value);
    }

    [Fact]
    public void SoftWrap_WordBoundaries_HangingIndentCap_InlayAwareness_WrapCache_AndCaretAffinity()
    {
        var wrapCache = new WrapSliceCache();
        using var s1 = EditorSession.Create(new ReplicaId(1), Rope.FromChars("    var outcome = service.ComputeResult(alpha, beta);\nshort"));
        DisplayMap map = DisplayMap.Build(new DisplayMapRequest(s1.Current, 20.0, WrapColumns: 32, ShowCodeLens: false, ScrollBeyondLastLine: false, ViewportHeight: 200.0, WrapCache: wrapCache));

        var (firstRow, subCount) = map.GetRowRangeForDocumentLine(0);
        Assert.Equal(0, firstRow);
        Assert.True(subCount >= 2);

        DisplayRowDescriptor r0 = map.GetRow(0);
        DisplayRowDescriptor r1 = map.GetRow(1);
        Assert.Equal(0, r0.SubRowIndex);
        Assert.Equal(0, r0.HangingIndentColumns);
        Assert.True(r0.HasWrappedContinuation);
        Assert.Equal("    var outcome = ", s1.Current.Text.DecodeSlice(r0.VisibleByteSpan));

        Assert.Equal(1, r1.SubRowIndex);
        Assert.True(r1.IsContinuationRow);
        Assert.Equal(6, r1.HangingIndentColumns); // 4 spaces + 2 hanging indent

        // Inlay hint pushing line across wrap column
        using var inlaySession = EditorSession.Create(new ReplicaId(2), Rope.FromChars("int x = Compute(value);"));
        DisplayMap unwrapped = DisplayMap.Build(new DisplayMapRequest(inlaySession.Current, 20.0, WrapColumns: 28, ShowCodeLens: false, ScrollBeyondLastLine: false, ViewportHeight: 200.0));
        Assert.Equal(1, unwrapped.RowCount);

        inlaySession.Document.SetInlayHints(inlaySession.Document.Current.Bind([
            new InlayHint(new ByteOffset(5), ": ImmutableArray<int>", Affinity.Backward)
        ]));
        DisplayMap wrappedByInlay = DisplayMap.Build(new DisplayMapRequest(inlaySession.Current, 20.0, WrapColumns: 28, ShowCodeLens: false, ScrollBeyondLastLine: false, ViewportHeight: 200.0));
        Assert.True(wrappedByInlay.RowCount >= 2);

        // Ultra-long minified line fast-wrap guard
        using var miniSession = EditorSession.Create(new ReplicaId(3), Rope.FromChars(new string('x', DisplayMap.FastWrapByteThreshold + 500)));
        DisplayMap miniMap = DisplayMap.Build(new DisplayMapRequest(miniSession.Current, 20.0, WrapColumns: 80, ShowCodeLens: false, ScrollBeyondLastLine: false, ViewportHeight: 200.0));
        Assert.True(miniMap.RowCount > 200);
        Assert.Equal(ByteOffset.Zero, miniMap.GetRow(0).VisibleByteSpan.Start);
        Assert.Equal(miniSession.Current.Text.ByteLength, miniMap.GetRow(miniMap.RowCount - 1).VisibleByteSpan.End);

        // Seam affinity & two-stage Home/End navigation
        using var navSession = EditorSession.Create(new ReplicaId(4), Rope.FromChars("    alpha beta gamma delta epsilon zeta\n中文ab"));
        DisplayMap navMap = DisplayMap.Build(new DisplayMapRequest(navSession.Current, 20.0, WrapColumns: 22, ShowCodeLens: false, ScrollBeyondLastLine: false, ViewportHeight: 200.0));
        ByteOffset seam = navMap.GetRow(0).VisibleByteSpan.End;
        Assert.Equal(0, navMap.GetRowIndexForByteOffset(seam, Affinity.Backward));
        Assert.Equal(1, navMap.GetRowIndexForByteOffset(seam, Affinity.Forward));

        navSession.Execute(new MoveCaret(TextMotion.LineEnd, SelectionMode.Collapse), navMap);
        Assert.Equal(seam, navSession.Current.Selections.Primary.Head);
        Assert.Equal(Affinity.Backward, navSession.Current.Selections.Primary.HeadAffinity);

        navSession.Execute(new SetSelections(SelectionSet.Caret(seam + 3)), navMap);
        navSession.Execute(new MoveCaret(TextMotion.LineStart, SelectionMode.Collapse), navMap);
        Assert.Equal(seam, navSession.Current.Selections.Primary.Head);
        Assert.Equal(Affinity.Forward, navSession.Current.Selections.Primary.HeadAffinity);
    }

    [AvaloniaFact]
    public void EditorView_NonNullDefaultSession_SoftWrap_NativeTabAndPillRuns_AndSearchBar_WorkEndToEnd()
    {
        var prevCulture = EditorLocalization.Culture;
        EditorLocalization.Culture = CultureInfo.GetCultureInfo("en-US");
        try
        {
            // Default EditorView.Session is guaranteed non-null even before binding!
            var unboundView = new EditorView();
            Assert.NotNull(unboundView.Session);

            string longParagraph = "    \t" + string.Join(" ", Enumerable.Repeat("identifierToken", 16));
            using var session = EditorSession.Create(new ReplicaId(1), Rope.FromChars(longParagraph + "\nsecond identifierToken line"));
            session.Document.SetInlayHints(session.Document.Current.Bind([new InlayHint(new ByteOffset(5), "param:", Affinity.Forward)]));

            var view = new EditorView
            {
                Session = session,
                Options = EditorViewOptions.Default with
                {
                    WrapMode = EditorWrapMode.Viewport,
                    ShowWhitespace = true
                }
            };
            var window = new Window { Width = 360, Height = 260, Content = view };
            window.Show();
            Dispatcher.UIThread.RunJobs();

            EditorSurface surface = Assert.IsType<EditorSurface>(view.Surface);
            Assert.False(surface.CanHorizontallyScroll);
            Assert.NotNull(surface.CurrentFrame);
            int narrowRows = surface.CurrentFrame!.Map.RowCount;
            Assert.True(narrowRows > 2);

            DisplayRowDescriptor sub0 = surface.CurrentFrame.Map.GetRow(0);
            ByteOffset seam = sub0.VisibleByteSpan.End;
            Assert.True(view.TryGetViewportRectForOffset(seam, out Rect endOfRow0, Affinity.Backward));
            Assert.True(view.TryGetViewportRectForOffset(seam, out Rect startOfRow1, Affinity.Forward));
            Assert.True(startOfRow1.Y > endOfRow0.Y);
            Assert.True(endOfRow0.X > startOfRow1.X);

            // Render native TabStopRun + InlinePillRun + whitespace dots through Skia
            using var rtb = new RenderTargetBitmap(new PixelSize(360, 260), new Vector(96, 96));
            rtb.Render(window);

            session.OpenSearch();
            session.SetSearchQuery("IDENTIFIERTOKEN");
            session.SetSearchOptions(new SearchOptions(MatchCase: false));
            Dispatcher.UIThread.RunJobs();

            EditorSearchHeaderBar searchBar = view.GetVisualDescendants().OfType<EditorSearchHeaderBar>().Single();
            TextBlock countBlock = searchBar.GetVisualDescendants().OfType<TextBlock>().First(tb => tb.Name == "PART_MatchCountText");
            Assert.Equal("1 of 17", countBlock.Text);

            session.SetSearchOptions(new SearchOptions(UseRegex: true));
            session.SetSearchQuery("[unclosed");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("Invalid regex", countBlock.Text);

            window.Width = 900;
            Dispatcher.UIThread.RunJobs();
            int wideRows = surface.CurrentFrame!.Map.RowCount;
            Assert.True(wideRows < narrowRows);

            view.Options = view.Options with { WrapMode = EditorWrapMode.Bounded, WrapColumn = 40 };
            Dispatcher.UIThread.RunJobs();
            Assert.True(surface.CurrentFrame!.Map.RowCount > wideRows);
            Assert.Equal(40, surface.CurrentFrame.Map.WrapColumns);

            window.Close();
        }
        finally
        {
            EditorLocalization.Culture = prevCulture;
        }
    }

    [Fact]
    public void DocumentInlayHints_ViewportGhostText_SyntaxAwareAutoClose_AndAdvancedSearch_HoldInvariants()
    {
        using var doc = EditorDocument.Create(new ReplicaId(1), Rope.FromChars("fn(x)"));
        using var paneA = new EditorSession(doc);
        using var paneB = new EditorSession(doc);

        doc.SetInlayHints(doc.Current.Bind([
            new InlayHint(new ByteOffset(3), "backward:", Affinity.Backward),
            new InlayHint(new ByteOffset(3), "arg:", Affinity.Forward)
        ]));
        paneA.SetGhostText(new GhostText(new ByteOffset(4), " + 1"));

        Assert.Equal(2, paneA.Current.Document.InlayHints.Count);
        Assert.True(paneA.Current.GhostText.IsActive);
        Assert.False(paneB.Current.GhostText.IsActive);

        paneA.Execute(new SetSelections(SelectionSet.Caret(new ByteOffset(3))));
        paneA.Execute(new InsertText(Rope.FromChars("val_")));

        Assert.False(paneA.Current.GhostText.IsActive);
        var remapped = new List<MarkerEntry<InlayHintPayload>>();
        foreach (var item in paneB.Current.Document.InlayHints.QueryOverlapping(new Interval<ByteOffset>(ByteOffset.Zero, paneB.Current.Text.ByteLength)))
            remapped.Add(item);

        Assert.Equal(2, remapped.Count);
        Assert.Equal(new ByteOffset(3), remapped[0].Span.Start);
        Assert.Equal(new ByteOffset(7), remapped[1].Span.Start);

        // Syntax-aware auto-close suppresses closing '(' inside comments/strings!
        using var codeSession = EditorSession.Create(new ReplicaId(2), Rope.FromChars("// comment "));
        codeSession.Document.SetStyleLayer(
            LayerKey<StyleSpan>.Syntax,
            codeSession.Document.Current.Bind([new StyleSpan(new Interval<ByteOffset>(ByteOffset.Zero, codeSession.Current.Text.ByteLength), StyleClassId.Comment)]));
        codeSession.Execute(new SetSelections(SelectionSet.Caret(codeSession.Current.Text.ByteLength)));
        codeSession.Execute(new InsertText(Rope.FromChars("(")));
        Assert.Equal("// comment (", codeSession.Current.Text.ToString());

        // Regex capture ($1, $2), PreserveCase, and CRDT-anchored SearchInSelection
        using var rxSession = EditorSession.Create(new ReplicaId(3), Rope.FromChars("Log(\"alpha\", x);\nLog(\"beta\", y);"));
        rxSession.OpenSearch(expandReplace: true);
        rxSession.SetSearchOptions(new SearchOptions(UseRegex: true));
        rxSession.SetSearchQuery(@"Log\(""([^""]+)"",\s*(\w+)\)");
        rxSession.SetSearchReplacement(@"Trace($2, ""$1"")");
        Assert.Equal(new DispatchReplaced(2), rxSession.ReplaceAllMatches().Value);
        Assert.Equal("Trace(x, \"alpha\");\nTrace(y, \"beta\");", rxSession.Current.Text.ToString());

        using var caseSession = EditorSession.Create(new ReplicaId(4), Rope.FromChars("USERTOKEN / UserToken / userToken"));
        caseSession.OpenSearch(expandReplace: true);
        caseSession.SetSearchOptions(new SearchOptions(PreserveCase: true));
        caseSession.SetSearchQuery("usertoken");
        caseSession.SetSearchReplacement("sessionKey");
        caseSession.ReplaceAllMatches();
        Assert.Equal("SESSIONKEY / SessionKey / sessionKey", caseSession.Current.Text.ToString());
    }

    [Fact]
    public void MultiLineGhostText_CodeLens_AndColumnBoxSelection_WorkCleanly()
    {
        using var session = EditorSession.Create(
            new ReplicaId(1),
            Rope.FromChars("void Run()\n{\n    \n}\ncolA  10\ncolB  20\ns"));

        ByteOffset bodyOffset = session.Current.Text.GetLineSpan(2).End;
        session.Execute(new SetSelections(SelectionSet.Caret(bodyOffset)));
        session.SetGhostText(new GhostText(bodyOffset, "var total = 42;\n    return;"));

        session.Document.SetCodeLenses(session.Document.Current.Bind([
            CodeLens.AtLine(session.Current.Text, 0, "▶ Run"),
            CodeLens.AtLine(session.Current.Text, 0, "2 refs")
        ]));

        DisplayMap mapWithVirtuals = DisplayMap.Build(new DisplayMapRequest(
            State: session.Current,
            LineHeight: 20.0,
            WrapColumns: 0,
            ShowCodeLens: true,
            ScrollBeyondLastLine: false,
            ViewportHeight: 300.0));

        Assert.Contains(mapWithVirtuals.InterLineRows, static r => r.Value is CodeLensInterLine { Items.Length: 2 });
        Assert.Contains(mapWithVirtuals.InterLineRows, static r => r.Value is GhostTailInterLine { ContinuationLines.Length: 1 });

        Assert.IsType<DispatchApplied>(session.AcceptNextGhostWord().Value);
        Assert.True(session.Current.GhostText.IsActive);
        Assert.Contains("    var", session.Current.Text.DecodeSlice(session.Current.Text.GetLineSpan(2)));

        Assert.IsType<DispatchApplied>(session.AcceptGhostText().Value);
        Assert.False(session.Current.GhostText.IsActive);
        Assert.Contains("var total = 42;\n    return;", session.Current.Text.ToString());

        DisplayMap boxMap = DisplayMap.Build(new DisplayMapRequest(session.Current, 20.0, 0, false, false, 300.0));
        int lastRow = boxMap.RowCount - 1;
        SelectionSet colSels = boxMap.BuildColumnSelections(lastRow - 2, 0, lastRow, 4);
        Assert.Equal(3, colSels.Count);
        Assert.Equal("colA", session.Current.Text.DecodeSlice(colSels.Ranges[0].Span));
        Assert.Equal("colB", session.Current.Text.DecodeSlice(colSels.Ranges[1].Span));
        Assert.Equal("s", session.Current.Text.DecodeSlice(colSels.Ranges[2].Span));
    }

    [AvaloniaFact]
    public void StickyScroll_OverviewRuler_RainbowBrackets_50kLines_AndDiffEditorView_HeadlessEndToEnd()
    {
        var sb = new StringBuilder();
        sb.AppendLine("namespace Demo {");
        sb.AppendLine("    public class Outer {");
        for (int i = 0; i < 40; i++)
            sb.AppendLine($"        public int Field_{i} = ({i} + [{i}]);");
        sb.AppendLine("    }");
        sb.AppendLine("}");

        Rope nestedText = Rope.FromChars(sb.ToString());
        using var session = EditorSession.Create(new ReplicaId(1), nestedText);
        DocumentSnapshot snap = session.Document.Current;
        session.Document.SetFoldRegions(snap.Bind([
            new FoldRegion(new Interval<ByteOffset>(nestedText.GetLineSpan(0).Start, nestedText.GetLineSpan(43).End), "{⋯}"),
            new FoldRegion(new Interval<ByteOffset>(nestedText.GetLineSpan(1).Start, nestedText.GetLineSpan(42).End), "{⋯}")
        ]));
        session.Document.SetCodeLenses(snap.Bind([CodeLens.AtLine(nestedText, 1, "4 references")]));
        session.Document.SetDiagnosticLayer(
            LayerKey<DiagnosticSpan>.PrimaryDiagnostics,
            snap.Bind([new DiagnosticSpan(nestedText.GetLineSpan(10), DiagnosticSeverity.Error, "Err")]));

        var view = new EditorView
        {
            Session = session,
            Options = EditorViewOptions.Default with
            {
                EnableStickyScroll = true,
                MaxStickyScrollLines = 3,
                ShowOverviewRuler = true,
                ColorizeBracketPairs = true,
                HighlightActiveIndentGuide = true,
                Rulers = [40, 80]
            }
        };

        var win = new Window { Width = 640, Height = 260, Content = view };
        win.Show();
        Dispatcher.UIThread.RunJobs();

        view.Surface!.Offset = new Vector(0, 220);
        win.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        Assert.NotNull(view.StickyHeader);
        Assert.True(view.StickyHeader!.IsVisible);
        Assert.Equal([0, 1], view.StickyHeader.PinnedDocumentLines);
        Assert.NotNull(view.OverviewRuler);
        Assert.True(view.OverviewRuler!.IsVisible);

        using (var rtb = new RenderTargetBitmap(new PixelSize(640, 260), new Vector(96, 96)))
            rtb.Render(win);

        // Verify DiffEditorView SideBySide alignment, scroll sync, Inline switch, and RevertHunkAtCaret
        using var diffSession = DiffSession.Create(
            Rope.FromChars("line1\nline2\nline3\n"),
            Rope.FromChars("line1\nline2_mod\nadded_a\nadded_b\nline3\n"),
            DiffViewMode.SideBySide);

        var diffView = new DiffEditorView { Session = diffSession };
        win.Content = diffView;
        win.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        Assert.NotEmpty(diffSession.OriginalSession.Current.DiffAlignmentGaps);
        diffView.ModifiedEditor!.Surface!.Offset = new Vector(0, 24);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(24.0, diffView.OriginalEditor!.Surface!.Offset.Y, precision: 1);

        using (var rtbDiff = new RenderTargetBitmap(new PixelSize(640, 260), new Vector(96, 96)))
            rtbDiff.Render(win);

        diffSession.SetViewMode(DiffViewMode.Inline);
        win.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        Assert.NotEmpty(diffSession.ModifiedSession.Current.InlineDeletedBlocks);

        using (var rtbInline = new RenderTargetBitmap(new PixelSize(640, 260), new Vector(96, 96)))
            rtbInline.Render(win);

        Assert.True(diffSession.RevertHunkAtCaret());
        Assert.Equal("line1\nline2\nline3\n", diffSession.ModifiedSession.Current.Text.ToString());

        // 50,000-line stress scroll to bottom & Skia render
        var largeSb = new StringBuilder(50_000 * 32);
        largeSb.AppendLine("namespace Stress {");
        for (int i = 1; i < 49_999; i++)
            largeSb.Append("    var line_").Append(i).AppendLine(" = 42;");
        largeSb.AppendLine("}");

        using var largeSession = EditorSession.Create(new ReplicaId(9), Rope.FromChars(largeSb.ToString()));
        view.Session = largeSession;
        win.Content = view;
        win.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        view.Surface.Offset = new Vector(0, view.Surface.Extent.Height);
        win.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        using (var rtbLarge = new RenderTargetBitmap(new PixelSize(640, 260), new Vector(96, 96)))
            rtbLarge.Render(win);

        win.Close();
    }

    [AvaloniaFact]
    public async Task IntelligenceOverlays_CancelStaleRequests_FuzzyFilter_AndLightDismissOnOutsideClick()
    {
        using var session = EditorSession.Create(
            new ReplicaId(1),
            Rope.FromChars("var hit = source.FindNext(\"tok\"u8);\nsource."));

        var externalButton = new Button { Content = "External Toolbar", Width = 140, Height = 28 };
        var view = new EditorView { Session = session, Height = 220 };
        var root = new StackPanel { Children = { externalButton, view } };
        var win = new Window { Width = 720, Height = 360, Content = root };

        var staleGate = new TaskCompletionSource<CompletionResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken capturedFirstToken = default;
        int callCount = 0;

        var completion = new CompletionFeature(new DelegateCompletionSource(async (ctx, ct) =>
        {
            int idx = Interlocked.Increment(ref callCount);
            if (idx == 1)
            {
                capturedFirstToken = ct;
                return await staleGate.Task.WaitAsync(ct);
            }

            return new CompletionResponse(
                Interval<ByteOffset>.EmptyAt(ctx.CaretOffset),
                [
                    new CompletionItem("FindAll", CompletionItemKind.Method, "ImmutableArray", "Finds all matches"),
                    new CompletionItem("TryFindNext", CompletionItemKind.Method, "bool", "Finds next match"),
                    new CompletionItem("Slice", CompletionItemKind.Method, "Rope", "Slices rope")
                ]);
        }));
        view.InstallFeature(completion);

        var sigHelp = new SignatureHelpFeature(new DelegateSignatureHelpSource((doc, caret) =>
        {
            string prefix = doc.Text.DecodeSlice(new Interval<ByteOffset>(ByteOffset.Zero, caret));
            if (!prefix.Contains('('))
                return Task.FromResult(SignatureHelpResult.None);

            return Task.FromResult<SignatureHelpResult>(new SignatureHelpFound(
                new SignatureHelp(
                    [new SignatureInformation("FindNext(needle, start)", "Searches UTF-8 bytes", [new ParameterDocumentation("needle"), new ParameterDocumentation("start")])],
                    0,
                    0)));
        }));
        view.InstallFeature(sigHelp);

        win.Show();
        view.FocusSurface();
        Dispatcher.UIThread.RunJobs();

        // 1. Stale async completion request is cancelled when superseded
        session.Execute(new SetSelections(SelectionSet.Caret(session.Current.Text.ByteLength)));
        completion.Trigger();
        completion.Trigger();
        await Task.Yield();
        Dispatcher.UIThread.RunJobs();

        Assert.True(capturedFirstToken.IsCancellationRequested);
        Assert.True(completion.IsSessionOpen);

        // Typing "Sl" filters live via CRDT-anchored applicable span without closing popup
        session.Execute(new InsertText(Rope.FromChars("Sl")));
        Dispatcher.UIThread.RunJobs();
        Assert.True(completion.IsSessionOpen);

        // Clicking external toolbar button light-dismisses the overlay
        Point extPoint = externalButton.TranslatePoint(new Point(20, 12), win)!.Value;
        win.MouseDown(extPoint, MouseButton.Left);
        win.MouseUp(extPoint, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        Assert.False(completion.IsSessionOpen);

        // 2. Signature help opens inside '(' and light-dismisses on outside click
        Assert.True(session.Current.Text.TryFindNext("FindNext("u8, ByteOffset.Zero, wrapAround: false, out Interval<ByteOffset> callSpan));
        session.Execute(new SetSelections(SelectionSet.Caret(callSpan.End)));
        sigHelp.Trigger();
        await Task.Yield();
        Dispatcher.UIThread.RunJobs();
        Assert.True(sigHelp.IsOpen);

        win.MouseDown(extPoint, MouseButton.Left);
        win.MouseUp(extPoint, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        Assert.False(sigHelp.IsOpen);

        win.Close();
    }

    private sealed class TestHandler(int priority, Func<bool> onKeyDown) : IEditorInputHandler
    {
        public int Priority => priority;
        public bool OnKeyDown(in EditorKeyContext context) => onKeyDown();
    }

    private sealed class DelegateCompletionSource(Func<CompletionContext, CancellationToken, Task<CompletionResponse>> fn) : ICompletionSource
    {
        public Task<CompletionResponse> ProvideCompletionsAsync(CompletionContext context, CancellationToken cancellationToken = default) =>
            fn(context, cancellationToken);
    }

    private sealed class DelegateSignatureHelpSource(Func<DocumentSnapshot, ByteOffset, Task<SignatureHelpResult>> fn) : ISignatureHelpSource
    {
        public Task<SignatureHelpResult> ProvideSignatureHelpAsync(DocumentSnapshot document, ByteOffset caretOffset, CancellationToken cancellationToken = default) =>
            fn(document, caretOffset);
    }
}
