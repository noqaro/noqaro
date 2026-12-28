using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace Noqaro.Jewel.Controls.Primitives;

public class TreeDataGridCellSelectionOverlay : Control
{
    public static readonly StyledProperty<IBrush?> FillProperty =
        AvaloniaProperty.Register<TreeDataGridCellSelectionOverlay, IBrush?>(nameof(Fill));

    public static readonly StyledProperty<IBrush?> StrokeProperty =
        AvaloniaProperty.Register<TreeDataGridCellSelectionOverlay, IBrush?>(nameof(Stroke));

    public static readonly StyledProperty<IBrush?> FocusStrokeProperty =
        AvaloniaProperty.Register<TreeDataGridCellSelectionOverlay, IBrush?>(nameof(FocusStroke));

    private TreeDataGridRow? _row;

    static TreeDataGridCellSelectionOverlay()
    {
        AffectsRender<TreeDataGridCellSelectionOverlay>(FillProperty, StrokeProperty, FocusStrokeProperty);
        IsHitTestVisibleProperty.OverrideDefaultValue<TreeDataGridCellSelectionOverlay>(false);
        ClipToBoundsProperty.OverrideDefaultValue<TreeDataGridCellSelectionOverlay>(false);
    }

    public IBrush? Fill
    {
        get => GetValue(FillProperty);
        set => SetValue(FillProperty, value);
    }

    public IBrush? Stroke
    {
        get => GetValue(StrokeProperty);
        set => SetValue(StrokeProperty, value);
    }

    public IBrush? FocusStroke
    {
        get => GetValue(FocusStrokeProperty);
        set => SetValue(FocusStrokeProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        if (_row is not { IsCellSelectionMode: true, RowIndex: >= 0, Columns: { } columns } row ||
            row.SelectionInteraction is not { } selection)
        {
            return;
        }

        var scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        var line = Math.Max(1, Math.Round(scale)) / scale;
        var width = Bounds.Width;
        var height = Bounds.Height;
        var rowIndex = row.RowIndex;
        var editing = GetEditingCellRect(row);
        var fill = Fill;
        var stroke = Stroke;

        if (fill is not null || stroke is not null)
        {
            if (editing is { } e && stroke is not null)
            {
                using (context.PushGeometryClip(ExcludeRect(e, width, height, line)))
                    DrawSegments();
            }
            else
            {
                DrawSegments();
            }
        }

        void DrawSegments()
        {
            var visible = columns.Visible;
            var x = 0.0;
            var segmentStart = -1.0;
            var segmentColumn = -1;

            for (var i = 0; i <= visible.Count; ++i)
            {
                var selected = false;
                var columnIndex = -1;
                var columnWidth = 0.0;

                if (i < visible.Count)
                {
                    columnIndex = visible.ToColumnIndex(i);
                    columnWidth = columns[columnIndex].ActualWidth is var w && double.IsFinite(w) ? w : 0;
                    selected = selection.IsCellSelected(columnIndex, rowIndex);
                }

                if (selected && segmentStart < 0)
                {
                    segmentStart = x;
                    segmentColumn = columnIndex;
                }
                else if (!selected && segmentStart >= 0)
                {
                    DrawSegment(context, selection, rowIndex, segmentColumn, Snap(segmentStart, scale), Snap(x, scale), width, height, line, fill, stroke);
                    segmentStart = -1;
                }

                x += columnWidth;
            }
        }

        if (FocusStroke is { } focusStroke && GetFocusedCellRect(row) is { } focus)
        {
            var thickness = Math.Max(1, Math.Round(2 * scale)) / scale;
            var r = new Rect(Snap(focus.X, scale), 0, Snap(focus.Right, scale) - Snap(focus.X, scale), height);
            DrawFrame(context, focusStroke, r, thickness);
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _row = TemplatedParent as TreeDataGridRow;
        _row?.RegisterOverlay(this);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _row?.UnregisterOverlay(this);
        _row = null;
        base.OnDetachedFromVisualTree(e);
    }

    private static void DrawSegment(
        DrawingContext context,
        Selection.ITreeDataGridSelectionInteraction selection,
        int rowIndex,
        int firstColumn,
        double x0,
        double x1,
        double width,
        double height,
        double line,
        IBrush? fill,
        IBrush? stroke)
    {
        if (fill is not null)
            context.FillRectangle(fill, new Rect(x0, 0, x1 - x0, height));

        if (stroke is null)
            return;

        // 选区是“列 × 行”的矩形：同一段的上一行 / 下一行是否选中，看这一段的第一列即可。
        var topExposed = rowIndex == 0 || !selection.IsCellSelected(firstColumn, rowIndex - 1);
        var bottomExposed = !selection.IsCellSelected(firstColumn, rowIndex + 1);

        // 上边画在上一行的底线上（第一行画在行内，上方是表头底线）；右边画在本列的列线上（最后一列撑满时画在行内）。
        var top = !topExposed ? 0 : rowIndex == 0 ? 0 : -line;
        var right = x1 + line > width + 0.01 ? x1 : x1 + line;

        context.FillRectangle(stroke, new Rect(x0, top, line, height - top));
        context.FillRectangle(stroke, new Rect(right - line, top, line, height - top));

        if (topExposed)
            context.FillRectangle(stroke, new Rect(x0, top, right - x0, line));

        if (bottomExposed)
            context.FillRectangle(stroke, new Rect(x0, height - line, right - x0, line));
    }

    private static void DrawFrame(DrawingContext context, IBrush brush, Rect r, double t)
    {
        context.FillRectangle(brush, new Rect(r.X, r.Y, r.Width, t));
        context.FillRectangle(brush, new Rect(r.X, r.Bottom - t, r.Width, t));
        context.FillRectangle(brush, new Rect(r.X, r.Y + t, t, r.Height - 2 * t));
        context.FillRectangle(brush, new Rect(r.Right - t, r.Y + t, t, r.Height - 2 * t));
    }

    private static Geometry ExcludeRect(Rect editing, double width, double height, double line)
    {
        var group = new GeometryGroup { FillRule = FillRule.EvenOdd };
        group.Children.Add(new RectangleGeometry(new Rect(-line * 2, -line * 2, width + line * 4, height + line * 4)));
        group.Children.Add(new RectangleGeometry(editing));
        return group;
    }

    private static Rect? GetEditingCellRect(TreeDataGridRow row)
    {
        if (row.CellsPresenter is not { } cells)
            return null;

        foreach (var element in cells.GetRealizedElements())
        {
            if (element is TreeDataGridCell { IsEditing: true } cell && cell.TranslatePoint(default, row) is { } origin)
                return new Rect(origin, cell.Bounds.Size);
        }

        return null;
    }

    private static Rect? GetFocusedCellRect(TreeDataGridRow row)
    {
        if (!row.Classes.Contains(":focus-visible-within") ||
            TopLevel.GetTopLevel(row)?.FocusManager?.GetFocusedElement() is not Visual focused ||
            focused.FindAncestorOfType<TreeDataGridCell>(includeSelf: true) is not { } cell)
        {
            return null;
        }

        cell = cell.OwnerCell ?? cell;

        if (cell.IsEditing || cell.FindAncestorOfType<TreeDataGridRow>() != row || cell.TranslatePoint(default, row) is not { } origin)
            return null;

        return new Rect(origin, cell.Bounds.Size);
    }

    private static double Snap(double value, double scale) => Math.Round(value * scale) / scale;
}
