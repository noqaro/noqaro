using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Noqaro.Controls.Editor.Display;
using Noqaro.Controls.Editor.Themes;
using Noqaro.Text;

namespace Noqaro.Controls.Editor;

/// <summary>
/// Extensible multi-lane editor gutter.
/// </summary>
public sealed class EditorGutter : Control
{
    private EditorSurface? _surface;
    private GutterLaneHost _laneHost = new();
    private Pen? _borderPen;
    private IBrush? _cachedBorderBrush;
    private int? _lineDragAnchorLine;

    internal GutterLaneHost LaneHost
    {
        get => _laneHost;
        set
        {
            if (ReferenceEquals(_laneHost, value))
                return;

            _laneHost.Changed -= OnLanesChanged;
            _laneHost = value;
            _laneHost.Changed += OnLanesChanged;
            InvalidateMeasure();
            InvalidateVisual();
        }
    }

    public EditorGutter()
    {
        ClipToBounds = true;
        _laneHost.Changed += OnLanesChanged;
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

        InvalidateMeasure();
        InvalidateVisual();
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (_surface is null)
            return default;

        GutterLaneContext ctx = BuildContext();
        double totalWidth = 0.0;
        foreach (IGutterLane lane in _laneHost.Lanes)
            totalWidth += lane.MeasureWidth(in ctx);

        double finalWidth = totalWidth > 0.0 ? totalWidth + 1.0 : 0.0;
        return new Size(finalWidth, double.IsInfinity(availableSize.Height) ? 0.0 : availableSize.Height);
    }

