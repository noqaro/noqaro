using System.Collections.Immutable;
using System.Windows.Input;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Noqaro.Controls.Markdown.Layout;
using Noqaro.Controls.Markdown.Rendering;
using Noqaro.Controls.Markdown.State;

namespace Noqaro.Controls.Markdown;

public sealed class MarkdownLinkEventArgs(string url, string? title, MdLinkKind kind) : EventArgs
{
    public string Url { get; } = url;
    public string? Title { get; } = title;
    public MdLinkKind Kind { get; } = kind;
    public bool Handled { get; set; }
}

public sealed class MarkdownImageEventArgs : EventArgs
{
    private readonly AnimatedBitmap? _animated;

    internal MarkdownImageEventArgs(string url, string? alt, string? caption, Bitmap bitmap, AnimatedBitmap? animated)
    {
        Url = url;
        Alt = alt;
        Caption = caption;
        Bitmap = bitmap;
        _animated = animated;
    }

    public string Url { get; }
    public string? Alt { get; }
    public string? Caption { get; }
    public Bitmap Bitmap { get; }
    public bool Handled { get; set; }

    public MarkdownImageViewport CreateViewport() => new(Bitmap, _animated);
}

public class MarkdownDocumentView : Control
{
    private const double EstimatedBlockHeight = 46.0;
    private const double ViewportBuffer = 320.0;

    public static readonly StyledProperty<MdDocument?> DocumentProperty =
        AvaloniaProperty.Register<MarkdownDocumentView, MdDocument?>(nameof(Document));

    public static readonly StyledProperty<MarkdownPalette?> PaletteProperty =
        AvaloniaProperty.Register<MarkdownDocumentView, MarkdownPalette?>(nameof(Palette));

    public static readonly StyledProperty<FontFamily?> BodyFontFamilyProperty =
        AvaloniaProperty.Register<MarkdownDocumentView, FontFamily?>(nameof(BodyFontFamily));

    public static readonly StyledProperty<FontFamily?> MonoFontFamilyProperty =
        AvaloniaProperty.Register<MarkdownDocumentView, FontFamily?>(nameof(MonoFontFamily));

    public static readonly StyledProperty<MarkdownLabels?> LabelsProperty =
        AvaloniaProperty.Register<MarkdownDocumentView, MarkdownLabels?>(nameof(Labels));

    public static readonly StyledProperty<double> MaxContentWidthProperty =
        AvaloniaProperty.Register<MarkdownDocumentView, double>(nameof(MaxContentWidth), double.PositiveInfinity);

    public static readonly StyledProperty<bool> CenterContentProperty =
        AvaloniaProperty.Register<MarkdownDocumentView, bool>(nameof(CenterContent), false);

    public static readonly StyledProperty<ICommand?> LinkCommandProperty =
        AvaloniaProperty.Register<MarkdownDocumentView, ICommand?>(nameof(LinkCommand));

    public static readonly StyledProperty<IMarkdownSyntaxHighlighter?> SyntaxHighlighterProperty =
        AvaloniaProperty.Register<MarkdownDocumentView, IMarkdownSyntaxHighlighter?>(nameof(SyntaxHighlighter));

    public static readonly StyledProperty<IMarkdownResourceResolver?> ResourceResolverProperty =
        AvaloniaProperty.Register<MarkdownDocumentView, IMarkdownResourceResolver?>(nameof(ResourceResolver));

    public static readonly StyledProperty<IMarkdownIconProvider?> IconProviderProperty =
        AvaloniaProperty.Register<MarkdownDocumentView, IMarkdownIconProvider?>(nameof(IconProvider));

    public static readonly StyledProperty<string?> FindQueryProperty =
        AvaloniaProperty.Register<MarkdownDocumentView, string?>(nameof(FindQuery));

    public static readonly DirectProperty<MarkdownDocumentView, string?> ActiveAnchorIdProperty =
        AvaloniaProperty.RegisterDirect<MarkdownDocumentView, string?>(nameof(ActiveAnchorId), o => o.ActiveAnchorId);

    public static readonly DirectProperty<MarkdownDocumentView, int> FindMatchCountProperty =
        AvaloniaProperty.RegisterDirect<MarkdownDocumentView, int>(nameof(FindMatchCount), o => o.FindMatchCount);

    public static readonly DirectProperty<MarkdownDocumentView, int> ActiveFindMatchIndexProperty =
        AvaloniaProperty.RegisterDirect<MarkdownDocumentView, int>(nameof(ActiveFindMatchIndex), o => o.ActiveFindMatchIndex);

    private readonly MarkdownSession _session = new();
    private readonly MarkdownLayoutEngine _layoutEngine = new();
    private readonly FenwickHeightTree _heights = new();
    private readonly MarkdownImageCache _imageCache = new();
    private readonly Dictionary<int, BlockVisualLayout> _blockCache = [];
    private readonly Stopwatch _animationClock = Stopwatch.StartNew();

    private MdDocument _activeDoc = MdDocument.Empty;
    private string? _activeAnchorId;
    private double _lastMeasureWidth = -1;
    private int _themeVersion = 1;
    private MarkdownPalette? _resolvedPalette;
    private ScrollViewer? _scrollViewer;
    private bool _isSelecting;
    private (int BlockId, double StartPointerX, double StartScrollX, double TrackRange, double MaxScroll)? _draggingHScroll;
    private int _findMatchCount;
    private int _activeFindIndex = -1;
    private string? _lastTooltip;
    private DispatcherTimer? _copyResetTimer;
    private DispatcherTimer? _animationTimer;
    private MarkdownImageLightbox? _activeLightbox;
    private CancellationTokenSource? _attachmentCts;
    private IDisposable? _cultureSubscription;

