using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Noqaro.Controls.Editor.Display;
using Noqaro.Controls.Editor.Themes;
using Noqaro.Text;

namespace Noqaro.Controls.Editor;

/// <summary>
/// Document overview ruler displaying viewport position, carets, search matches, diagnostics, and diff markers.
/// </summary>
public sealed class EditorOverviewRuler : Control
{
    public const double DefaultWidth = 14.0;
    private const double MinThumbHeight = 8.0;

    public readonly record struct ViewportLens(double Top, double Height);

    public static ViewportLens ComputeViewportLens(
        double trackHeight,
        double viewportHeight,
        double contentHeight,
        double scrollOffsetY)
    {
        if (trackHeight <= 0.0 || !double.IsFinite(trackHeight))
            return new ViewportLens(0.0, 0.0);

        double safeContent = Math.Max(1.0, double.IsFinite(contentHeight) ? contentHeight : 1.0);
        double safeViewport = Math.Clamp(double.IsFinite(viewportHeight) ? viewportHeight : 0.0, 0.0, safeContent);
        double rawHeight = (safeViewport / safeContent) * trackHeight;
        double minH = Math.Min(MinThumbHeight, trackHeight);
        double thumbH = Math.Clamp(rawHeight, minH, trackHeight);

        double maxScroll = safeContent - safeViewport;
        double scrollableTrack = Math.Max(0.0, trackHeight - thumbH);
        double top = maxScroll > 0.0 && scrollableTrack > 0.0
            ? (Math.Clamp(double.IsFinite(scrollOffsetY) ? scrollOffsetY : 0.0, 0.0, maxScroll) / maxScroll) * scrollableTrack
            : 0.0;

        return new ViewportLens(top, thumbH);
    }

    public static double ComputeScrollOffsetFromTrackY(
        double trackY,
        double trackHeight,
        double viewportHeight,
        double contentHeight)
    {
        if (trackHeight <= 0.0)
            return 0.0;

        double safeContent = Math.Max(1.0, contentHeight);
        double safeViewport = Math.Clamp(viewportHeight, 0.0, safeContent);
        double maxScroll = safeContent - safeViewport;
        if (maxScroll <= 0.0)
            return 0.0;

        ViewportLens lens = ComputeViewportLens(trackHeight, viewportHeight, contentHeight, 0.0);
        double scrollableTrack = trackHeight - lens.Height;
        if (scrollableTrack <= 0.0)
            return 0.0;

        double desiredTop = Math.Clamp(trackY - (lens.Height * 0.5), 0.0, scrollableTrack);
        return (desiredTop / scrollableTrack) * maxScroll;
    }

    private readonly Dictionary<Color, ImmutableSolidColorBrush> _colorBrushes = new(8);
    private EditorSurface? _surface;
    private bool _isDragging;

    public EditorOverviewRuler()
    {
        ClipToBounds = true;
    }

    internal void BindSurface(EditorSurface? surface)
    {
        if (ReferenceEquals(_surface, surface))
            return;

        if (_surface is not null)
            _surface.FrameChanged -= OnSurfaceFrameChanged;

        _surface = surface;
        if (_surface is not null)
            _surface.FrameChanged += OnSurfaceFrameChanged;

        UpdateVisibility();
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (_surface is null || !_surface.Options.ShowOverviewRuler)
            return default;

        return new Size(DefaultWidth, double.IsInfinity(availableSize.Height) ? 0.0 : availableSize.Height);
    }

