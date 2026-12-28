using System.Buffers;
using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

using Noqaro.Text;

namespace Noqaro.Controls.Editor.TreeSitter;

/// <summary>
/// Incremental Tree-sitter parser and query runner over <see cref="Rope"/>.
/// </summary>
public sealed class TreeSitterParser : IDisposable
{
    private sealed class RopeReadPinState(Rope rope) : IDisposable
    {
        public Rope Rope { get; } = rope;
        public MemoryHandle ActivePin;
        public bool HasActivePin;

        public void ReleasePin()
        {
            if (HasActivePin)
            {
                ActivePin.Dispose();
                ActivePin = default;
                HasActivePin = false;
            }
        }

        public void Dispose() => ReleasePin();
    }

    private readonly Lock _gate = new();
    private readonly TreeSitterGrammar _grammar;
    private IntPtr _parserPtr;
    private bool _disposed;

    public TreeSitterGrammar Grammar => _grammar;

    public TreeSitterParser(TreeSitterGrammar grammar)
    {
        ArgumentNullException.ThrowIfNull(grammar);
        _grammar = grammar;

        _parserPtr = TreeSitterNative.ts_parser_new();
        if (_parserPtr == IntPtr.Zero)
            throw new InvalidOperationException("Failed to allocate native TSParser.");

        if (!TreeSitterNative.ts_parser_set_language(_parserPtr, grammar.LanguageHandle))
        {
            TreeSitterNative.ts_parser_delete(_parserPtr);
            _parserPtr = IntPtr.Zero;
            throw new InvalidOperationException($"Native TSLanguage ABI mismatch for '{grammar.LanguageId}'.");
        }
    }

    public SyntaxTreeSnapshot Parse(
        DocumentSnapshot basis,
        SyntaxTreeSnapshot? previous = null,
        ChangeSet? changesSincePrevious = null)
    {
        ArgumentNullException.ThrowIfNull(basis);
        return Parse(basis.Text, previous, changesSincePrevious, basis);
    }