    static MarkdownDocumentView()
    {
        FocusableProperty.OverrideDefaultValue<MarkdownDocumentView>(true);
        DocumentProperty.Changed.AddClassHandler<MarkdownDocumentView>((v, _) => v.ApplyDocument(v.Document));
        PaletteProperty.Changed.AddClassHandler<MarkdownDocumentView>((v, _) => v.OnPaletteInvalidated());
        BodyFontFamilyProperty.Changed.AddClassHandler<MarkdownDocumentView>((v, _) => v.OnPaletteInvalidated());
        MonoFontFamilyProperty.Changed.AddClassHandler<MarkdownDocumentView>((v, _) => v.OnPaletteInvalidated());
        LabelsProperty.Changed.AddClassHandler<MarkdownDocumentView>((v, _) => v.OnPaletteInvalidated());
        MaxContentWidthProperty.Changed.AddClassHandler<MarkdownDocumentView>((v, _) =>
        {
            v.InvalidateMeasure();
            v.InvalidateVisual();
        });
        CenterContentProperty.Changed.AddClassHandler<MarkdownDocumentView>((v, _) => v.InvalidateVisual());
        SyntaxHighlighterProperty.Changed.AddClassHandler<MarkdownDocumentView>((v, _) => v.OnPaletteInvalidated());
        ResourceResolverProperty.Changed.AddClassHandler<MarkdownDocumentView>((v, _) => v.OnPaletteInvalidated());
        IconProviderProperty.Changed.AddClassHandler<MarkdownDocumentView>((v, _) => v.OnPaletteInvalidated());
        FindQueryProperty.Changed.AddClassHandler<MarkdownDocumentView>((v, _) => v.UpdateFindMatches());
    }

    public event EventHandler<MarkdownLinkEventArgs>? LinkActivated;
    public event EventHandler<MarkdownImageEventArgs>? ImageActivated;

    public MdDocument? Document
    {
        get => GetValue(DocumentProperty);
        set => SetValue(DocumentProperty, value);
    }

    public MarkdownPalette? Palette
    {
        get => GetValue(PaletteProperty);
        set => SetValue(PaletteProperty, value);
    }

    public FontFamily? BodyFontFamily
    {
        get => GetValue(BodyFontFamilyProperty);
        set => SetValue(BodyFontFamilyProperty, value);
    }

    public FontFamily? MonoFontFamily
    {
        get => GetValue(MonoFontFamilyProperty);
        set => SetValue(MonoFontFamilyProperty, value);
    }

    public MarkdownLabels? Labels
    {
        get => GetValue(LabelsProperty);
        set => SetValue(LabelsProperty, value);
    }

    public double MaxContentWidth
    {
        get => GetValue(MaxContentWidthProperty);
        set => SetValue(MaxContentWidthProperty, value);
    }

    public bool CenterContent
    {
        get => GetValue(CenterContentProperty);
        set => SetValue(CenterContentProperty, value);
    }

    public ICommand? LinkCommand
    {
        get => GetValue(LinkCommandProperty);
        set => SetValue(LinkCommandProperty, value);
    }

    public IMarkdownSyntaxHighlighter? SyntaxHighlighter
    {
        get => GetValue(SyntaxHighlighterProperty);
        set => SetValue(SyntaxHighlighterProperty, value);
    }

    public IMarkdownResourceResolver? ResourceResolver
    {
        get => GetValue(ResourceResolverProperty);
        set => SetValue(ResourceResolverProperty, value);
    }

    public IMarkdownIconProvider? IconProvider
    {
        get => GetValue(IconProviderProperty);
        set => SetValue(IconProviderProperty, value);
    }

    public string? FindQuery
    {
        get => GetValue(FindQueryProperty);
        set => SetValue(FindQueryProperty, value);
    }

    public string? ActiveAnchorId
    {
        get => _activeAnchorId;
        private set => SetAndRaise(ActiveAnchorIdProperty, ref _activeAnchorId, value);
    }

    public int FindMatchCount
    {
        get => _findMatchCount;
        private set => SetAndRaise(FindMatchCountProperty, ref _findMatchCount, value);
    }

    public int ActiveFindMatchIndex
    {
        get => _activeFindIndex;
        private set => SetAndRaise(ActiveFindMatchIndexProperty, ref _activeFindIndex, value);
    }

    public void ScrollToAnchor(string anchorId)
    {
        if (string.IsNullOrWhiteSpace(anchorId))
            return;

        string normalized = anchorId.TrimStart('#');
        if (_activeDoc.AnchorToBlockIndex.TryGetValue(normalized, out int blockIdx))
            ScrollToBlockIndex(blockIdx);
    }

    public void ScrollToFootnote(int index)
    {
        if (index <= 0)
            return;

        for (int i = _activeDoc.Blocks.Length - 1; i >= 0; i--)
        {
            if (_activeDoc.Blocks[i] is MdFootnoteSectionBlock)
            {
                double width = ResolveContentWidth();
                if (width > 1)
                    MeasureRange(0, i, width);

                var layout = GetMeasuredLayout(i);
                double subOffset = layout is not null && layout.SubAnchorOffsets.TryGetValue($"fn:{index}", out double yOff)
                    ? yOff
                    : 0;
                ScrollToBlockIndex(i, subOffset);
                return;
            }
        }
    }

    public void ScrollToSourceLine(int zeroBasedLine)
    {
        if (_activeDoc.Blocks.IsEmpty)
            return;

        int targetIdx = 0;
        for (int i = 0; i < _activeDoc.Blocks.Length; i++)
        {
            if (_activeDoc.Blocks[i].SourceStartLine <= zeroBasedLine)
                targetIdx = i;
            else
                break;
        }

        ScrollToBlockIndex(targetIdx);
    }

    public int GetTopVisibleSourceLine()
    {
        if (_activeDoc.Blocks.IsEmpty)
            return 0;

        var (startIdx, _) = GetVisibleBlockRange();
        return (uint)startIdx < (uint)_activeDoc.Blocks.Length
            ? _activeDoc.Blocks[startIdx].SourceStartLine
            : 0;
    }

    public void FindNext()
    {
        if (DispatchAndApply(new StepFindIntent(1)) != MarkdownInvalidationKind.None)
        {
            ActiveFindMatchIndex = _session.State.ActiveFindIndex;
            if (_activeFindIndex >= 0)
                ScrollToBlockIndex(_session.State.FindMatches[_activeFindIndex].BlockIndex);
        }
    }

