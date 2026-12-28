using System.Collections.Immutable;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Input.TextInput;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Noqaro.Controls.Editor.Display;
using Noqaro.Controls.Editor.Themes;
using Noqaro.Text;
using R3;

namespace Noqaro.Controls.Editor;

/// <summary>
/// Scrollable text rendering surface for <see cref="EditorView"/>.
/// </summary>
public sealed class EditorSurface : Control, ILogicalScrollable
{
    private const int MaxRowCacheEntries = 2048;

    private readonly record struct CachedRowEntry(FormattedVisualRow Row, long LastUsedTick);

    private readonly EditorRenderer _renderer = new();
    private readonly WrapSliceCache _wrapCache = new();
    private readonly Dictionary<ShapedRowCacheKey, CachedRowEntry> _rowCache = new(256);
    private readonly Dictionary<string, Control> _activeBlockControls = new(StringComparer.Ordinal);
    private readonly Dictionary<string, double> _measuredBlockHeights = new(StringComparer.Ordinal);
    private readonly List<CodeLensHitBounds> _codeLensHitBounds = new(16);
    private readonly EditorImeClient _imeClient;
    private readonly EditorPointerController _pointerController;
    private readonly EditorTextInputController _textInputController;
    private readonly DispatcherTimer _caretBlinkTimer;
    private readonly DispatcherTimer _hoverTimer;

    private EditorSession _session;
    private IDisposable? _sessionSubscription;
    private EditorViewOptions _options = EditorViewOptions.Default;
    private EditorPalette _palette = EditorPalette.Dark;
    private LineLayoutEngine _layoutEngine;
    private DisplayMap? _displayMap;
    private ViewportFrame? _currentFrame;

    private EventHandler? _scrollInvalidated;
    private Size _extent;
    private Size _viewport;
    private Vector _offset;
    private double _maxObservedRowWidth = 120.0;
    private long _cacheTick;
    private bool _caretBlinkVisible = true;
    private CodeLens? _hoveredCodeLens;
    private Point _lastHoverPoint;
    private bool _hasHoverCandidate;

    internal EditorView? OwnerView { get; set; }
    internal EditorSession Session => _session;
    internal EditorViewOptions Options => _options;
    internal EditorPalette Palette => _palette;
    internal ViewportFrame? CurrentFrame => _currentFrame;
    internal IDisplayNavigator DisplayNavigator => _displayMap ?? (IDisplayNavigator)LogicalDisplayNavigator.Instance;
    internal EditorTextInputController TextInputController => _textInputController;
    internal EditorPointerController PointerController => _pointerController;

    internal double LineHeight => _layoutEngine.LineHeight;
    internal double CharAdvanceWidth => _layoutEngine.CharAdvanceWidth;
    internal Typeface Typeface => _layoutEngine.Typeface;
    internal double FontSize => _layoutEngine.FontSize;

    internal event Action? FrameChanged;

    static EditorSurface()
    {
        FocusableProperty.OverrideDefaultValue<EditorSurface>(true);
        TextInputMethodClientRequestedEvent.AddClassHandler<EditorSurface>((surface, e) =>
        {
            e.Client = surface._imeClient;
        });
    }

    public EditorSurface()
    {
        ClipToBounds = true;
        _session = EditorSession.CreateEmpty();
        _layoutEngine = new LineLayoutEngine(_options, _palette);
        _imeClient = new EditorImeClient(this);
        _pointerController = new EditorPointerController(this);
        _textInputController = new EditorTextInputController(this);

        _caretBlinkTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(530), DispatcherPriority.Background, (_, _) =>
        {
            if (!IsFocused)
                return;
            _caretBlinkVisible = !_caretBlinkVisible;
            InvalidateVisual();
        });