    public override void Render(DrawingContext context)
    {
        if (_surface?.CurrentFrame is not { } frame ||
            !frame.Options.ShowOverviewRuler ||
            Bounds.Width <= 0 ||
            Bounds.Height <= 0)
        {
            return;
        }

        EditorPalette palette = frame.Palette;
        EditorSessionState state = frame.State;
        int totalLines = Math.Max(1, state.Text.LineCount);
        double trackHeight = Bounds.Height;
        double width = Bounds.Width;

        context.FillRectangle(palette.Background, new Rect(Bounds.Size));

        double LineToY(int docLine) =>
            totalLines <= 1
                ? 0.0
                : Math.Clamp((double)docLine / totalLines * Math.Max(1.0, trackHeight - 4.0), 0.0, Math.Max(0.0, trackHeight - 3.0));

        if (frame.ScrollExtent.Height > 0)
        {
            ViewportLens lens = ComputeViewportLens(
                trackHeight,
                frame.ViewportSize.Height,
                frame.ScrollExtent.Height,
                frame.ScrollOffset.Y);
            context.FillRectangle(palette.OverviewViewportBrush, new Rect(0, lens.Top, width, lens.Height));
        }

        if (!state.LineHighlights.IsEmpty)
        {
            int step = Math.Max(1, state.LineHighlights.Length / 256);
            for (int i = 0; i < state.LineHighlights.Length; i += step)
            {
                LineHighlight hl = state.LineHighlights[i].Resolve(state.Document.Buffer);
                double y = LineToY(hl.DocumentLine);
                Color tickColor = Color.FromArgb(200, hl.Background.R, hl.Background.G, hl.Background.B);
                context.FillRectangle(GetBrush(tickColor), new Rect(1.0, y, 4.0, 2.5));
            }
        }

        if (state.Search.Value is SearchOpen { Matches.IsEmpty: false } searchOpen)
        {
            int step = Math.Max(1, searchOpen.Matches.Length / 256);
            for (int i = 0; i < searchOpen.Matches.Length; i += step)
            {
                int line = state.Text.ToPosition(searchOpen.Matches[i].Start).Line;
                context.FillRectangle(palette.ActiveSearchMatchBorder, new Rect(4.0, LineToY(line), width - 8.0, 2.0));
            }
        }

        foreach (DecorationLayer<DiagnosticSpan, DiagnosticPayload> layer in state.Document.DiagnosticLayers)
        {
            if (layer.Tree.IsEmpty)
                continue;

            int count = 0;
            Interval<ByteOffset> fullRange = new(ByteOffset.Zero, state.Text.ByteLength + 1);
            foreach (var (span, payload) in layer.Tree.QueryOverlapping(fullRange))
            {
                if (++count > 300)
                    break;

                int line = state.Text.ToPosition(span.Start).Line;
                IBrush diagBrush = palette.ResolveDiagnosticBrush(payload.Severity);
                context.FillRectangle(diagBrush, new Rect(width - 5.0, LineToY(line), 4.0, 3.0));
            }
        }

        foreach (PeerPresence peer in frame.Peers)
        {
            if (peer.Selections.IsEmpty)
                continue;

            ByteOffset head = peer.Selections[0].Resolve(state.Document.Buffer).Head;
            int line = state.Text.ToPosition(head).Line;
            context.FillRectangle(GetBrush(peer.AccentColor), new Rect(2.0, LineToY(line), width - 4.0, 2.0));
        }

        foreach (SelectionRange range in state.Selections.Ranges)
        {
            int line = state.Text.ToPosition(range.Head).Line;
            context.FillRectangle(palette.CaretBrush, new Rect(1.0, LineToY(line), width - 2.0, 2.0));
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (_surface is null || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;

        _isDragging = true;
        e.Pointer.Capture(this);
        ScrollToRatio(e.GetPosition(this).Y);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_isDragging && _surface is not null)
        {
            ScrollToRatio(e.GetPosition(this).Y);
            e.Handled = true;
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_isDragging)
        {
            _isDragging = false;
            if (ReferenceEquals(e.Pointer.Captured, this))
                e.Pointer.Capture(null);
            e.Handled = true;
        }
    }

    private void ScrollToRatio(double y)
    {
        if (_surface is null || Bounds.Height <= 0)
            return;

        double targetY = ComputeScrollOffsetFromTrackY(
            y,
            Bounds.Height,
            _surface.Viewport.Height,
            _surface.Extent.Height);
        _surface.Offset = new Vector(_surface.Offset.X, targetY);
    }

    private ImmutableSolidColorBrush GetBrush(Color color)
    {
        if (!_colorBrushes.TryGetValue(color, out ImmutableSolidColorBrush? cached))
        {
            cached = new ImmutableSolidColorBrush(color);
            _colorBrushes[color] = cached;
        }
        return cached;
    }

    private void OnSurfaceFrameChanged()
    {
        UpdateVisibility();
        InvalidateVisual();
    }

    private void UpdateVisibility()
    {
        bool show = _surface?.Options.ShowOverviewRuler ?? false;
        if (IsVisible != show)
        {
            IsVisible = show;
            InvalidateMeasure();
        }
    }
}