    public void FindPrevious()
    {
        if (DispatchAndApply(new StepFindIntent(-1)) != MarkdownInvalidationKind.None)
        {
            ActiveFindMatchIndex = _session.State.ActiveFindIndex;
            if (_activeFindIndex >= 0)
                ScrollToBlockIndex(_session.State.FindMatches[_activeFindIndex].BlockIndex);
        }
    }

    public string GetSelectedText() =>
        _session.State.Selection is { IsEmpty: false } sel
            ? MarkdownSelectionHelper.ExtractText(sel, GetMeasuredLayout, _activeDoc.Blocks.Length)
            : string.Empty;

    public void SelectAll()
    {
        if (_activeDoc.Blocks.IsEmpty)
            return;

        int lastBlock = _activeDoc.Blocks.Length - 1;
        var lastLayout = GetOrMeasureBlock(lastBlock, ResolveContentWidth());
        int lastRegion = Math.Max(0, lastLayout.TextRegions.Count - 1);
        int lastChar = lastLayout.TextRegions.Count > 0 ? lastLayout.TextRegions[lastRegion].PlainText.Length : 0;

        DispatchAndApply(new SetSelectionIntent(new DocumentSelection(
            new DocumentTextPosition(0, 0, 0),
            new DocumentTextPosition(lastBlock, lastRegion, lastChar))));
    }

    public void ClearSelection() => DispatchAndApply(new SetSelectionIntent(null));

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _attachmentCts?.Cancel();
        _attachmentCts?.Dispose();
        _attachmentCts = new CancellationTokenSource();
        ActualThemeVariantChanged += OnActualThemeChanged;
        _cultureSubscription?.Dispose();
        _cultureSubscription = MarkdownLocalization.Subscribe(_ =>
            Dispatcher.UIThread.Post(() =>
            {
                if (Labels is null)
                    OnPaletteInvalidated();
            }));
        AttachScrollViewer();

        if (Palette is null && _resolvedPalette is { } cached && cached.IsDark != (ActualThemeVariant == ThemeVariant.Dark))
        {
            OnPaletteInvalidated();
            return;
        }