        _hoverTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(320), DispatcherPriority.Background, (_, _) =>
        {
            _hoverTimer!.Stop();
            if (!_hasHoverCandidate || OwnerView is null)
                return;

            EditorHitResult hit = HitTest(_lastHoverPoint);
            var ctx = new EditorHoverContext(OwnerView, _session, _lastHoverPoint, hit);
            OwnerView.Inputs.DispatchHover(in ctx);
        });

        BindSession(_session);
    }

    #region ILogicalScrollable

    public bool CanHorizontallyScroll { get; set; } = true;
    public bool CanVerticallyScroll { get; set; } = true;
    public bool IsLogicalScrollEnabled => true;
    public Size ScrollSize => new(Math.Max(8.0, _layoutEngine.CharAdvanceWidth * 3.0), _layoutEngine.LineHeight * 3.0);
    public Size PageScrollSize => new(Math.Max(64.0, _viewport.Width * 0.85), Math.Max(_layoutEngine.LineHeight, _viewport.Height - _layoutEngine.LineHeight));
    public Size Extent => _extent;
    public Size Viewport => _viewport;

    public Vector Offset
    {
        get => _offset;
        set
        {
            Vector clamped = ClampScrollOffset(value, _extent, _viewport);
            if (_offset.Equals(clamped))
                return;

            _offset = clamped;
            RebuildFrame(rebuildDisplayMap: false);
            RaiseScrollInvalidated();
            OwnerView?.Overlays.RepositionAll();
        }
    }

    event EventHandler? ILogicalScrollable.ScrollInvalidated
    {
        add => _scrollInvalidated += value;
        remove => _scrollInvalidated -= value;
    }

    public bool BringIntoView(Control target, Rect targetRect) => false;
    public Control? GetControlInDirection(NavigationDirection direction, Control? from) => null;
    public void RaiseScrollInvalidated(EventArgs e) => _scrollInvalidated?.Invoke(this, e);

    #endregion

    internal void BindSession(EditorSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (ReferenceEquals(_session, session) && _sessionSubscription is not null)
            return;

        _sessionSubscription?.Dispose();
        _pointerController.CancelDrag();
        _session = session;
        _maxObservedRowWidth = 120.0;
        _offset = default;
        ClearBlockControls();

        var disposables = new CompositeDisposable();
        disposables.Add(_session.State.Subscribe(_ =>
        {
            ResetCaretBlink();
            RebuildFrame(rebuildDisplayMap: true);
            _imeClient.NotifyLayoutOrSelectionChanged();
            OwnerView?.Overlays.RepositionAll();
        }));

        disposables.Add(_session.Document.Peers.Subscribe(_ =>
        {
            RebuildFrame(rebuildDisplayMap: false);
        }));

        disposables.Add(_session.UiEffects.Subscribe(effect =>
        {
            switch (effect.Value)
            {
                case RevealPrimaryCaretEffect:
                    RevealPrimaryCaret();
                    break;
                case RevealByteSpanEffect(var span):
                    RevealByteSpan(span);
                    break;
                case FocusEditorSurfaceEffect:
                    Focus();
                    break;
                case FocusSearchInputEffect:
                    OwnerView?.FocusSearchInput();
                    break;
            }
        }));

        _sessionSubscription = disposables;
        RebuildFrame(rebuildDisplayMap: true);
    }

    internal void SetOptions(EditorViewOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (_options == options)
            return;

        bool metricsChanged =
            !Equals(_options.FontFamily, options.FontFamily) ||
            Math.Abs(_options.FontSize - options.FontSize) > 0.001 ||
            Math.Abs(_options.LineHeightMultiplier - options.LineHeightMultiplier) > 0.001;

        _options = options;
        CanHorizontallyScroll = _options.WrapMode != EditorWrapMode.Viewport;
        if (metricsChanged)
        {
            _layoutEngine.UpdateMetrics(_options, _palette);
            _rowCache.Clear();
            _wrapCache.Clear();
            _maxObservedRowWidth = 120.0;
        }

        RebuildFrame(rebuildDisplayMap: true);
    }

    internal void RefreshThemePalette()
    {
        ThemeVariant variant = ActualThemeVariant;
        EditorPalette resolved = EditorPalette.Resolve(this, variant);
        if (_palette == resolved)
            return;

        _palette = resolved;
        _layoutEngine.UpdateMetrics(_options, _palette);
        _rowCache.Clear();
        RebuildFrame(rebuildDisplayMap: false);
    }

    internal void SetHoveredCodeLens(CodeLens? lens)
    {
        if (_hoveredCodeLens == lens)
            return;
        _hoveredCodeLens = lens;
        InvalidateVisual();
    }

    public EditorHitResult HitTest(Point viewportPoint)
    {
        if (_currentFrame is not { } frame)
            return EditorHitResult.Empty;

        for (int i = 0; i < _codeLensHitBounds.Count; i++)
        {
            CodeLensHitBounds b = _codeLensHitBounds[i];
            if (b.Bounds.Contains(viewportPoint))
                return new CodeLensHit(b.Lens);
        }

        double docY = viewportPoint.Y + frame.ScrollOffset.Y;
        int rowIdx = frame.Map.FindRowAtY(docY);
        if (!frame.TryGetVisibleRow(rowIdx, out FormattedVisualRow visualRow))
        {
            if (TryProjectPointToText(viewportPoint, out TextHit fallbackHit))
                return fallbackHit;
            return EditorHitResult.Empty;
        }

        DisplayRowDescriptor desc = visualRow.Descriptor;
        double rowTop = desc.TextTopY - frame.ScrollOffset.Y;
        bool insideTextBand = viewportPoint.Y >= rowTop && viewportPoint.Y <= rowTop + frame.LineHeight;
        double rowOriginX = EditorRenderer.TextHorizontalPadding - frame.ScrollOffset.X + desc.HangingIndentPixels(frame.CharAdvanceWidth);
        double localX = viewportPoint.X - rowOriginX;

        if (insideTextBand && !visualRow.Pills.IsEmpty && localX >= 0)
        {
            foreach (InlinePillInfo pill in visualRow.Pills)
            {
                if (pill.Kind is not (InlinePillKind.FoldBadge or InlinePillKind.Inlay))
                    continue;

                double x1 = visualRow.TextLine.GetDistanceFromCharacterHit(new CharacterHit(pill.TextSourceIndex));
                double x2 = visualRow.TextLine.GetDistanceFromCharacterHit(new CharacterHit(pill.TextSourceIndex + pill.TextSourceLength));
                if (localX >= x1 && localX <= x2)
                {
                    ByteOffset anchorByte = desc.VisibleByteSpan.Start + pill.RelativeAnchorByte;
                    return pill.Kind == InlinePillKind.FoldBadge
                        ? new FoldBadgeHit(desc.DocumentLine, anchorByte)
                        : new InlayHintHit(new InlayHint(anchorByte, pill.RawText, pill.Affinity, pill.Tag));
                }
            }
        }

        ByteOffset hitOffset = visualRow.XToByteOffset(localX, frame.State.Text);
        Affinity affinity = desc.HasWrappedContinuation && hitOffset == desc.VisibleByteSpan.End
            ? Affinity.Backward
            : Affinity.Forward;
        int visualCol = localX <= 0
            ? desc.HangingIndentColumns
            : desc.HangingIndentColumns + Math.Max(0, (int)Math.Round(localX / Math.Max(1.0, frame.CharAdvanceWidth)));

        return new TextHit(hitOffset, affinity, rowIdx, visualCol);
    }

    internal bool TryProjectPointToText(Point viewportPoint, out TextHit textHit)
    {
        if (_currentFrame is not { } frame || frame.Map.RowCount <= 0)
        {
            textHit = new TextHit(ByteOffset.Zero, Affinity.Forward, 0, 0);
            return false;
        }

        int rowIdx = frame.Map.FindRowAtY(viewportPoint.Y + frame.ScrollOffset.Y);
        DisplayRowDescriptor desc = frame.Map.GetRow(rowIdx);
        double rowOriginX = EditorRenderer.TextHorizontalPadding - frame.ScrollOffset.X + desc.HangingIndentPixels(frame.CharAdvanceWidth);
        double localX = viewportPoint.X - rowOriginX;

        if (frame.TryGetVisibleRow(rowIdx, out FormattedVisualRow visualRow))
        {
            ByteOffset offset = visualRow.XToByteOffset(localX, frame.State.Text);
            Affinity aff = desc.HasWrappedContinuation && offset == desc.VisibleByteSpan.End ? Affinity.Backward : Affinity.Forward;
            int visCol = desc.HangingIndentColumns + Math.Max(0, (int)Math.Round(Math.Max(0, localX) / Math.Max(1.0, frame.CharAdvanceWidth)));
            textHit = new TextHit(offset, aff, rowIdx, visCol);
            return true;
        }

        int approxCol = desc.HangingIndentColumns + Math.Max(0, (int)Math.Round(Math.Max(0, localX) / Math.Max(1.0, frame.CharAdvanceWidth)));
        VisualCaret resolved = frame.Map.ResolveVisualColumnOnRow(desc, approxCol);
        textHit = new TextHit(resolved.Offset, resolved.HeadAffinity, rowIdx, approxCol);
        return true;
    }

    internal FormattedVisualRow FormatArbitraryRow(DisplayRowDescriptor descriptor)
    {
        EditorSessionState state = _session.Current;
        bool hasGhost = state.TryResolveGhostText(out GhostText ghost);
        return GetOrFormatRow(descriptor, state, hasGhost, ghost, bracketDepths: null);
    }

    internal Rect GetPrimaryCaretRect()
    {
        if (_currentFrame is { } frame)
        {
            SelectionRange primary = frame.State.Selections.Primary;
            if (EditorRenderer.TryResolveCaretPosition(
                frame,
                primary.Head,
                primary.HeadAffinity,
                frame.State.Composition.IsActive,
                out Point pt))
            {
                return new Rect(pt.X, pt.Y, 2.0, frame.LineHeight);
            }
        }

        return new Rect(EditorRenderer.TextHorizontalPadding, DisplayMap.TopPadding, 2.0, _layoutEngine.LineHeight);
    }

    internal bool TryGetViewportRectForOffset(ByteOffset offset, out Rect rect, Affinity affinity = Affinity.Forward)
    {
        if (_currentFrame is not { } frame || frame.Map.RowCount <= 0)
        {
            rect = default;
            return false;
        }

        ByteOffset clamped = frame.State.Text.SnapToScalarBoundary(
            new ByteOffset(Math.Clamp(offset.Value, 0, frame.State.Text.ByteLength.Value)),
            Affinity.Backward);
        int rowIdx = frame.Map.GetRowIndexForByteOffset(clamped, affinity);
        DisplayRowDescriptor desc = frame.Map.GetRow(rowIdx);
        double rowOriginX = EditorRenderer.TextHorizontalPadding - frame.ScrollOffset.X + desc.HangingIndentPixels(frame.CharAdvanceWidth);

        double localX;
        if (frame.TryGetVisibleRow(rowIdx, out FormattedVisualRow visibleRow))
        {
            localX = visibleRow.ByteOffsetToX(clamped);
        }
        else
        {
            int col = frame.Map.MeasureVisualColumnOnRow(desc, clamped);
            localX = Math.Max(0, col - desc.HangingIndentColumns) * frame.CharAdvanceWidth;
        }

        rect = new Rect(rowOriginX + localX, desc.TextTopY - frame.ScrollOffset.Y, 2.0, frame.LineHeight);
        return true;
    }

    internal void RevealPrimaryCaret()
    {
        if (_displayMap is null)
            return;

        SelectionRange primary = _session.Current.Selections.Primary;
        RevealOffsetCore(primary.Head, primary.HeadAffinity);
    }

    internal void RevealByteSpan(Interval<ByteOffset> span)
    {
        if (_displayMap is null)
            return;

        RevealOffsetCore(span.Start, Affinity.Forward);
    }

    internal void ScrollToLine(int documentLine, bool centerInViewport = true)
    {
        if (_displayMap is null || _displayMap.RowCount <= 0)
            return;

        DisplayRowDescriptor desc = _displayMap.GetRowForDocumentLine(documentLine);
        double targetY = centerInViewport && _viewport.Height > _layoutEngine.LineHeight * 2.0
            ? desc.TextTopY - ((_viewport.Height - _layoutEngine.LineHeight) * 0.38)
            : desc.TextTopY - DisplayMap.TopPadding;

        Offset = new Vector(_offset.X, Math.Max(0.0, targetY));
    }

    private void RevealOffsetCore(ByteOffset offset, Affinity affinity)
    {
        if (_displayMap is null || _viewport.Width <= 0 || _viewport.Height <= 0)
            return;

        int rowIdx = _displayMap.GetRowIndexForByteOffset(offset, affinity);
        DisplayRowDescriptor desc = _displayMap.GetRow(rowIdx);
        double nextY = _offset.Y;
        double nextX = _offset.X;

        double rowTop = desc.TextTopY;
        double rowBottom = desc.TextTopY + _layoutEngine.LineHeight;
        double vMargin = Math.Min(_layoutEngine.LineHeight * 1.5, _viewport.Height * 0.2);

        if (rowTop < nextY + vMargin)
            nextY = Math.Max(0.0, rowTop - vMargin);
        else if (rowBottom > nextY + _viewport.Height - vMargin)
            nextY = Math.Max(0.0, rowBottom - _viewport.Height + vMargin);

        if (_options.WrapMode == EditorWrapMode.Off)
        {
            FormattedVisualRow row = _currentFrame is not null && _currentFrame.TryGetVisibleRow(rowIdx, out FormattedVisualRow cached)
                ? cached
                : FormatArbitraryRow(desc);

            double caretDocX = EditorRenderer.TextHorizontalPadding + desc.HangingIndentPixels(_layoutEngine.CharAdvanceWidth) + row.ByteOffsetToX(offset);
            double hMargin = Math.Min(48.0, _viewport.Width * 0.2);

            if (caretDocX < nextX + EditorRenderer.TextHorizontalPadding)
                nextX = Math.Max(0.0, caretDocX - hMargin);
            else if (caretDocX > nextX + _viewport.Width - hMargin)
                nextX = Math.Max(0.0, caretDocX - _viewport.Width + hMargin);
        }
        else
        {
            nextX = 0.0;
        }

        Offset = new Vector(nextX, nextY);
    }

    public override void Render(DrawingContext context)
    {
        if (_currentFrame is null)
            RebuildFrame(rebuildDisplayMap: true);

        if (_currentFrame is { } frame)
        {
            _renderer.Render(
                context,
                frame,
                IsFocused,
                _caretBlinkVisible,
                _hoveredCodeLens,
                _codeLensHitBounds);
        }
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        double w = double.IsInfinity(availableSize.Width) ? _extent.Width : availableSize.Width;
        double h = double.IsInfinity(availableSize.Height) ? _extent.Height : availableSize.Height;

        if (_displayMap is not null && !_displayMap.ControlBlocks.IsEmpty)
        {
            double blockAvailW = Math.Max(64.0, w - (EditorRenderer.TextHorizontalPadding * 2.0));
            foreach (var kv in _activeBlockControls)
                kv.Value.Measure(new Size(blockAvailW, double.PositiveInfinity));
        }

        return new Size(w, h);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        bool sizeChanged = !_viewport.Equals(finalSize);
        _viewport = finalSize;

        if (sizeChanged || _currentFrame is null)
            RebuildFrame(rebuildDisplayMap: sizeChanged && (_options.WrapMode == EditorWrapMode.Viewport || _options.ScrollBeyondLastLine));

        ArrangeVisibleControlBlocks(finalSize);
        return finalSize;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        ActualThemeVariantChanged += OnActualThemeVariantChanged;
        RefreshThemePalette();
        if (IsFocused)
            _caretBlinkTimer.Start();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        ActualThemeVariantChanged -= OnActualThemeVariantChanged;
        _caretBlinkTimer.Stop();
        _hoverTimer.Stop();
        _pointerController.CancelDrag();
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnGotFocus(FocusChangedEventArgs e)
    {
        base.OnGotFocus(e);
        ResetCaretBlink();
        _caretBlinkTimer.Start();
        InvalidateVisual();
    }

    protected override void OnLostFocus(FocusChangedEventArgs e)
    {
        base.OnLostFocus(e);
        _caretBlinkTimer.Stop();
        _caretBlinkVisible = false;
        _session.BreakUndoCoalescing();
        OwnerView?.Inputs.NotifyFocusLost();
        InvalidateVisual();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (_textInputController.OnKeyDown(e))
        {
            ResetCaretBlink();
            return;
        }

        base.OnKeyDown(e);
    }

    protected override void OnTextInput(TextInputEventArgs e)
    {
        if (_textInputController.OnTextInput(e))
        {
            ResetCaretBlink();
            return;
        }

        base.OnTextInput(e);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        _hoverTimer.Stop();
        _pointerController.OnPointerPressed(e);
        if (!e.Handled)
            base.OnPointerPressed(e);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        _lastHoverPoint = e.GetPosition(this);
        _hasHoverCandidate = true;
        _hoverTimer.Stop();
        _hoverTimer.Start();

        _pointerController.OnPointerMoved(e);
        if (!e.Handled)
            base.OnPointerMoved(e);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        _pointerController.OnPointerReleased(e);
        if (!e.Handled)
            base.OnPointerReleased(e);
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        _hasHoverCandidate = false;
        _hoverTimer.Stop();
        SetHoveredCodeLens(null);
    }

    private void RebuildFrame(bool rebuildDisplayMap)
    {
        EditorSessionState state = _session.Current;
        int wrapCols = ComputeWrapColumns();

        if (rebuildDisplayMap || _displayMap is null || _displayMap.WrapColumns != wrapCols)
        {
            _displayMap = DisplayMap.Build(new DisplayMapRequest(
                State: state,
                LineHeight: _layoutEngine.LineHeight,
                WrapColumns: wrapCols,
                ShowCodeLens: _options.ShowCodeLens,
                ScrollBeyondLastLine: _options.ScrollBeyondLastLine,
                ViewportHeight: _viewport.Height,
                MeasuredBlockHeights: _measuredBlockHeights.Count > 0 ? _measuredBlockHeights : null,
                WrapCache: _wrapCache));

            SyncVirtualBlockControls(_displayMap);
        }

        DisplayMap map = _displayMap;
        double effectiveViewportH = _viewport.Height > 0 ? _viewport.Height : 600.0;
        double effectiveViewportW = _viewport.Width > 0 ? _viewport.Width : 800.0;

        int firstRow = map.FindRowAtY(_offset.Y);
        int lastRow = map.FindRowAtY(_offset.Y + effectiveViewportH + _layoutEngine.LineHeight);
        firstRow = Math.Clamp(firstRow, 0, Math.Max(0, map.RowCount - 1));
        lastRow = Math.Clamp(lastRow, firstRow, Math.Max(0, map.RowCount - 1));

        bool hasGhost = state.TryResolveGhostText(out GhostText resolvedGhost);
        Dictionary<int, int>? bracketDepths = null;
        if (_options.ColorizeBracketPairs && map.RowCount > 0)
        {
            Interval<ByteOffset> win = new(
                map.GetRow(firstRow).VisibleByteSpan.Start,
                map.GetRow(lastRow).VisibleByteSpan.End);
            bracketDepths = BracketAnalyzer.ComputeVisibleBracketDepths(state.Text, win, state.Document.StyleLayers);
        }

        int visibleCount = map.RowCount > 0 ? (lastRow - firstRow + 1) : 0;
        var visibleRows = ImmutableArray.CreateBuilder<FormattedVisualRow>(visibleCount);
        double maxRowW = _maxObservedRowWidth;

        for (int r = firstRow; r <= lastRow && r < map.RowCount; r++)
        {
            DisplayRowDescriptor desc = map.GetRow(r);
            FormattedVisualRow formatted = GetOrFormatRow(desc, state, hasGhost, resolvedGhost, bracketDepths);
            double totalRowWidth = EditorRenderer.TextHorizontalPadding * 2.0 +
                                   desc.HangingIndentPixels(_layoutEngine.CharAdvanceWidth) +
                                   formatted.Width +
                                   (_layoutEngine.CharAdvanceWidth * 2.0);
            if (totalRowWidth > maxRowW)
                maxRowW = totalRowWidth;

            visibleRows.Add(formatted);
        }

        _maxObservedRowWidth = _options.WrapMode == EditorWrapMode.Viewport ? effectiveViewportW : maxRowW;
        Size nextExtent = new(
            _options.WrapMode == EditorWrapMode.Viewport
                ? Math.Max(0.0, _viewport.Width)
                : Math.Max(_viewport.Width, Math.Ceiling(_maxObservedRowWidth)),
            Math.Max(_viewport.Height, Math.Ceiling(map.TotalHeight)));

        bool extentChanged = !_extent.Equals(nextExtent);
        _extent = nextExtent;
        Vector clampedOffset = ClampScrollOffset(_offset, _extent, _viewport);
        bool offsetClamped = !_offset.Equals(clampedOffset);
        _offset = clampedOffset;

        _currentFrame = new ViewportFrame(
            State: state,
            Peers: _session.Document.Peers.CurrentValue,
            Options: _options,
            Palette: _palette,
            Map: map,
            LineHeight: _layoutEngine.LineHeight,
            CharAdvanceWidth: _layoutEngine.CharAdvanceWidth,
            Typeface: _layoutEngine.Typeface,
            FontSize: _layoutEngine.FontSize,
            ViewportSize: _viewport,
            ScrollExtent: _extent,
            ScrollOffset: _offset,
            FirstVisibleRowIndex: firstRow,
            VisibleRows: visibleRows.MoveToImmutable());

        if (extentChanged || offsetClamped)
            RaiseScrollInvalidated();

        ArrangeVisibleControlBlocks(_viewport);
        InvalidateVisual();
        FrameChanged?.Invoke();
    }

    private FormattedVisualRow GetOrFormatRow(
        DisplayRowDescriptor desc,
        EditorSessionState state,
        bool hasGhost,
        GhostText resolvedGhost,
        IReadOnlyDictionary<int, int>? bracketDepths)
    {
        bool rowHasGhost = hasGhost &&
                           resolvedGhost.Offset >= desc.VisibleByteSpan.Start &&
                           resolvedGhost.Offset <= desc.VisibleByteSpan.End &&
                           state.Text.ToPosition(resolvedGhost.Offset).Line == desc.DocumentLine;

        ShapedRowCacheKey key = _layoutEngine.BuildRowCacheKey(
            desc,
            state,
            rowHasGhost,
            resolvedGhost,
            _options.ShowWhitespace,
            bracketDepths);

        long tick = ++_cacheTick;
        if (_rowCache.TryGetValue(key, out CachedRowEntry entry))
        {
            _rowCache[key] = new CachedRowEntry(entry.Row, tick);
            return entry.Row.WithDescriptor(desc);
        }

        if (_rowCache.Count >= MaxRowCacheEntries)
            EvictOldestHalfFromRowCache();

        FormattedVisualRow formatted = _layoutEngine.FormatRow(
            desc,
            state,
            rowHasGhost,
            resolvedGhost,
            _palette,
            _options.ShowWhitespace,
            bracketDepths);
        _rowCache[key] = new CachedRowEntry(formatted, tick);
        return formatted;
    }

    private void EvictOldestHalfFromRowCache()
    {
        var items = _rowCache.ToArray();
        Array.Sort(items, static (a, b) => a.Value.LastUsedTick.CompareTo(b.Value.LastUsedTick));
        int removeCount = items.Length / 2;
        for (int i = 0; i < removeCount; i++)
            _rowCache.Remove(items[i].Key);
    }

    private int ComputeWrapColumns()
    {
        if (_options.WrapMode == EditorWrapMode.Off)
            return 0;

        double charW = Math.Max(1.0, _layoutEngine.CharAdvanceWidth);
        int viewportCols = _viewport.Width > EditorRenderer.TextHorizontalPadding * 2.0
            ? Math.Max(12, (int)Math.Floor((_viewport.Width - (EditorRenderer.TextHorizontalPadding * 2.0)) / charW) - 1)
            : Math.Max(12, _options.WrapColumn);

        return _options.WrapMode == EditorWrapMode.Bounded
            ? Math.Min(Math.Max(12, _options.WrapColumn), viewportCols)
            : viewportCols;
    }

    private void SyncVirtualBlockControls(DisplayMap map)
    {
        if (map.ControlBlocks.IsEmpty)
        {
            ClearBlockControls();
            return;
        }

        var activeIds = new HashSet<string>(map.ControlBlocks.Length, StringComparer.Ordinal);
        bool measuredChanged = false;
        double availW = Math.Max(120.0, (_viewport.Width > 0 ? _viewport.Width : 640.0) - (EditorRenderer.TextHorizontalPadding * 2.0));

        foreach (ControlBlockInterLine block in map.ControlBlocks)
        {
            string id = block.Zone.Id;
            activeIds.Add(id);

            if (!_activeBlockControls.TryGetValue(id, out Control? control))
            {
                control = MaterializeBlockControl(block.Zone.Payload);
                _activeBlockControls[id] = control;
                LogicalChildren.Add(control);
                VisualChildren.Add(control);
            }

            if (block.Zone.HeightMode.Value is AutoBlockHeight)
            {
                control.Measure(new Size(availW, double.PositiveInfinity));
                double desiredH = Math.Ceiling(control.DesiredSize.Height);
                if (desiredH > 0 &&
                    (!_measuredBlockHeights.TryGetValue(id, out double prevH) || Math.Abs(prevH - desiredH) >= 0.5))
                {
                    _measuredBlockHeights[id] = desiredH;
                    measuredChanged = true;
                }
            }
        }

        if (_activeBlockControls.Count > activeIds.Count)
        {
            string[] stale = [.. _activeBlockControls.Keys.Where(k => !activeIds.Contains(k))];
            foreach (string id in stale)
            {
                if (_activeBlockControls.Remove(id, out Control? removed))
                {
                    VisualChildren.Remove(removed);
                    LogicalChildren.Remove(removed);
                }
                _measuredBlockHeights.Remove(id);
            }
        }

        if (measuredChanged)
        {
            _displayMap = DisplayMap.Build(new DisplayMapRequest(
                State: _session.Current,
                LineHeight: _layoutEngine.LineHeight,
                WrapColumns: map.WrapColumns,
                ShowCodeLens: _options.ShowCodeLens,
                ScrollBeyondLastLine: _options.ScrollBeyondLastLine,
                ViewportHeight: _viewport.Height,
                MeasuredBlockHeights: _measuredBlockHeights,
                WrapCache: _wrapCache));
        }
    }

    private void ArrangeVisibleControlBlocks(Size viewportSize)
    {
        if (_activeBlockControls.Count == 0 || _displayMap is null)
            return;

        double scrollY = _offset.Y;
        double width = Math.Max(64.0, viewportSize.Width - (EditorRenderer.TextHorizontalPadding * 2.0));

        foreach (ControlBlockInterLine block in _displayMap.ControlBlocks)
        {
            if (!_activeBlockControls.TryGetValue(block.Zone.Id, out Control? ctrl))
                continue;

            double top = block.TopY - scrollY;
            bool visible = top + block.EffectiveHeight >= -32.0 && top <= viewportSize.Height + 32.0;
            ctrl.IsVisible = visible;
            if (visible)
                ctrl.Arrange(new Rect(EditorRenderer.TextHorizontalPadding, top, width, block.EffectiveHeight));
        }
    }

    private void ClearBlockControls()
    {
        if (_activeBlockControls.Count == 0)
            return;

        foreach (Control ctrl in _activeBlockControls.Values)
        {
            VisualChildren.Remove(ctrl);
            LogicalChildren.Remove(ctrl);
        }
        _activeBlockControls.Clear();
        _measuredBlockHeights.Clear();
    }

    private Control MaterializeBlockControl(object payload)
    {
        if (payload is Control directControl)
            return directControl;
        if (payload is Func<Control> factory)
            return factory();

        if (OwnerView?.BlockTemplate is { } template && template.Match(payload))
        {
            if (template.Build(payload) is { } built)
            {
                built.DataContext = payload;
                return built;
            }
        }

        return new ContentControl { Content = payload };
    }

    private void ResetCaretBlink()
    {
        _caretBlinkVisible = true;
        if (IsFocused)
        {
            _caretBlinkTimer.Stop();
            _caretBlinkTimer.Start();
        }
    }

    private void RaiseScrollInvalidated() =>
        _scrollInvalidated?.Invoke(this, EventArgs.Empty);

    private void OnActualThemeVariantChanged(object? sender, EventArgs e) =>
        RefreshThemePalette();

    private static Vector ClampScrollOffset(Vector desired, Size extent, Size viewport)
    {
        double maxX = Math.Max(0.0, extent.Width - viewport.Width);
        double maxY = Math.Max(0.0, extent.Height - viewport.Height);
        return new Vector(
            Math.Clamp(desired.X, 0.0, maxX),
            Math.Clamp(desired.Y, 0.0, maxY));
    }
}