    public override void Render(DrawingContext context)
    {
        if (_surface is null || Bounds.Width <= 0.0 || Bounds.Height <= 0.0)
            return;

        GutterLaneContext ctx = BuildContext();
        EditorPalette palette = ctx.Palette;
        context.FillRectangle(palette.GutterBackground, new Rect(Bounds.Size));

        if (ctx.Options.HighlightActiveLine && ctx.Frame is { } frame && ctx.State.Selections.Primary.IsCaret)
        {
            int activeLine = ctx.State.Text.ToPosition(ctx.State.Selections.Primary.Head).Line;
            var (firstRow, subCount) = frame.Map.GetRowRangeForDocumentLine(activeLine);
            if (subCount > 0)
            {
                DisplayRowDescriptor firstDesc = frame.Map.GetRow(firstRow);
                double top = firstDesc.TextTopY - frame.ScrollOffset.Y;
                double height = subCount * ctx.LineHeight;
                if (top + height >= 0 && top <= Bounds.Height)
                    context.FillRectangle(palette.ActiveLineBackground, new Rect(0, top, Bounds.Width, height));
            }
        }

        double x = 0.0;
        foreach (IGutterLane lane in _laneHost.Lanes)
        {
            double w = lane.MeasureWidth(in ctx);
            if (w <= 0.0)
                continue;

            var laneRect = new Rect(x, 0.0, w, Bounds.Height);
            lane.Render(context, laneRect, in ctx);
            x += w;
        }

        if (_borderPen is null || !ReferenceEquals(_cachedBorderBrush, palette.GutterBorder))
        {
            _cachedBorderBrush = palette.GutterBorder;
            _borderPen = new Pen(_cachedBorderBrush, 1.0);
        }

        double borderX = Bounds.Width - 0.5;
        context.DrawLine(_borderPen, new Point(borderX, 0), new Point(borderX, Bounds.Height));
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (_surface is null)
            return;

        PointerPoint pt = e.GetCurrentPoint(this);
        if (!pt.Properties.IsLeftButtonPressed)
            return;

        GutterLaneContext ctx = BuildContext();
        double x = 0.0;
        foreach (IGutterLane lane in _laneHost.Lanes)
        {
            double w = lane.MeasureWidth(in ctx);
            if (w <= 0.0)
                continue;

            var laneRect = new Rect(x, 0.0, w, Bounds.Height);
            if (laneRect.Contains(pt.Position) &&
                lane.OnPointerPressed(pt.Position, laneRect, in ctx, _surface.Session))
            {
                e.Handled = true;
                _surface.Focus();
                return;
            }

            x += w;
        }

        if (ctx.Frame is { } frame)
        {
            int rowIdx = frame.Map.FindRowAtY(pt.Position.Y + frame.ScrollOffset.Y);
            int docLine = frame.Map.GetRow(rowIdx).DocumentLine;
            _lineDragAnchorLine = docLine;
            SelectDocumentLineRange(_surface.Session, docLine, docLine);
            e.Pointer.Capture(this);
            _surface.Focus();
            e.Handled = true;
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_surface is null)
            return;

        Point pos = e.GetPosition(this);
        GutterLaneContext ctx = BuildContext();

        if (_lineDragAnchorLine is { } anchorLine && ctx.Frame is { } dragFrame)
        {
            int rowIdx = dragFrame.Map.FindRowAtY(pos.Y + dragFrame.ScrollOffset.Y);
            int currentLine = dragFrame.Map.GetRow(rowIdx).DocumentLine;
            SelectDocumentLineRange(_surface.Session, anchorLine, currentLine);
            e.Handled = true;
            return;
        }

        double x = 0.0;
        Cursor? resolvedCursor = null;
        foreach (IGutterLane lane in _laneHost.Lanes)
        {
            double w = lane.MeasureWidth(in ctx);
            if (w <= 0.0)
                continue;

            var laneRect = new Rect(x, 0.0, w, Bounds.Height);
            if (laneRect.Contains(pos) && lane.OnPointerMoved(pos, laneRect, in ctx, out Cursor? laneCursor))
            {
                resolvedCursor = laneCursor;
                break;
            }

            x += w;
        }

        Cursor = resolvedCursor;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_lineDragAnchorLine is not null)
        {
            _lineDragAnchorLine = null;
            if (ReferenceEquals(e.Pointer.Captured, this))
                e.Pointer.Capture(null);
            e.Handled = true;
        }
    }

    private static void SelectDocumentLineRange(EditorSession session, int anchorLine, int headLine)
    {
        Rope text = session.Current.Text;
        int lineCount = text.LineCount;
        if (lineCount <= 0)
            return;

        int a = Math.Clamp(anchorLine, 0, lineCount - 1);
        int h = Math.Clamp(headLine, 0, lineCount - 1);

        if (h >= a)
        {
            ByteOffset start = text.GetLineSpan(a).Start;
            ByteOffset end = h + 1 < lineCount ? text.GetLineSpan(h + 1).Start : text.ByteLength;
            session.Execute(new SetSelections(SelectionSet.Single(new SelectionRange(start, end))));
        }
        else
        {
            ByteOffset start = a + 1 < lineCount ? text.GetLineSpan(a + 1).Start : text.ByteLength;
            ByteOffset end = text.GetLineSpan(h).Start;
            session.Execute(new SetSelections(SelectionSet.Single(new SelectionRange(start, end))));
        }
    }

    private GutterLaneContext BuildContext()
    {
        ViewportFrame? frame = _surface?.CurrentFrame;
        EditorSessionState state = frame?.State ?? _surface!.Session.Current;
        EditorViewOptions options = frame?.Options ?? _surface!.Options;
        EditorPalette palette = frame?.Palette ?? _surface!.Palette;

        return new GutterLaneContext(
            State: state,
            Options: options,
            Palette: palette,
            LineHeight: _surface!.LineHeight,
            CharAdvanceWidth: _surface.CharAdvanceWidth,
            Typeface: _surface.Typeface,
            FontSize: _surface.FontSize,
            VerticalScrollOffset: frame?.ScrollOffset.Y ?? 0.0,
            ViewportHeight: Bounds.Height)
        {
            Frame = frame
        };
    }

    private void OnLanesChanged()
    {
        InvalidateMeasure();
        InvalidateVisual();
    }

    private void OnSurfaceFrameChanged()
    {
        InvalidateMeasure();
        InvalidateVisual();
    }
}
