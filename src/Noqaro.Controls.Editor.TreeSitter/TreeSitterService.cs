using System.Collections.Immutable;
using System.Threading.Channels;
using Noqaro.Text;
using R3;

namespace Noqaro.Controls.Editor.TreeSitter;

internal sealed record SnapshotUpdatedMessage(
    DocumentSnapshot Previous,
    DocumentSnapshot Current,
    ChangeSet VisibleChanges);

internal sealed record ViewportChangedMessage(int FirstLine, int LastLine);

internal sealed record SwitchGrammarMessage(TreeSitterGrammar? Grammar);

internal sealed record FlushBarrierMessage(TaskCompletionSource Ack);

internal union ActorMessage(
    SnapshotUpdatedMessage,
    ViewportChangedMessage,
    SwitchGrammarMessage,
    FlushBarrierMessage);

/// <summary>
/// Maintains incremental syntax highlighting, folding, and symbol outline for an <see cref="EditorDocument"/>.
/// </summary>
public sealed class TreeSitterService : IDisposable, IAsyncDisposable
{
    private const int FullDocumentLineThreshold = 512;
    private const int ViewportOverscanLines = 80;
    private const int FoldFullDocumentLineThreshold = 4096;

    private readonly record struct LineWindow(int FirstLine, int LastLine)
    {
        public bool Contains(int firstLine, int lastLine) =>
            firstLine >= FirstLine && lastLine <= LastLine;
    }

    private readonly EditorDocument _document;
    private readonly Channel<ActorMessage> _channel;
    private readonly CancellationTokenSource _cts = new();
    private readonly ReactiveProperty<SyntaxTreeSnapshot?> _syntaxTree = new(null);
    private readonly ReactiveProperty<ImmutableArray<SyntaxSymbolNode>> _outline = new([]);
    private readonly IDisposable _transitionSubscription;
    private readonly Task _actorLoopTask;
    private int _disposed;

    public ReadOnlyReactiveProperty<SyntaxTreeSnapshot?> SyntaxTree => _syntaxTree;
    public ReadOnlyReactiveProperty<ImmutableArray<SyntaxSymbolNode>> Outline => _outline;

    public TreeSitterService(
        EditorDocument document,
        TreeSitterGrammar? initialGrammar = null,
        int initialVisibleLines = 120)
    {
        ArgumentNullException.ThrowIfNull(document);

        _document = document;
        _channel = Channel.CreateUnbounded<ActorMessage>(new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = false
        });

        TreeSitterParser? initialParser = null;
        SyntaxTreeSnapshot? seedTree = null;
        LineWindow? seedWindow = null;

        if (initialGrammar is not null)
        {
            initialParser = new TreeSitterParser(initialGrammar);
            DocumentSnapshot seedBasis = document.Current;
            seedTree = initialParser.Parse(seedBasis);

            seedWindow = ComputeOverscanWindow(seedBasis.Text.LineCount, 0, Math.Max(1, initialVisibleLines));
            Interval<ByteOffset>? hlBytes = ToByteWindow(seedBasis.Text, seedWindow);
            Interval<ByteOffset>? foldBytes = seedBasis.Text.LineCount > FoldFullDocumentLineThreshold ? hlBytes : null;

            ImmutableArray<StyleSpan> seedHighlights = initialParser.QueryHighlights(seedTree, hlBytes);
            ImmutableArray<FoldRegion> seedFolds = initialParser.QueryFolds(seedTree, foldBytes);
            ImmutableArray<SyntaxSymbolNode> seedOutline = initialParser.QueryOutline(seedTree);

            document.SetStyleLayer(LayerKey<StyleSpan>.Syntax, seedBasis.Bind(seedHighlights));
            document.SetFoldRegions(seedBasis.Bind(seedFolds));
            _syntaxTree.Value = seedTree;
            _outline.Value = seedOutline;
        }

