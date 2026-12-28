using System.Collections.Immutable;
using System.Globalization;
using Avalonia;
using Avalonia.Input;
using Avalonia.Media;
using Noqaro.Controls.Editor.Display;
using Noqaro.Controls.Editor.Themes;
using Noqaro.Text;

namespace Noqaro.Controls.Editor;

public readonly record struct GutterLaneContext(
    EditorSessionState State,
    EditorViewOptions Options,
    EditorPalette Palette,
    double LineHeight,
    double CharAdvanceWidth,
    Typeface Typeface,
    double FontSize,
    double VerticalScrollOffset,
    double ViewportHeight)
{
    internal ViewportFrame? Frame { get; init; }
}

public interface IGutterLane
{
    string Id { get; }
    int Order { get; }
    double MeasureWidth(in GutterLaneContext context);
    void Render(DrawingContext drawingContext, Rect laneBounds, in GutterLaneContext context);
    bool OnPointerPressed(Point localPoint, Rect laneBounds, in GutterLaneContext context, EditorSession session) => false;
    bool OnPointerMoved(Point localPoint, Rect laneBounds, in GutterLaneContext context, out Cursor? cursor)
    {
        cursor = null;
        return false;
    }
}

public sealed class GutterLaneHost
{
    private readonly List<IGutterLane> _lanes = [];
    internal event Action? Changed;

    public IReadOnlyList<IGutterLane> Lanes => _lanes;

    public GutterLaneHost()
    {
        _lanes.Add(new LineNumberGutterLane());
        _lanes.Add(new FoldGutterLane());
    }

    public void AddLane(IGutterLane lane)
    {
        ArgumentNullException.ThrowIfNull(lane);
        _lanes.RemoveAll(l => l.Id == lane.Id);
        int idx = 0;
        while (idx < _lanes.Count && _lanes[idx].Order <= lane.Order)
            idx++;
        _lanes.Insert(idx, lane);
        Changed?.Invoke();
    }

    public bool RemoveLane(string id)
    {
        int removed = _lanes.RemoveAll(l => l.Id == id);
        if (removed > 0)
            Changed?.Invoke();
        return removed > 0;
    }
}

internal sealed class LineNumberGutterLane : IGutterLane
{
    public const string LaneId = "line-numbers";
    private readonly Dictionary<(string Text, bool Active, double FontSize), FormattedText> _labelCache = new(128);
    private Typeface _cachedTypeface;
    private IBrush? _cachedFg;
    private IBrush? _cachedActiveFg;

    public string Id => LaneId;
    public int Order => 100;

    public double MeasureWidth(in GutterLaneContext context)
    {
        if (!context.Options.ShowLineNumbers)
            return 0.0;

        int lineCount = Math.Max(1, context.State.Text.LineCount);
        int digits = Math.Max(2, CountDigits(lineCount));
        return Math.Ceiling((digits * context.CharAdvanceWidth) + 20.0);
    }