        InvalidateMeasure();
        InvalidateVisual();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        ActualThemeVariantChanged -= OnActualThemeChanged;
        _cultureSubscription?.Dispose();
        _cultureSubscription = null;
        DetachScrollViewer();
        _copyResetTimer?.Stop();
        _copyResetTimer = null;
        _animationTimer?.Stop();
        _animationTimer = null;
        CloseLightbox();
        _attachmentCts?.Cancel();
        _attachmentCts?.Dispose();
        _attachmentCts = null;
        ClearBlockCache();
        _imageCache.Clear();
        base.OnDetachedFromVisualTree(e);
    }

    private MarkdownInvalidationKind DispatchAndApply(MarkdownIntent intent)
    {
        var inv = _session.Dispatch(intent);
        switch (inv.Kind)
        {
            case MarkdownInvalidationKind.VisualOnly:
                InvalidateVisual();
                break;
            case MarkdownInvalidationKind.RelayoutBlock:
                InvalidateBlock(inv.BlockId);
                break;
            case MarkdownInvalidationKind.RelayoutAll:
                ClearBlockCache();
                InvalidateMeasure();
                InvalidateVisual();
                break;
        }
        return inv.Kind;
    }

    private void OnActualThemeChanged(object? sender, EventArgs e) => OnPaletteInvalidated();

    private void OnPaletteInvalidated()
    {
        _resolvedPalette = null;
        _themeVersion++;
        ClearBlockCache();
        InvalidateMeasure();
        InvalidateVisual();
    }

    private void AttachScrollViewer()
    {
        DetachScrollViewer();
        _scrollViewer = this.FindAncestorOfType<ScrollViewer>();
        if (_scrollViewer is not null)
            _scrollViewer.ScrollChanged += OnScrollViewerChanged;
    }

    private void DetachScrollViewer()
    {
        if (_scrollViewer is not null)
        {
            _scrollViewer.ScrollChanged -= OnScrollViewerChanged;
            _scrollViewer = null;
        }
    }

    private void OnScrollViewerChanged(object? sender, ScrollChangedEventArgs e)
    {
        UpdateActiveAnchor();
        InvalidateVisual();
    }

    private void UpdateActiveAnchor()
    {
        if (_activeDoc.Outline.IsEmpty)
        {
            ActiveAnchorId = null;
            return;
        }

        var (startIdx, _) = GetVisibleBlockRange();
        var active = _activeDoc.Outline[0].AnchorId;
        foreach (var item in _activeDoc.Outline)
        {
            if (item.BlockIndex <= startIdx)
                active = item.AnchorId;
            else
                break;
        }
        ActiveAnchorId = active;
    }

    private void ApplyDocument(MdDocument? next)
    {
        CloseLightbox();
        _activeDoc = next ?? MdDocument.Empty;
        _session.Dispatch(new SetDocumentIntent(_activeDoc));

        var activeIds = new HashSet<int>(_activeDoc.Blocks.Length);
        foreach (var b in _activeDoc.Blocks)
            activeIds.Add(b.BlockId);

        var staleIds = new List<int>();
        foreach (var id in _blockCache.Keys)
        {
            if (!activeIds.Contains(id))
                staleIds.Add(id);
        }
        foreach (var id in staleIds)
        {
            _blockCache[id].Dispose();
            _blockCache.Remove(id);
        }

        double spacing = ResolvePalette().BlockSpacing;
        _heights.Reset(_activeDoc.Blocks.Length, EstimatedBlockHeight + spacing);
        for (int i = 0; i < _activeDoc.Blocks.Length; i++)
        {
            if (_blockCache.TryGetValue(_activeDoc.Blocks[i].BlockId, out var cached) &&
                cached.Block.Equals(_activeDoc.Blocks[i]))
            {
                _heights.SetHeight(i, cached.Height + (i < _activeDoc.Blocks.Length - 1 && cached.Height > 0 ? spacing : 0));
            }
        }

        if (!string.IsNullOrEmpty(FindQuery))
            UpdateFindMatches();

        UpdateActiveAnchor();
        InvalidateMeasure();
        InvalidateVisual();
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        double rawWidth = double.IsInfinity(availableSize.Width) || availableSize.Width <= 0
            ? (_lastMeasureWidth > 0 ? _lastMeasureWidth : 640)
            : availableSize.Width;

        double contentWidth = Math.Min(rawWidth, MaxContentWidth);
        if (Math.Abs(contentWidth - _lastMeasureWidth) > 0.5)
        {
            _lastMeasureWidth = contentWidth;
            ClearBlockCache();
            _heights.Reset(_activeDoc.Blocks.Length, EstimatedBlockHeight + ResolvePalette().BlockSpacing);
        }

        if (_activeDoc.Blocks.IsEmpty)
            return new Size(contentWidth, 0);

        var (startIdx, endIdx) = GetVisibleBlockRange();
        MeasureRange(startIdx, endIdx, contentWidth);

        if (_activeDoc.Blocks.Length <= 80)
            MeasureRange(0, _activeDoc.Blocks.Length - 1, contentWidth);

        return new Size(contentWidth, Math.Max(0, _heights.TotalHeight));
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        if (_activeDoc.Blocks.IsEmpty)
            return;

        double width = ResolveContentWidth();
        if (width <= 1)
            return;

        var palette = ResolvePalette();
        var state = _session.State;
        var (startIdx, endIdx) = GetVisibleBlockRange();
        bool heightChanged = MeasureRange(startIdx, endIdx, width);

        double offsetX = GetContentOffsetX();
        using var _ = offsetX > 0.5 ? context.PushTransform(Matrix.CreateTranslation(offsetX, 0)) : default;

        long animationElapsedMs = _animationClock.ElapsedMilliseconds;
        int nextAnimationDelayMs = int.MaxValue;

        for (int i = startIdx; i <= endIdx && i < _activeDoc.Blocks.Length; i++)
        {
            var layout = GetOrMeasureBlock(i, width);
            double blockY = _heights.GetOffset(i);
            double scrollX = state.GetHorizontalOffset(layout.Block.BlockId);
            MarkdownBlockRenderer.DrawBlock(
                context,
                layout,
                blockY,
                i,
                palette,
                scrollX,
                state.Selection,
                state.FindMatches,
                state.ActiveFindIndex,
                state.HoveredLink,
                state.HoveredHeadingBlockId,
                animationElapsedMs,
                ref nextAnimationDelayMs);
        }

        ScheduleNextAnimationFrame(nextAnimationDelayMs);

        if (heightChanged)
            Dispatcher.UIThread.Post(InvalidateMeasure, DispatcherPriority.Render);
    }

    private void ScheduleNextAnimationFrame(int delayMs)
    {
        if (delayMs >= int.MaxValue)
        {
            _animationTimer?.Stop();
            return;
        }

        if (_animationTimer is null)
        {
            _animationTimer = new DispatcherTimer(DispatcherPriority.Render);
            _animationTimer.Tick += (_, _) =>
            {
                _animationTimer.Stop();
                InvalidateVisual();
            };
        }
        else
        {
            _animationTimer.Stop();
        }

        _animationTimer.Interval = TimeSpan.FromMilliseconds(delayMs);
        _animationTimer.Start();
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        Point pos = ToContentPoint(e.GetPosition(this));

        if (_draggingHScroll is { } drag)
        {
            double dx = pos.X - drag.StartPointerX;
            double nextOffset = drag.TrackRange > 1
                ? drag.StartScrollX + dx * (drag.MaxScroll / drag.TrackRange)
                : 0;
            DispatchAndApply(new SetHorizontalOffsetIntent(drag.BlockId, nextOffset, drag.MaxScroll));
            return;
        }

        if (_isSelecting && _session.State.Selection is { } sel)
        {
            if (TryHitTestTextPosition(pos, out var nextPos))
                DispatchAndApply(new SetSelectionIntent(sel with { Active = nextPos }));
            return;
        }

        UpdateHoverState(pos);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();
        Point pos = ToContentPoint(e.GetPosition(this));
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;

        if (TryHitTestHorizontalScrollbar(pos, out var hsr, out Point localPt))
        {
            double scrollX = _session.State.GetHorizontalOffset(hsr.BlockId);
            var thumbHit = hsr.ComputeThumbHitBounds(scrollX);
            double maxScroll = hsr.MaxScroll;
            double trackRange = Math.Max(1, hsr.TrackVisualBounds.Width - thumbHit.Width);
            if (!thumbHit.Contains(localPt))
            {
                double ratio = Math.Clamp((localPt.X - hsr.TrackVisualBounds.X - thumbHit.Width / 2) / trackRange, 0, 1);
                DispatchAndApply(new SetHorizontalOffsetIntent(hsr.BlockId, ratio * maxScroll, maxScroll));
            }
            _draggingHScroll = (hsr.BlockId, pos.X, _session.State.GetHorizontalOffset(hsr.BlockId), trackRange, maxScroll);
            e.Pointer.Capture(this);
            e.Handled = true;
            return;
        }

        if (TryHitTestHotspot(pos, out var hotspot))
        {
            HandleHotspotClick(hotspot);
            e.Handled = true;
            return;
        }

        if (TryHitTestLink(pos, out _, out _, out _, out var link))
        {
            ActivateLink(link);
            e.Handled = true;
            return;
        }

        if (TryHitTestFootnoteRef(pos, out var fnRef))
        {
            ScrollToFootnote(fnRef.Index);
            e.Handled = true;
            return;
        }

        if (TryHitTestTextPosition(pos, out var textPos))
        {
            _isSelecting = true;
            DispatchAndApply(new SetSelectionIntent(new DocumentSelection(textPos, textPos)));
            e.Pointer.Capture(this);
            e.Handled = true;
        }
        else
        {
            DispatchAndApply(new SetSelectionIntent(null));
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_draggingHScroll is not null)
        {
            _draggingHScroll = null;
            e.Pointer.Capture(null);
            return;
        }
        if (_isSelecting)
        {
            _isSelecting = false;
            e.Pointer.Capture(null);
        }
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        Cursor = Cursor.Default;
        SetTooltip(null);
        DispatchAndApply(new SetHoverIntent(null, null));
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (_activeDoc.Blocks.IsEmpty)
            return;

        double deltaX = e.Delta.X;
        if (Math.Abs(deltaX) < 0.01 && e.KeyModifiers.HasFlag(KeyModifiers.Shift))
            deltaX = e.Delta.Y;

        if (Math.Abs(deltaX) < 0.01)
            return;

        Point pos = ToContentPoint(e.GetPosition(this));
        int blockIdx = _heights.FindIndexAtOffset(pos.Y);
        if ((uint)blockIdx >= (uint)_activeDoc.Blocks.Length)
            return;

        var layout = GetMeasuredLayout(blockIdx);
        if (layout is null || layout.HorizontalScrollRegions.Count == 0)
            return;

        Point local = new(pos.X, pos.Y - _heights.GetOffset(blockIdx));
        foreach (var hsr in layout.HorizontalScrollRegions)
        {
            if (hsr.ViewportBounds.Contains(local))
            {
                if (DispatchAndApply(new ScrollHorizontalByIntent(hsr.BlockId, -deltaX * 48.0, hsr.MaxScroll)) != MarkdownInvalidationKind.None)
                    e.Handled = true;
                return;
            }
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        bool ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta);

        if (ctrl && e.Key == Key.C)
        {
            string selected = GetSelectedText();
            if (!string.IsNullOrEmpty(selected))
            {
                CopyToClipboard(selected);
                e.Handled = true;
            }
        }
        else if (ctrl && e.Key == Key.A)
        {
            SelectAll();
            e.Handled = true;
        }
    }

    private void UpdateHoverState(Point pos)
    {
        if (TryHitTestHorizontalScrollbar(pos, out _, out _))
        {
            Cursor = new Cursor(StandardCursorType.Hand);
            SetTooltip(null);
            return;
        }

        if (TryHitTestHotspot(pos, out var hotspot))
        {
            Cursor = new Cursor(StandardCursorType.Hand);
            SetTooltip(hotspot.Kind switch
            {
                HotspotKind.HeadingAnchorCopy => $"#{hotspot.Payload}",
                HotspotKind.FootnoteReturn => hotspot.Payload,
                _ => null,
            });
            int? headingHover = hotspot.Kind == HotspotKind.HeadingAnchorCopy ? hotspot.BlockId : null;
            DispatchAndApply(new SetHoverIntent(null, headingHover));
            return;
        }

        if (TryHitTestLink(pos, out int bi, out int ri, out int li, out var link))
        {
            Cursor = new Cursor(StandardCursorType.Hand);
            SetTooltip(string.IsNullOrWhiteSpace(link.Title) ? link.Url : $"{link.Title} ({link.Url})");
            DispatchAndApply(new SetHoverIntent((bi, ri, li), null));
            return;
        }

        if (TryHitTestFootnoteRef(pos, out var fnHover))
        {
            Cursor = new Cursor(StandardCursorType.Hand);
            SetTooltip($"[{fnHover.Index}]");
            DispatchAndApply(new SetHoverIntent(null, null));
            return;
        }

        if (TryHitTestAbbreviation(pos, out var abbr))
        {
            Cursor = Cursor.Default;
            SetTooltip(abbr.Expansion);
            DispatchAndApply(new SetHoverIntent(null, null));
            return;
        }

        int? hoveredHeading = null;
        int blockIdx = _heights.FindIndexAtOffset(pos.Y);
        if ((uint)blockIdx < (uint)_activeDoc.Blocks.Length && _activeDoc.Blocks[blockIdx] is MdHeadingBlock h)
            hoveredHeading = h.BlockId;

        Cursor = TryHitTestTextPosition(pos, out _) ? new Cursor(StandardCursorType.Ibeam) : Cursor.Default;
        SetTooltip(null);
        DispatchAndApply(new SetHoverIntent(null, hoveredHeading));
    }

    private void HandleHotspotClick(HotspotRegion hotspot)
    {
        switch (hotspot.Kind)
        {
            case HotspotKind.AdmonitionToggle:
                var adm = FindBlockById<MdAdmonitionBlock>(hotspot.BlockId);
                if (adm is not null)
                    DispatchAndApply(new ToggleAdmonitionIntent(adm.BlockId, adm.IsExpandedByDefault));
                break;

            case HotspotKind.TabSelect:
                DispatchAndApply(new SelectTabIntent(hotspot.BlockId, hotspot.Index, hotspot.Payload));
                break;

            case HotspotKind.CodeCopy:
                CopyToClipboard(hotspot.Payload);
                DispatchAndApply(new SetCopiedCodeIntent(hotspot.BlockId));
                ScheduleCopyReset(hotspot.BlockId);
                break;

            case HotspotKind.CodeAnnotation:
                DispatchAndApply(new ToggleAnnotationIntent(hotspot.BlockId, hotspot.Index));
                break;

            case HotspotKind.TocJump:
                ScrollToAnchor(hotspot.Payload);
                break;

            case HotspotKind.HeadingAnchorCopy:
                CopyToClipboard($"#{hotspot.Payload}");
                break;

            case HotspotKind.FootnoteReturn:
                ScrollToFootnoteReference(hotspot.Index);
                break;

            case HotspotKind.CardNavigate:
                var grid = FindBlockById<MdCardGridBlock>(hotspot.BlockId);
                if (grid is not null && hotspot.Index >= 0 && hotspot.Index < grid.Cards.Length)
                {
                    var card = grid.Cards[hotspot.Index];
                    if (!string.IsNullOrEmpty(card.Href))
                        ActivateLink(new MdLinkSpan(0, 0, card.Href, card.Title, card.LinkKind));
                }
                break;

            case HotspotKind.ImagePreview:
                ActivateImage(hotspot.BlockId, hotspot.Payload);
                break;
        }
    }

    private void ActivateImage(int blockId, string url)
    {
        bool isDark = ResolvePalette().IsDark;
        if (!_imageCache.TryGet(url, isDark, out var entry) ||
            entry.State != ImageLoadState.Loaded ||
            entry.Bitmap is null)
        {
            return;
        }

        var imgBlock = FindBlockById<MdImageBlock>(blockId);
        string? alt = imgBlock?.Alt;
        string? caption = imgBlock?.Caption;

        var args = new MarkdownImageEventArgs(url, alt, caption, entry.Bitmap, entry.Animated);
        ImageActivated?.Invoke(this, args);
        if (args.Handled)
            return;

        CloseLightbox();
        string? title = !string.IsNullOrWhiteSpace(caption) ? caption : alt;
        _activeLightbox = MarkdownImageLightbox.TryShow(
            this,
            entry.Bitmap,
            entry.Animated,
            title,
            onClosed: () =>
            {
                _activeLightbox = null;
                Focus();
            });
    }

    private void CloseLightbox()
    {
        var lb = _activeLightbox;
        _activeLightbox = null;
        lb?.Close();
    }

    private void ActivateLink(MdLinkSpan link)
    {
        var args = new MarkdownLinkEventArgs(link.Url, link.Title, link.Kind);
        LinkActivated?.Invoke(this, args);

        if (!args.Handled && link.Kind == MdLinkKind.Anchor)
            ScrollToAnchor(link.Url);

        if (LinkCommand is { } cmd && cmd.CanExecute(link.Url))
            cmd.Execute(link.Url);
    }

    private void ScheduleCopyReset(int blockId)
    {
        _copyResetTimer?.Stop();
        _copyResetTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.8) };
        _copyResetTimer.Tick += (_, _) =>
        {
            _copyResetTimer?.Stop();
            if (_session.State.CopiedCodeBlockId == blockId)
                DispatchAndApply(new SetCopiedCodeIntent(null));
        };
        _copyResetTimer.Start();
    }

    private void CopyToClipboard(string text)
    {
        var topLevel = TopLevel.GetTopLevel(this);
        _ = topLevel?.Clipboard?.SetTextAsync(text);
    }

    private void UpdateFindMatches()
    {
        double width = ResolveContentWidth();
        if (width > 1 && !string.IsNullOrEmpty(FindQuery))
            MeasureRange(0, _activeDoc.Blocks.Length - 1, width);

        var matches = MarkdownSelectionHelper.FindAll(FindQuery, GetMeasuredLayout, _activeDoc.Blocks.Length).ToImmutableArray();
        DispatchAndApply(new SetFindMatchesIntent(matches));
        FindMatchCount = matches.Length;
        ActiveFindMatchIndex = _session.State.ActiveFindIndex;
        if (_activeFindIndex >= 0)
            ScrollToBlockIndex(matches[0].BlockIndex);
    }

    private void ScrollToBlockIndex(int blockIdx, double intraBlockOffsetY = 0)
    {
        if ((uint)blockIdx >= (uint)_activeDoc.Blocks.Length)
            return;

        double width = ResolveContentWidth();
        if (width > 1)
            MeasureRange(0, blockIdx, width);

        double targetY = _heights.GetOffset(blockIdx) + intraBlockOffsetY;
        if (_scrollViewer is not null)
        {
            var translated = this.TranslatePoint(new Point(0, targetY), _scrollViewer);
            if (translated.HasValue)
            {
                double nextY = Math.Max(0, _scrollViewer.Offset.Y + translated.Value.Y - 12);
                _scrollViewer.Offset = new Vector(_scrollViewer.Offset.X, nextY);
            }
        }
    }

    private void ScrollToFootnoteReference(int index)
    {
        if (index <= 0)
            return;

        for (int i = 0; i < _activeDoc.Blocks.Length; i++)
        {
            if (BlockContainsFootnoteRef(_activeDoc.Blocks[i], index))
            {
                ScrollToBlockIndex(i);
                return;
            }
        }
    }

    private static bool BlockContainsFootnoteRef(MdBlock block, int index)
    {
        return block switch
        {
            MdParagraphBlock p => RichTextHasFootnoteRef(p.Text, index),
            MdHeadingBlock h => RichTextHasFootnoteRef(h.Text, index),
            MdQuoteBlock q => q.Children.Any(c => BlockContainsFootnoteRef(c, index)),
            MdAdmonitionBlock a => a.Children.Any(c => BlockContainsFootnoteRef(c, index)),
            MdListBlock l => l.Items.Any(item => item.Children.Any(c => BlockContainsFootnoteRef(c, index))),
            MdTabGroupBlock tg => tg.Tabs.Any(t => t.Children.Any(c => BlockContainsFootnoteRef(c, index))),
            MdCardGridBlock cg => cg.Cards.Any(card => card.Children.Any(c => BlockContainsFootnoteRef(c, index))),
            MdDefinitionListBlock dl => dl.Items.Any(item =>
                item.Terms.Any(t => RichTextHasFootnoteRef(t, index)) ||
                item.Definitions.Any(d => BlockContainsFootnoteRef(d, index))),
            MdTableBlock tbl => tbl.Rows.Any(r => r.Cells.Any(c => RichTextHasFootnoteRef(c.Content, index))),
            MdCodeBlock cb => cb.Annotations.Any(a => RichTextHasFootnoteRef(a.Content, index)),
            _ => false,
        };
    }

    private static bool RichTextHasFootnoteRef(MdRichText rt, int index)
    {
        foreach (var fn in rt.FootnoteRefs)
        {
            if (fn.Index == index)
                return true;
        }
        return false;
    }

    private (int Start, int End) GetVisibleBlockRange()
    {
        int count = _activeDoc.Blocks.Length;
        if (count == 0)
            return (0, -1);

        if (_scrollViewer is null || _scrollViewer.Viewport.Height <= 0)
            return (0, count - 1);

        var topInSelf = _scrollViewer.TranslatePoint(new Point(0, 0), this);
        double visTop = topInSelf.HasValue ? topInSelf.Value.Y : _scrollViewer.Offset.Y;
        double visBottom = visTop + _scrollViewer.Viewport.Height;

        int start = _heights.FindIndexAtOffset(Math.Max(0, visTop - ViewportBuffer));
        int end = _heights.FindIndexAtOffset(Math.Max(0, visBottom + ViewportBuffer));
        return (Math.Clamp(start, 0, count - 1), Math.Clamp(end, 0, count - 1));
    }

    private bool MeasureRange(int startIdx, int endIdx, double width)
    {
        if (_activeDoc.Blocks.IsEmpty || endIdx < startIdx)
            return false;

        double spacing = ResolvePalette().BlockSpacing;
        bool changed = false;

        for (int i = Math.Max(0, startIdx); i <= Math.Min(endIdx, _activeDoc.Blocks.Length - 1); i++)
        {
            var layout = GetOrMeasureBlock(i, width);
            double desiredH = layout.Height + (i < _activeDoc.Blocks.Length - 1 && layout.Height > 0 ? spacing : 0);
            if (Math.Abs(_heights.GetHeight(i) - desiredH) > 0.5)
            {
                _heights.SetHeight(i, desiredH);
                changed = true;
            }
        }

        return changed;
    }

    private BlockVisualLayout GetOrMeasureBlock(int blockIndex, double width)
    {
        var block = _activeDoc.Blocks[blockIndex];
        int stateHash = _session.State.ComputeBlockLayoutStateHash(block);

        if (_blockCache.TryGetValue(block.BlockId, out var cached) &&
            cached.Block.Equals(block) &&
            Math.Abs(cached.Width - width) < 0.5 &&
            cached.ThemeVersion == _themeVersion &&
            cached.LayoutStateHash == stateHash)
        {
            return cached;
        }

        cached?.Dispose();
        var fresh = _layoutEngine.MeasureBlock(
            block,
            width,
            ResolvePalette(),
            Labels ?? MarkdownLabels.FromCulture(),
            SyntaxHighlighter ?? DefaultMarkdownSyntaxHighlighter.Instance,
            IconProvider,
            _imageCache,
            ResourceResolver,
            _session.State,
            _themeVersion,
            OnAsyncMediaUpdated,
            _attachmentCts?.Token ?? CancellationToken.None);

        _blockCache[block.BlockId] = fresh;
        return fresh;
    }

    private BlockVisualLayout? GetMeasuredLayout(int blockIndex)
    {
        if ((uint)blockIndex >= (uint)_activeDoc.Blocks.Length)
            return null;
        return _blockCache.TryGetValue(_activeDoc.Blocks[blockIndex].BlockId, out var l) ? l : null;
    }

    private void OnAsyncMediaUpdated()
    {
        ClearBlockCache();
        InvalidateMeasure();
        InvalidateVisual();
    }

    private void InvalidateBlock(int blockId)
    {
        if (_blockCache.Remove(blockId, out var old))
            old.Dispose();
        InvalidateMeasure();
        InvalidateVisual();
    }

    private void ClearBlockCache()
    {
        foreach (var kv in _blockCache)
            kv.Value.Dispose();
        _blockCache.Clear();
    }

    private bool TryHitTestHorizontalScrollbar(Point pos, out HorizontalScrollRegion region, out Point localPos)
    {
        region = default;
        localPos = default;
        if (_activeDoc.Blocks.IsEmpty)
            return false;

        int blockIdx = _heights.FindIndexAtOffset(pos.Y);
        if ((uint)blockIdx >= (uint)_activeDoc.Blocks.Length)
            return false;

        var layout = GetMeasuredLayout(blockIdx);
        if (layout is null || layout.HorizontalScrollRegions.Count == 0)
            return false;

        localPos = new Point(pos.X, pos.Y - _heights.GetOffset(blockIdx));
        foreach (var hsr in layout.HorizontalScrollRegions)
        {
            if (hsr.TrackHitBounds.Contains(localPos))
            {
                region = hsr;
                return true;
            }
        }
        return false;
    }

    private bool TryHitTestHotspot(Point pos, out HotspotRegion hotspot)
    {
        hotspot = default;
        if (_activeDoc.Blocks.IsEmpty)
            return false;

        int blockIdx = _heights.FindIndexAtOffset(pos.Y);
        if ((uint)blockIdx >= (uint)_activeDoc.Blocks.Length)
            return false;

        var layout = GetMeasuredLayout(blockIdx);
        if (layout is null)
            return false;

        double scrollX = _session.State.GetHorizontalOffset(layout.Block.BlockId);
        Point local = new(pos.X, pos.Y - _heights.GetOffset(blockIdx));
        for (int i = layout.Hotspots.Count - 1; i >= 0; i--)
        {
            var hs = layout.Hotspots[i];
            Point pt = hs.IsHorizontallyScrollable ? new Point(local.X + scrollX, local.Y) : local;
            if (hs.Bounds.Contains(pt))
            {
                hotspot = hs;
                return true;
            }
        }
        return false;
    }

    private bool TryHitTestLink(Point pos, out int blockIdx, out int regionIdx, out int linkIdx, out MdLinkSpan link)
    {
        blockIdx = regionIdx = linkIdx = -1;
        link = default;
        if (!TryHitTestTextPosition(pos, out var tp))
            return false;

        var layout = GetMeasuredLayout(tp.BlockIndex);
        if (layout is null || (uint)tp.RegionIndex >= (uint)layout.TextRegions.Count)
            return false;

        var rt = layout.TextRegions[tp.RegionIndex].RichText;
        if (rt is null || rt.Links.IsEmpty)
            return false;

        for (int i = 0; i < rt.Links.Length; i++)
        {
            var l = rt.Links[i];
            if (tp.CharIndex >= l.Start && tp.CharIndex < l.Start + l.Length)
            {
                blockIdx = tp.BlockIndex;
                regionIdx = tp.RegionIndex;
                linkIdx = i;
                link = l;
                return true;
            }
        }
        return false;
    }

    private bool TryHitTestAbbreviation(Point pos, out MdAbbreviationSpan abbr)
    {
        abbr = default;
        if (!TryHitTestTextPosition(pos, out var tp))
            return false;

        var layout = GetMeasuredLayout(tp.BlockIndex);
        var rt = layout is not null && (uint)tp.RegionIndex < (uint)layout.TextRegions.Count
            ? layout.TextRegions[tp.RegionIndex].RichText
            : null;
        if (rt is null || rt.Abbreviations.IsEmpty)
            return false;

        foreach (var a in rt.Abbreviations)
        {
            if (tp.CharIndex >= a.Start && tp.CharIndex < a.Start + a.Length)
            {
                abbr = a;
                return true;
            }
        }
        return false;
    }

    private bool TryHitTestFootnoteRef(Point pos, out MdFootnoteRefSpan fnRef)
    {
        fnRef = default;
        if (!TryHitTestTextPosition(pos, out var tp))
            return false;

        var layout = GetMeasuredLayout(tp.BlockIndex);
        var rt = layout is not null && (uint)tp.RegionIndex < (uint)layout.TextRegions.Count
            ? layout.TextRegions[tp.RegionIndex].RichText
            : null;
        if (rt is null || rt.FootnoteRefs.IsEmpty)
            return false;

        foreach (var f in rt.FootnoteRefs)
        {
            if (tp.CharIndex >= f.Start && tp.CharIndex < f.Start + f.Length)
            {
                fnRef = f;
                return true;
            }
        }
        return false;
    }

    private bool TryHitTestTextPosition(Point pos, out DocumentTextPosition textPos)
    {
        textPos = default;
        if (_activeDoc.Blocks.IsEmpty)
            return false;

        int blockIdx = _heights.FindIndexAtOffset(pos.Y);
        if ((uint)blockIdx >= (uint)_activeDoc.Blocks.Length)
            return false;

        var layout = GetMeasuredLayout(blockIdx);
        if (layout is null || layout.TextRegions.Count == 0)
            return false;

        double scrollX = _session.State.GetHorizontalOffset(layout.Block.BlockId);
        Point local = new(pos.X, pos.Y - _heights.GetOffset(blockIdx));
        for (int r = 0; r < layout.TextRegions.Count; r++)
        {
            var region = layout.TextRegions[r];
            double sx = region.IsHorizontallyScrollable ? scrollX : 0;
            Point hitBoundsPt = region.IsCode ? local : new Point(local.X + sx, local.Y);
            if (region.Bounds.Contains(hitBoundsPt))
            {
                var hit = region.Layout.HitTestPoint(new Point(local.X + sx - region.Origin.X, local.Y - region.Origin.Y));
                int charIdx = Math.Clamp(hit.TextPosition + (hit.IsTrailing ? 1 : 0), 0, region.PlainText.Length);
                textPos = new DocumentTextPosition(blockIdx, r, charIdx);
                return true;
            }
        }

        if (_isSelecting)
        {
            int bestR = 0;
            double bestDist = double.MaxValue;
            for (int r = 0; r < layout.TextRegions.Count; r++)
            {
                double cy = layout.TextRegions[r].Bounds.Center.Y;
                double d = Math.Abs(local.Y - cy);
                if (d < bestDist)
                {
                    bestDist = d;
                    bestR = r;
                }
            }
            var region = layout.TextRegions[bestR];
            double sx = region.IsHorizontallyScrollable ? scrollX : 0;
            var hit = region.Layout.HitTestPoint(new Point(local.X + sx - region.Origin.X, Math.Clamp(local.Y - region.Origin.Y, 0, region.Layout.Height)));
            int charIdx = Math.Clamp(hit.TextPosition + (hit.IsTrailing ? 1 : 0), 0, region.PlainText.Length);
            textPos = new DocumentTextPosition(blockIdx, bestR, charIdx);
            return true;
        }

        return false;
    }

    private T? FindBlockById<T>(int blockId) where T : MdBlock
    {
        foreach (var b in _activeDoc.Blocks)
        {
            if (b is T typed && typed.BlockId == blockId)
                return typed;
        }
        return null;
    }

    internal MarkdownPalette ResolvePalette()
    {
        if (_resolvedPalette is not null)
            return _resolvedPalette;

        ThemeVariant effectiveTheme = TopLevel.GetTopLevel(this) is not null
            ? ActualThemeVariant
            : Application.Current?.ActualThemeVariant ?? ActualThemeVariant;
        MarkdownPalette basePalette = Palette ?? (effectiveTheme == ThemeVariant.Dark ? MarkdownPalette.Dark : MarkdownPalette.Light);
        FontFamily? bodyFont = BodyFontFamily;
        FontFamily? monoFont = MonoFontFamily;
        _resolvedPalette = bodyFont is null && monoFont is null
            ? basePalette
            : basePalette with
            {
                BodyFont = bodyFont ?? basePalette.BodyFont,
                MonoFont = monoFont ?? basePalette.MonoFont,
            };
        return _resolvedPalette;
    }

    private double ResolveContentWidth()
    {
        double w = Bounds.Width > 1 ? Bounds.Width : (_lastMeasureWidth > 0 ? _lastMeasureWidth : 640);
        return Math.Min(w, MaxContentWidth);
    }

    private double GetContentOffsetX()
    {
        if (!CenterContent || Bounds.Width <= 1)
            return 0;
        return Math.Max(0, (Bounds.Width - ResolveContentWidth()) * 0.5);
    }

    private Point ToContentPoint(Point point)
    {
        double offsetX = GetContentOffsetX();
        return offsetX > 0.5 ? new Point(point.X - offsetX, point.Y) : point;
    }

    private void SetTooltip(string? tip)
    {
        if (string.Equals(_lastTooltip, tip, StringComparison.Ordinal))
            return;
        _lastTooltip = tip;
        ToolTip.SetTip(this, tip);
    }
}
