using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;

namespace Noqaro.Jewel.Controls.Primitives;

public abstract class TreeDataGridColumnarPresenterBase<TItem> : TreeDataGridPresenterBase<TItem>
{
    protected TreeDataGridColumns? Columns => Items as TreeDataGridColumns;

    protected override Orientation Orientation => Orientation.Horizontal;

    protected override IReadOnlyList<TItem>? GetLayoutItems(IReadOnlyList<TItem>? items)
    {
        return items is TreeDataGridColumns columns && columns.Visible is IReadOnlyList<TItem> visible ? visible : items;
    }

    protected static void UpdateZIndex(Control element, int index) => element.ZIndex = -index;

    protected sealed override Size GetInitialConstraint(Control element, int index, Size availableSize)
    {
        var column = Columns!.Visible[index];
        var requiresAutoMeasure =
            column.Width.IsAuto ||
            column.MinWidth.IsAuto ||
            column.MaxWidth?.IsAuto == true ||
            double.IsNaN(column.ActualWidth);

        var widthConstraint = requiresAutoMeasure
            ? Math.Min(availableSize.Width, column.MaxActualWidth)
            : column.ActualWidth;

        return new Size(widthConstraint, availableSize.Height);
    }

    protected override bool ShouldRealizeBeyondViewport(int index)
    {
        return Columns is { } columns &&
            index < columns.Visible.Count &&
            columns.Visible[index] is { Width.IsAuto: true } column &&
            double.IsNaN(column.ActualWidth) &&
            columns.HasStarColumns;
    }

    protected override (int index, double position) GetOrEstimateAnchorElementForViewport(
        double viewportStart,
        double viewportEnd,
        int itemCount)
    {
        if (Columns?.GetColumnAt(viewportStart) is var (index, position) && index >= 0)
            return (index, position);

        return base.GetOrEstimateAnchorElementForViewport(viewportStart, viewportEnd, itemCount);
    }

    protected override double GetOrEstimateElementU(int index)
    {
        // 列的位置由列宽决定，不用按元素尺寸估算。
        return Columns?.GetColumnStart(index) ?? base.GetOrEstimateElementU(index);
    }

    protected sealed override bool NeedsFinalMeasurePass(int firstIndex, IReadOnlyList<Control?> elements)
    {
        var columns = Columns!;
        columns.CommitActualWidths();

        // 有元素测量时的宽度大于最终列宽：要按列宽再测量一次。
        for (var i = 0; i < elements.Count; i++)
        {
            if (elements[i] is { } e)
            {
                var previous = LayoutInformation.GetPreviousMeasureConstraint(e)!.Value;

                if (previous.Width > columns.Visible[i + firstIndex].ActualWidth)
                    return true;
            }
        }

        return false;
    }

    protected sealed override Size GetFinalConstraint(Control element, int index, Size availableSize)
    {
        var column = Columns!.Visible[index];
        return new Size(column.ActualWidth, double.PositiveInfinity);
    }

    protected sealed override double CalculateTotalSizeU(int itemCount, int lastIndex, double realizedEndU)
    {
        // 已实例化部分 + 其余列的宽度（还没布局过的列按已实例化列的平均宽度估算）。
        var visible = Columns?.Visible;

        if (visible is null)
            return base.CalculateTotalSizeU(itemCount, lastIndex, realizedEndU);

        var average = lastIndex >= 0 ? realizedEndU / (lastIndex + 1) : 0;
        var total = realizedEndU;

        for (var i = lastIndex + 1; i < visible.Count; ++i)
        {
            var w = visible[i].ActualWidth;
            total += double.IsNaN(w) ? average : w;
        }

        return total;
    }
}