    /// <summary>
    /// Parses <paramref name="text"/>, reusing <paramref name="previous"/> incrementally when supplied.
    /// </summary>
    public unsafe SyntaxTreeSnapshot Parse(
        Rope text,
        SyntaxTreeSnapshot? previous = null,
        ChangeSet? changesSincePrevious = null,
        DocumentSnapshot? basis = null)
    {
        ArgumentNullException.ThrowIfNull(text);

        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            IntPtr editedOldTree = IntPtr.Zero;
            if (previous is not null &&
                changesSincePrevious is not null &&
                previous.LanguageId == _grammar.LanguageId &&
                changesSincePrevious.SourceLength == previous.Text.ByteLength &&
                changesSincePrevious.TargetLength == text.ByteLength)
            {
                editedOldTree = previous.CloneNativeTreeHandle();
                if (editedOldTree != IntPtr.Zero && !changesSincePrevious.IsIdentity)
                {
                    ApplyChangeSetToNativeTree(editedOldTree, previous.Text, changesSincePrevious);
                }
            }

            using var pinState = new RopeReadPinState(text);
            GCHandle gcHandle = GCHandle.Alloc(pinState);
            try
            {
                var input = new TSInput
                {
                    Payload = (void*)GCHandle.ToIntPtr(gcHandle),
                    Read = &ReadRopeChunkUtf8,
                    Encoding = TreeSitterNative.EncodingUtf8,
                    Decode = IntPtr.Zero
                };

                IntPtr newTreePtr = TreeSitterNative.ts_parser_parse(_parserPtr, editedOldTree, input);
                if (newTreePtr == IntPtr.Zero)
                    throw new InvalidOperationException("ts_parser_parse returned null TSTree.");

                return new SyntaxTreeSnapshot(newTreePtr, text, _grammar.LanguageId, basis);
            }
            finally
            {
                pinState.ReleasePin();
                if (gcHandle.IsAllocated)
                    gcHandle.Free();
                if (editedOldTree != IntPtr.Zero)
                    TreeSitterNative.ts_tree_delete(editedOldTree);
            }
        }
    }

    /// <summary>
    /// Queries syntax highlight spans over <paramref name="snapshot"/>.
    /// </summary>
    public unsafe ImmutableArray<StyleSpan> QueryHighlights(
        SyntaxTreeSnapshot snapshot,
        Interval<ByteOffset>? byteWindow = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        CompiledTreeSitterQuery? compiled = _grammar.GetCompiledHighlightQuery();
        if (compiled is null || compiled.Handle == IntPtr.Zero)
            return [];

        IntPtr treeCopy = snapshot.CloneNativeTreeHandle();
        if (treeCopy == IntPtr.Zero)
            return [];

        IntPtr cursor = TreeSitterNative.ts_query_cursor_new();
        try
        {
            TSNode root = TreeSitterNative.ts_tree_root_node(treeCopy);
            if (TreeSitterNative.ts_node_is_null(root))
                return [];

            if (byteWindow is { } win)
            {
                TreeSitterNative.ts_query_cursor_set_byte_range(
                    cursor,
                    (uint)Math.Max(0, win.Start.Value),
                    (uint)Math.Max(0, win.End.Value));
            }

            TreeSitterNative.ts_query_cursor_exec(cursor, compiled.Handle, root);

            StyleClassId?[] captureStyles = compiled.CaptureStyles;
            var spans = ImmutableArray.CreateBuilder<StyleSpan>(256);
            while (TreeSitterNative.ts_query_cursor_next_capture(cursor, out TSQueryMatch match, out uint captureIdx))
            {
                if (captureIdx >= match.CaptureCount)
                    continue;

                TSQueryCapture cap = match.Captures[captureIdx];
                if (cap.Index >= (uint)captureStyles.Length || captureStyles[cap.Index] is not { } styleClass)
                    continue;

                Interval<ByteOffset> interval = SyntaxTreeSnapshot.GetNodeByteInterval(cap.Node, snapshot.Text);
                if (!interval.IsEmpty)
                    spans.Add(new StyleSpan(interval, styleClass));
            }

            return spans.ToImmutable();
        }
        finally
        {
            TreeSitterNative.ts_query_cursor_delete(cursor);
            TreeSitterNative.ts_tree_delete(treeCopy);
        }
    }

    /// <summary>
    /// Queries foldable multi-line regions over <paramref name="snapshot"/>.
    /// </summary>
    public unsafe ImmutableArray<FoldRegion> QueryFolds(
        SyntaxTreeSnapshot snapshot,
        Interval<ByteOffset>? byteWindow = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        CompiledTreeSitterQuery? compiled = _grammar.GetCompiledFoldQuery();
        if (compiled is null || compiled.Handle == IntPtr.Zero)
            return [];

        IntPtr treeCopy = snapshot.CloneNativeTreeHandle();
        if (treeCopy == IntPtr.Zero)
            return [];

        IntPtr cursor = TreeSitterNative.ts_query_cursor_new();
        try
        {
            TSNode root = TreeSitterNative.ts_tree_root_node(treeCopy);
            if (TreeSitterNative.ts_node_is_null(root))
                return [];

            if (byteWindow is { } win)
            {
                TreeSitterNative.ts_query_cursor_set_byte_range(
                    cursor,
                    (uint)Math.Max(0, win.Start.Value),
                    (uint)Math.Max(0, win.End.Value));
            }

            TreeSitterNative.ts_query_cursor_exec(cursor, compiled.Handle, root);

            var folds = ImmutableArray.CreateBuilder<FoldRegion>(32);
            Rope text = snapshot.Text;

            while (TreeSitterNative.ts_query_cursor_next_capture(cursor, out TSQueryMatch match, out uint captureIdx))
            {
                if (captureIdx >= match.CaptureCount)
                    continue;

                TSNode node = match.Captures[captureIdx].Node;
                TSPoint sPt = TreeSitterNative.ts_node_start_point(node);
                TSPoint ePt = TreeSitterNative.ts_node_end_point(node);
                if (ePt.Row <= sPt.Row)
                    continue;

                Interval<ByteOffset> span = SyntaxTreeSnapshot.GetNodeByteInterval(node, text);
                if (span.IsEmpty)
                    continue;

                // Allman brace hoisting: when `{` sits alone on its own indented line beneath the declaration header,
                // attach the fold start to the end of the preceding declaration line (`void Foo() {⋯}`) just like Rider/VS Code.
                int startLine = text.ToPosition(span.Start).Line;
                if (startLine > 0)
                {
                    Interval<ByteOffset> braceLineSpan = text.GetLineSpan(startLine);
                    string prefixOnBraceLine = text.DecodeSlice(new Interval<ByteOffset>(braceLineSpan.Start, span.Start));
                    if (string.IsNullOrWhiteSpace(prefixOnBraceLine))
                    {
                        string headerLineText = text.DecodeSlice(text.GetLineSpan(startLine - 1));
                        if (!string.IsNullOrWhiteSpace(headerLineText))
                        {
                            ByteOffset headerEnd = text.GetLineSpan(startLine - 1).End;
                            span = new Interval<ByteOffset>(headerEnd, span.End);
                        }
                    }
                }

                folds.Add(new FoldRegion(span, "{⋯}"));
            }

            return folds.ToImmutable();
        }
        finally
        {
            TreeSitterNative.ts_query_cursor_delete(cursor);
            TreeSitterNative.ts_tree_delete(treeCopy);
        }
    }

    public unsafe ImmutableArray<SyntaxSymbolNode> QueryOutline(SyntaxTreeSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        CompiledTreeSitterQuery? compiled = _grammar.GetCompiledOutlineQuery();
        if (compiled is null || compiled.Handle == IntPtr.Zero)
            return [];

        IntPtr treeCopy = snapshot.CloneNativeTreeHandle();
        if (treeCopy == IntPtr.Zero)
            return [];

        IntPtr cursor = TreeSitterNative.ts_query_cursor_new();
        try
        {
            TSNode root = TreeSitterNative.ts_tree_root_node(treeCopy);
            if (TreeSitterNative.ts_node_is_null(root))
                return [];

            TreeSitterNative.ts_query_cursor_exec(cursor, compiled.Handle, root);

            SyntaxSymbolKind?[] symbolKinds = compiled.CaptureSymbolKinds;
            int nameCaptureIdx = compiled.NameCaptureIndex;
            Rope text = snapshot.Text;
            var rawItems = new List<RawOutlineItem>(32);
            var seen = new HashSet<(int Start, int End, string Name)>();

            while (TreeSitterNative.ts_query_cursor_next_match(cursor, out TSQueryMatch match))
            {
                if (match.CaptureCount == 0 || match.Captures == null)
                    continue;

                SyntaxSymbolKind? kind = null;
                TSNode symbolNode = default;
                TSNode nameNode = default;
                bool hasSymbol = false;
                bool hasName = false;

                for (ushort i = 0; i < match.CaptureCount; i++)
                {
                    TSQueryCapture cap = match.Captures[i];
                    if (cap.Index == (uint)nameCaptureIdx)
                    {
                        nameNode = cap.Node;
                        hasName = true;
                    }
                    else if (cap.Index < (uint)symbolKinds.Length && symbolKinds[cap.Index] is { } capKind)
                    {
                        kind = capKind;
                        symbolNode = cap.Node;
                        hasSymbol = true;
                    }
                }

                if (!hasSymbol || kind is not { } resolvedKind)
                    continue;

                Interval<ByteOffset> span = SyntaxTreeSnapshot.GetNodeByteInterval(symbolNode, text);
                if (span.IsEmpty)
                    continue;

                Interval<ByteOffset> selectionSpan = hasName
                    ? SyntaxTreeSnapshot.GetNodeByteInterval(nameNode, text)
                    : span;
                if (selectionSpan.IsEmpty)
                    selectionSpan = span;

                string rawName = ExtractCleanSymbolName(text, selectionSpan);
                if (string.IsNullOrWhiteSpace(rawName))
                    continue;

                if (!seen.Add((span.Start.Value, span.End.Value, rawName)))
                    continue;

                TSPoint startPt = TreeSitterNative.ts_node_start_point(symbolNode);
                TSPoint endPt = TreeSitterNative.ts_node_end_point(symbolNode);
                rawItems.Add(new RawOutlineItem(
                    rawName,
                    resolvedKind,
                    span,
                    selectionSpan,
                    (int)startPt.Row,
                    (int)Math.Max(startPt.Row, endPt.Row)));
            }

            if (rawItems.Count == 0)
                return [];

            rawItems.Sort(static (a, b) =>
            {
                int cmp = a.Span.Start.Value.CompareTo(b.Span.Start.Value);
                return cmp != 0 ? cmp : b.Span.End.Value.CompareTo(a.Span.End.Value);
            });

            return BuildOutlineHierarchy(rawItems);
        }
        finally
        {
            TreeSitterNative.ts_query_cursor_delete(cursor);
            TreeSitterNative.ts_tree_delete(treeCopy);
        }
    }

    private sealed class OutlineNodeBuilder(RawOutlineItem item)
    {
        public RawOutlineItem Item { get; } = item;
        public List<OutlineNodeBuilder> Children { get; } = [];

        public SyntaxSymbolNode Build() => new(
            Item.Name,
            Item.Kind,
            Item.Span,
            Item.SelectionSpan,
            Item.StartLine,
            Item.EndLine,
            Children.Count == 0 ? [] : [.. Children.Select(static c => c.Build())]);
    }

    private readonly record struct RawOutlineItem(
        string Name,
        SyntaxSymbolKind Kind,
        Interval<ByteOffset> Span,
        Interval<ByteOffset> SelectionSpan,
        int StartLine,
        int EndLine);

    private static string ExtractCleanSymbolName(Rope text, Interval<ByteOffset> nameSpan)
    {
        int maxBytes = Math.Min(nameSpan.End.Value - nameSpan.Start.Value, 160);
        if (maxBytes <= 0)
            return string.Empty;

        ByteOffset clampedEnd = text.SnapToScalarBoundary(new ByteOffset(nameSpan.Start.Value + maxBytes), Affinity.Backward);
        string slice = text.DecodeSlice(new Interval<ByteOffset>(nameSpan.Start, clampedEnd));
        int nl = slice.IndexOfAny(['\r', '\n']);
        if (nl >= 0)
            slice = slice[..nl];

        return slice.Trim();
    }

    private static ImmutableArray<SyntaxSymbolNode> BuildOutlineHierarchy(List<RawOutlineItem> sorted)
    {
        var roots = new List<OutlineNodeBuilder>();
        var stack = new Stack<OutlineNodeBuilder>();

        foreach (RawOutlineItem item in sorted)
        {
            while (stack.Count > 0)
            {
                Interval<ByteOffset> parentSpan = stack.Peek().Item.Span;
                bool isContained = item.Span.Start >= parentSpan.Start &&
                                   item.Span.End <= parentSpan.End &&
                                   item.Span != parentSpan;
                if (isContained)
                    break;

                stack.Pop();
            }

            var node = new OutlineNodeBuilder(item);
            if (stack.Count > 0)
                stack.Peek().Children.Add(node);
            else
                roots.Add(node);

            stack.Push(node);
        }

        var result = ImmutableArray.CreateBuilder<SyntaxSymbolNode>(roots.Count);
        foreach (OutlineNodeBuilder root in roots)
            result.Add(root.Build());
        return result.MoveToImmutable();
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;

            if (_parserPtr != IntPtr.Zero)
            {
                TreeSitterNative.ts_parser_delete(_parserPtr);
                _parserPtr = IntPtr.Zero;
            }
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static unsafe byte* ReadRopeChunkUtf8(void* payload, uint byteIndex, TSPoint position, uint* bytesRead)
    {
        _ = position;
        var pinState = (RopeReadPinState)GCHandle.FromIntPtr((IntPtr)payload).Target!;
        pinState.ReleasePin();

        Rope rope = pinState.Rope;
        if (byteIndex >= (uint)rope.ByteLength.Value)
        {
            *bytesRead = 0;
            return null;
        }

        var (chunkStart, chunkBytes) = rope.ReadChunkAt(new ByteOffset((int)byteIndex));
        int localOffset = (int)byteIndex - chunkStart.Value;
        ReadOnlyMemory<byte> tailSlice = chunkBytes[localOffset..];
        if (tailSlice.IsEmpty)
        {
            *bytesRead = 0;
            return null;
        }

        pinState.ActivePin = tailSlice.Pin();
        pinState.HasActivePin = true;
        *bytesRead = (uint)tailSlice.Length;
        return (byte*)pinState.ActivePin.Pointer;
    }

    private static void ApplyChangeSetToNativeTree(IntPtr treePtr, Rope baseRope, ChangeSet changes)
    {
        Rope working = baseRope;
        int deltaSoFar = 0;

        foreach (Splice sp in changes.Splices)
        {
            int liveStart = sp.SourceStart.Value + deltaSoFar;
            int liveOldEnd = liveStart + sp.Deleted.ByteLength.Value;
            int liveNewEnd = liveStart + sp.Inserted.ByteLength.Value;

            Utf8Position startPos = working.ToUtf8Position(new ByteOffset(liveStart));
            Utf8Position oldEndPos = working.ToUtf8Position(new ByteOffset(liveOldEnd));

            working = working.Replace(
                new Interval<ByteOffset>(new ByteOffset(liveStart), new ByteOffset(liveOldEnd)),
                sp.Inserted);

            Utf8Position newEndPos = working.ToUtf8Position(new ByteOffset(liveNewEnd));

            var edit = new TSInputEdit(
                StartByte: (uint)liveStart,
                OldEndByte: (uint)liveOldEnd,
                NewEndByte: (uint)liveNewEnd,
                StartPoint: new TSPoint((uint)startPos.Line, (uint)startPos.ByteColumn),
                OldEndPoint: new TSPoint((uint)oldEndPos.Line, (uint)oldEndPos.ByteColumn),
                NewEndPoint: new TSPoint((uint)newEndPos.Line, (uint)newEndPos.ByteColumn));

            TreeSitterNative.ts_tree_edit(treePtr, in edit);
            deltaSoFar += sp.ByteDelta;
        }
    }
}