    public void Render(DrawingContext drawingContext, Rect laneBounds, in GutterLaneContext context)
    {
        if (!context.Options.ShowLineNumbers || context.Frame is not { } frame)
            return;

        EnsureCacheValid(context.Typeface, context.Palette.GutterForeground, context.Palette.GutterActiveForeground);

        int activeLine = context.State.Text.ToPosition(context.State.Selections.Primary.Head).Line;
        bool relative = context.Options.RelativeLineNumbers;
        double scrollY = frame.ScrollOffset.Y;
        double rightEdge = laneBounds.Right - 6.0;

        foreach (FormattedVisualRow visualRow in frame.VisibleRows)
        {
            DisplayRowDescriptor desc = visualRow.Descriptor;
            if (desc.IsContinuationRow)
                continue;

            double drawTop = desc.TextTopY - scrollY;
            if (drawTop + context.LineHeight < 0 || drawTop > laneBounds.Height)
                continue;

            bool isActive = desc.DocumentLine == activeLine;
            int displayNumber = relative && !isActive
                ? Math.Abs(desc.DocumentLine - activeLine)
                : desc.DocumentLine + 1;

            FormattedText label = GetOrCreateLabel(
                displayNumber.ToString(CultureInfo.InvariantCulture),
                isActive,
                context.Typeface,
                context.FontSize,
                isActive ? context.Palette.GutterActiveForeground : context.Palette.GutterForeground);

            double textX = Math.Max(laneBounds.Left + 4.0, rightEdge - label.WidthIncludingTrailingWhitespace);
            double textY = drawTop + ((context.LineHeight - label.Height) * 0.5);
            drawingContext.DrawText(label, new Point(textX, textY));

            if (TryGetHighestSeverityOnLine(context.State, desc.DocumentLine, out DiagnosticSeverity severity))
            {
                IBrush badgeBrush = context.Palette.ResolveDiagnosticBrush(severity);
                double dotY = drawTop + (context.LineHeight * 0.5);
                drawingContext.DrawEllipse(badgeBrush, null, new Point(laneBounds.Left + 5.0, dotY), 2.5, 2.5);
            }
        }

        ImmutableArray<InterLineRow> interLines = frame.Map.InterLineRows;
        int idx = frame.Map.FindFirstInterLineAtOrAfterY(scrollY);
        double maxVisibleY = scrollY + laneBounds.Height;

        for (; idx < interLines.Length; idx++)
        {
            InterLineRow inter = interLines[idx];
            if (inter.TopY > maxVisibleY)
                break;

            if (inter.Value is DeletedHunkInterLine del)
            {
                for (int i = 0; i < del.Lines.Length; i++)
                {
                    double y = del.TopY + (i * context.LineHeight) - scrollY;
                    if (y + context.LineHeight < 0 || y > laneBounds.Height)
                        continue;

                    FormattedText minus = GetOrCreateLabel("-", false, context.Typeface, context.FontSize, context.Palette.GutterForeground);
                    double textX = Math.Max(laneBounds.Left + 4.0, rightEdge - minus.WidthIncludingTrailingWhitespace);
                    double textY = y + ((context.LineHeight - minus.Height) * 0.5);
                    drawingContext.DrawText(minus, new Point(textX, textY));
                }
            }
        }
    }

    private void EnsureCacheValid(Typeface tf, IBrush fg, IBrush activeFg)
    {
        if (tf != _cachedTypeface || !ReferenceEquals(fg, _cachedFg) || !ReferenceEquals(activeFg, _cachedActiveFg))
        {
            _cachedTypeface = tf;
            _cachedFg = fg;
            _cachedActiveFg = activeFg;
            _labelCache.Clear();
        }
        else if (_labelCache.Count > 1024)
        {
            _labelCache.Clear();
        }
    }

    private FormattedText GetOrCreateLabel(string text, bool isActive, Typeface typeface, double fontSize, IBrush brush)
    {
        var key = (text, isActive, fontSize);
        if (_labelCache.TryGetValue(key, out FormattedText? cached))
            return cached;

        var created = new FormattedText(
            text,
            CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight,
            typeface,
            fontSize,
            brush);
        _labelCache[key] = created;
        return created;
    }

    private static bool TryGetHighestSeverityOnLine(
        EditorSessionState state,
        int docLine,
        out DiagnosticSeverity maxSeverity)
    {
        maxSeverity = DiagnosticSeverity.Hint;
        if (state.Document.DiagnosticLayers.IsEmpty || (uint)docLine >= (uint)state.Text.LineCount)
            return false;

        Interval<ByteOffset> lineSpan = state.Text.GetLineSpan(docLine);
        Interval<ByteOffset> querySpan = new(lineSpan.Start, lineSpan.End < state.Text.ByteLength ? lineSpan.End + 1 : lineSpan.End);
        bool found = false;

        foreach (DecorationLayer<DiagnosticSpan, DiagnosticPayload> layer in state.Document.DiagnosticLayers)
        {
            if (layer.Tree.IsEmpty)
                continue;

            foreach (var (span, payload) in layer.Tree.QueryOverlapping(querySpan))
            {
                if (state.Text.ToPosition(span.Start).Line != docLine)
                    continue;

                if (!found || payload.Severity > maxSeverity)
                {
                    maxSeverity = payload.Severity;
                    found = true;
                }
            }
        }

        return found;
    }

    private static int CountDigits(int value)
    {
        int d = 1;
        while (value >= 10)
        {
            value /= 10;
            d++;
        }
        return d;
    }
}