        _transitionSubscription = document.Transitions.Subscribe(tr =>
        {
            if (!tr.VisibleChanges.IsIdentity)
            {
                _channel.Writer.TryWrite(new SnapshotUpdatedMessage(
                    tr.Previous,
                    tr.Current,
                    tr.VisibleChanges));
            }
        });

        _actorLoopTask = RunActorLoopAsync(initialParser, seedTree, seedWindow, _cts.Token);
    }

    public IDisposable BindViewport(ReadOnlyReactiveProperty<ViewportMetrics> viewport)
    {
        ArgumentNullException.ThrowIfNull(viewport);
        return viewport.Subscribe(m =>
        {
            if (m.ViewportHeight > 0)
                SetVisibleLineRange(m.FirstVisibleLine, m.LastVisibleLine);
        });
    }

    public void SetVisibleLineRange(int firstLine, int lastLine)
    {
        if (Volatile.Read(ref _disposed) != 0)
            return;
        _channel.Writer.TryWrite(new ViewportChangedMessage(Math.Max(0, firstLine), Math.Max(firstLine, lastLine)));
    }

    public void SetGrammar(TreeSitterGrammar? grammar)
    {
        if (Volatile.Read(ref _disposed) != 0)
            return;
        _channel.Writer.TryWrite(new SwitchGrammarMessage(grammar));
    }

    public async Task FlushPendingAsync(CancellationToken cancellationToken = default)
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_channel.Writer.TryWrite(new FlushBarrierMessage(tcs)))
            return;

        await tcs.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        await _document.FlushUiAsync(cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        _transitionSubscription.Dispose();
        try { await _cts.CancelAsync().ConfigureAwait(false); }
        catch (ObjectDisposedException) { }
        _channel.Writer.TryComplete();

        try
        {
            await _actorLoopTask.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        _transitionSubscription.Dispose();
        try { _cts.Cancel(); }
        catch (ObjectDisposedException) { }
        _channel.Writer.TryComplete();
    }

    private async Task RunActorLoopAsync(
        TreeSitterParser? initialParser,
        SyntaxTreeSnapshot? initialSnapshot,
        LineWindow? initialWindow,
        CancellationToken ct)
    {
        TreeSitterParser? parser = initialParser;
        SyntaxTreeSnapshot? currentSnapshot = initialSnapshot;
        LineWindow? activeWindow = initialWindow;
        ChannelReader<ActorMessage> reader = _channel.Reader;

        try
        {
            while (await reader.WaitToReadAsync(ct).ConfigureAwait(false))
            {
                while (reader.TryRead(out ActorMessage msg))
                {
                    switch (msg.Value)
                    {
                        case SwitchGrammarMessage(var nextGrammar):
                        {
                            parser?.Dispose();
                            parser = null;
                            currentSnapshot = null;

                            if (nextGrammar is null)
                            {
                                PublishClearedArtifacts();
                            }
                            else
                            {
                                parser = new TreeSitterParser(nextGrammar);
                                DocumentSnapshot curBasis = _document.Current;
                                SyntaxTreeSnapshot reparsed = parser.Parse(curBasis);
                                activeWindow = ClampWindow(activeWindow, curBasis.Text.LineCount);
                                PublishComputedArtifacts(parser, reparsed, activeWindow, includeFolds: true, includeOutline: true);
                                currentSnapshot = reparsed;
                            }
                            break;
                        }

                        case ViewportChangedMessage(var firstLine, var lastLine):
                        {
                            while (reader.TryPeek(out ActorMessage peeked) && peeked.Value is ViewportChangedMessage)
                            {
                                reader.TryRead(out ActorMessage nextVp);
                                var vp = (ViewportChangedMessage)nextVp.Value!;
                                firstLine = vp.FirstLine;
                                lastLine = vp.LastLine;
                            }

                            if (parser is null || currentSnapshot is null)
                            {
                                activeWindow = new LineWindow(firstLine, lastLine);
                                break;
                            }

                            int lineCount = currentSnapshot.Text.LineCount;
                            if (lineCount <= FullDocumentLineThreshold)
                                break;

                            if (activeWindow is { } existing && existing.Contains(firstLine, lastLine))
                                break;

                            activeWindow = ComputeOverscanWindow(lineCount, firstLine, lastLine);
                            PublishComputedArtifacts(
                                parser,
                                currentSnapshot,
                                activeWindow,
                                includeFolds: lineCount > FoldFullDocumentLineThreshold,
                                includeOutline: false);
                            break;
                        }

                        case SnapshotUpdatedMessage(var firstPrev, var latestBasis, var composedDelta):
                        {
                            var deferredBarriers = new List<TaskCompletionSource>();
                            while (reader.TryRead(out ActorMessage nextQueued))
                            {
                                if (nextQueued.Value is SnapshotUpdatedMessage nextEdit)
                                {
                                    if (firstPrev is not null && composedDelta.TargetLength == nextEdit.VisibleChanges.SourceLength)
                                        composedDelta = composedDelta.Compose(nextEdit.VisibleChanges);
                                    else
                                        firstPrev = null!;
                                    latestBasis = nextEdit.Current;
                                }
                                else if (nextQueued.Value is ViewportChangedMessage vp)
                                {
                                    activeWindow = ComputeOverscanWindow(latestBasis.Text.LineCount, vp.FirstLine, vp.LastLine);
                                }
                                else if (nextQueued.Value is FlushBarrierMessage barrier)
                                {
                                    deferredBarriers.Add(barrier.Ack);
                                }
                                else if (nextQueued.Value is SwitchGrammarMessage sg)
                                {
                                    parser?.Dispose();
                                    parser = sg.Grammar is not null ? new TreeSitterParser(sg.Grammar) : null;
                                    currentSnapshot = null;
                                    firstPrev = null!;
                                    if (parser is null)
                                        PublishClearedArtifacts();
                                }
                            }

                            if (parser is not null)
                            {
                                bool canIncrement = firstPrev is not null &&
                                                    currentSnapshot is not null &&
                                                    currentSnapshot.Text.ByteLength == composedDelta.SourceLength &&
                                                    currentSnapshot.Text.Hash == firstPrev.Text.Hash;

                                SyntaxTreeSnapshot nextTree = canIncrement
                                    ? parser.Parse(latestBasis, currentSnapshot, composedDelta)
                                    : parser.Parse(latestBasis);

                                activeWindow = ClampWindow(activeWindow, latestBasis.Text.LineCount);
                                PublishComputedArtifacts(parser, nextTree, activeWindow, includeFolds: true, includeOutline: true);
                                currentSnapshot = nextTree;
                            }

                            foreach (TaskCompletionSource ack in deferredBarriers)
                                ack.TrySetResult();
                            break;
                        }

                        case FlushBarrierMessage(var ack):
                            ack.TrySetResult();
                            break;
                    }
                }
            }
        }
        finally
        {
            parser?.Dispose();
            _syntaxTree.Dispose();
            _outline.Dispose();
            _cts.Dispose();
        }
    }

    private void PublishClearedArtifacts()
    {
        _document.PostToUi(() =>
        {
            if (Volatile.Read(ref _disposed) != 0)
                return;

            _syntaxTree.Value = null;
            _outline.Value = [];
            _document.ClearStyleLayer(LayerKey<StyleSpan>.Syntax);
            _document.ClearFoldRegions();
        });
    }

    private void PublishComputedArtifacts(
        TreeSitterParser parser,
        SyntaxTreeSnapshot snapshot,
        LineWindow? lineWindow,
        bool includeFolds,
        bool includeOutline)
    {
        Interval<ByteOffset>? hlBytes = ToByteWindow(snapshot.Text, lineWindow);
        ImmutableArray<StyleSpan> highlights = parser.QueryHighlights(snapshot, hlBytes);

        ImmutableArray<FoldRegion>? folds = null;
        if (includeFolds)
        {
            Interval<ByteOffset>? foldBytes = snapshot.Text.LineCount > FoldFullDocumentLineThreshold ? hlBytes : null;
            folds = parser.QueryFolds(snapshot, foldBytes);
        }

        ImmutableArray<SyntaxSymbolNode>? outline = includeOutline
            ? parser.QueryOutline(snapshot)
            : null;

        DocumentSnapshot basis = snapshot.Basis ?? _document.Current;

        _document.PostToUi(() =>
        {
            if (Volatile.Read(ref _disposed) != 0)
                return;

            _syntaxTree.Value = snapshot;
            if (outline is { } computedOutline)
                _outline.Value = computedOutline;

            _document.SetStyleLayer(LayerKey<StyleSpan>.Syntax, basis.Bind(highlights));
            if (folds is { } computedFolds)
                _document.SetFoldRegions(basis.Bind(computedFolds));
        });
    }

    private static LineWindow? ComputeOverscanWindow(int lineCount, int firstLine, int lastLine)
    {
        if (lineCount <= FullDocumentLineThreshold)
            return null;

        int start = Math.Max(0, firstLine - ViewportOverscanLines);
        int end = Math.Min(lineCount - 1, lastLine + ViewportOverscanLines);
        return new LineWindow(start, end);
    }

    private static LineWindow? ClampWindow(LineWindow? window, int lineCount)
    {
        if (lineCount <= FullDocumentLineThreshold)
            return null;
        if (window is not { } w)
            return ComputeOverscanWindow(lineCount, 0, 120);

        int start = Math.Clamp(w.FirstLine, 0, Math.Max(0, lineCount - 1));
        int end = Math.Clamp(w.LastLine, start, Math.Max(0, lineCount - 1));
        return new LineWindow(start, end);
    }

    private static Interval<ByteOffset>? ToByteWindow(Rope text, LineWindow? window)
    {
        if (window is not { } w || text.LineCount == 0)
            return null;

        int startLine = Math.Clamp(w.FirstLine, 0, text.LineCount - 1);
        int endLine = Math.Clamp(w.LastLine, startLine, text.LineCount - 1);
        ByteOffset start = text.GetLineSpan(startLine).Start;
        ByteOffset end = text.GetLineSpan(endLine).End;
        return new Interval<ByteOffset>(start, end);
    }
}

/// <summary>
/// Expands and shrinks selections along syntax tree nodes.
/// </summary>
public sealed class AstSelectionController(EditorSession editorSession, TreeSitterService syntaxService)
{
    private readonly Stack<SelectionSet> _history = new();
    private SelectionSet? _lastApplied;

    public bool ExpandSelection()
    {
        if (syntaxService.SyntaxTree.CurrentValue is not { IsDisposed: false } tree)
            return false;

        EditorSessionState state = editorSession.Current;
        if (tree.Text != state.Text)
            return false;

        SelectionSet current = state.Selections;
        if (_lastApplied is null || _lastApplied != current)
            _history.Clear();

        var expandedRanges = new SelectionRange[current.Count];
        bool anyExpanded = false;

        for (int i = 0; i < current.Count; i++)
        {
            SelectionRange r = current.Ranges[i];
            if (tree.TryFindEnclosingExpansion(r.Span, out SyntaxNodeInfo node))
            {
                expandedRanges[i] = new SelectionRange(node.Span.Start, node.Span.End);
                anyExpanded = true;
            }
            else
            {
                expandedRanges[i] = r;
            }
        }

        if (!anyExpanded)
            return false;

        _history.Push(current);
        SelectionSet next = SelectionSet.Canonicalize(expandedRanges, current.PrimaryIndex);
        editorSession.Execute(new SetSelections(next));
        _lastApplied = editorSession.Current.Selections;
        return true;
    }

    public bool ShrinkSelection()
    {
        EditorSessionState state = editorSession.Current;
        if (_lastApplied is null || _lastApplied != state.Selections || _history.Count == 0)
        {
            _history.Clear();
            _lastApplied = null;
            return false;
        }

        SelectionSet prior = _history.Pop();
        editorSession.Execute(new SetSelections(prior));
        _lastApplied = _history.Count > 0 ? editorSession.Current.Selections : null;
        return true;
    }
}