internal sealed class FoldGutterLane : IGutterLane
{
    public const string LaneId = "folding";
    private static readonly Cursor HandCursor = new(StandardCursorType.Hand);
    private Pen? _chevronPen;
    private IBrush? _cachedBrush;

    public string Id => LaneId;
    public int Order => 200;

    public double MeasureWidth(in GutterLaneContext context) =>
        context.State.Document.FoldRegions.IsEmpty ? 4.0 : 16.0;

    public void Render(DrawingContext drawingContext, Rect laneBounds, in GutterLaneContext context)
    {
        if (context.State.Document.FoldRegions.IsEmpty || context.Frame is not { } frame)
            return;

        if (_chevronPen is null || !ReferenceEquals(_cachedBrush, context.Palette.GutterForeground))
        {
            _cachedBrush = context.Palette.GutterForeground;
            _chevronPen = new Pen(_cachedBrush, 1.35, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
        }

        double scrollY = frame.ScrollOffset.Y;
        double cx = laneBounds.Center.X;

        foreach (FormattedVisualRow visualRow in frame.VisibleRows)
        {
            DisplayRowDescriptor desc = visualRow.Descriptor;
            if (desc.IsContinuationRow || !HasFoldStartingAtLine(context.State, desc.DocumentLine))
                continue;

            double cy = (desc.TextTopY - scrollY) + (context.LineHeight * 0.5);
            bool collapsed = frame.Map.CollapsedHeaderLines.Contains(desc.DocumentLine);
            const double s = 3.2;

            if (collapsed)
            {
                drawingContext.DrawLine(_chevronPen, new Point(cx - (s * 0.5), cy - s), new Point(cx + (s * 0.6), cy));
                drawingContext.DrawLine(_chevronPen, new Point(cx + (s * 0.6), cy), new Point(cx - (s * 0.5), cy + s));
            }
            else
            {
                drawingContext.DrawLine(_chevronPen, new Point(cx - s, cy - (s * 0.5)), new Point(cx, cy + (s * 0.6)));
                drawingContext.DrawLine(_chevronPen, new Point(cx, cy + (s * 0.6)), new Point(cx + s, cy - (s * 0.5)));
            }
        }
    }

    public bool OnPointerPressed(Point localPoint, Rect laneBounds, in GutterLaneContext context, EditorSession session)
    {
        if (context.Frame is not { } frame || context.State.Document.FoldRegions.IsEmpty)
            return false;

        int rowIdx = frame.Map.FindRowAtY(localPoint.Y + frame.ScrollOffset.Y);
        DisplayRowDescriptor row = frame.Map.GetRow(rowIdx);
        if (!HasFoldStartingAtLine(context.State, row.DocumentLine))
            return false;

        session.ToggleFoldAtLine(row.DocumentLine);
        return true;
    }

    public bool OnPointerMoved(Point localPoint, Rect laneBounds, in GutterLaneContext context, out Cursor? cursor)
    {
        cursor = null;
        if (context.Frame is not { } frame || context.State.Document.FoldRegions.IsEmpty)
            return false;

        int rowIdx = frame.Map.FindRowAtY(localPoint.Y + frame.ScrollOffset.Y);
        DisplayRowDescriptor row = frame.Map.GetRow(rowIdx);
        if (!HasFoldStartingAtLine(context.State, row.DocumentLine))
            return false;

        cursor = HandCursor;
        return true;
    }

    private static bool HasFoldStartingAtLine(EditorSessionState state, int docLine)
    {
        MarkerTree<FoldPayload> folds = state.Document.FoldRegions;
        if (folds.IsEmpty || (uint)docLine >= (uint)state.Text.LineCount)
            return false;

        Interval<ByteOffset> lineSpan = state.Text.GetLineSpan(docLine);
        ByteOffset end = docLine + 1 < state.Text.LineCount ? lineSpan.End + 1 : lineSpan.End;
        foreach (var (span, _) in folds.QueryOverlapping(new Interval<ByteOffset>(lineSpan.Start, end)))
        {
            if (state.Text.ToPosition(span.Start).Line == docLine &&
                state.Text.ToPosition(span.End).Line > docLine)
            {
                return true;
            }
        }

        return false;
    }
}
