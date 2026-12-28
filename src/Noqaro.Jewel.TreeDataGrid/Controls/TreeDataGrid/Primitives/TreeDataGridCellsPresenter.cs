using Avalonia;
using Avalonia.Controls;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using Noqaro.Jewel.Controls.Selection;

namespace Noqaro.Jewel.Controls.Primitives;

public class TreeDataGridCellsPresenter : TreeDataGridColumnarPresenterBase<TreeDataGridColumn>, IChildIndexProvider
{
    public static readonly DirectProperty<TreeDataGridCellsPresenter, TreeDataGridRows?> RowsProperty =
        AvaloniaProperty.RegisterDirect<TreeDataGridCellsPresenter, TreeDataGridRows?>(
            nameof(Rows),
            o => o.Rows,
            (o, v) => o.Rows = v);

    public static readonly AttachedProperty<TreeDataGridGridLinesVisibility> GridLinesVisibilityProperty =
        AvaloniaProperty.RegisterAttached<TreeDataGridCellsPresenter, Control, TreeDataGridGridLinesVisibility>(
            nameof(GridLinesVisibility),
            inherits: true);

    private TreeDataGridRows? _rows;

    public event EventHandler<ChildIndexChangedEventArgs>? ChildIndexChanged;

    public TreeDataGridRows? Rows
    {
        get => _rows;
        set => SetAndRaise(RowsProperty, ref _rows, value);
    }

    public int RowIndex { get; private set; } = -1;

    public TreeDataGridGridLinesVisibility GridLinesVisibility
    {
        get => GetValue(GridLinesVisibilityProperty);
        set => SetValue(GridLinesVisibilityProperty, value);
    }

    public static TreeDataGridGridLinesVisibility GetGridLinesVisibility(Control element) => element.GetValue(GridLinesVisibilityProperty);

    public static void SetGridLinesVisibility(Control element, TreeDataGridGridLinesVisibility value) => element.SetValue(GridLinesVisibilityProperty, value);

    public void Realize(int index)
    {
        if (RowIndex != -1)
            throw new InvalidOperationException("Row is already realized.");

        RowIndex = index;
        InvalidateMeasure();
    }

    public void Unrealize()
    {
        if (RowIndex == -1)
            throw new InvalidOperationException("Row is not realized.");

        RowIndex = -1;
        RecycleAllElements();
    }

    public void UpdateRowIndex(int index)
    {
        if (index < 0 || Rows is null || index >= Rows.Count)
            throw new ArgumentOutOfRangeException(nameof(index));

        if (RowIndex == -1)
            throw new InvalidOperationException("Row is not realized.");

        RowIndex = index;

        foreach (var element in RealizedElements)
        {
            if (element is TreeDataGridCell { RowIndex: >= 0, ColumnIndex: >= 0 } cell)
                cell.UpdateRowIndex(index);
        }
    }

    public int GetChildIndex(ILogical child)
    {
        return child is TreeDataGridCell { ColumnIndex: >= 0 } cell && Columns is { } columns ?
            columns.Visible.ToVisibleIndex(cell.ColumnIndex) :
            -1;
    }

    public bool TryGetTotalCount(out int count)
    {
        count = LayoutItems?.Count ?? 0;
        return LayoutItems is not null;
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        return RowIndex == -1 ? default : base.MeasureOverride(availableSize);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var result = base.ArrangeOverride(finalSize);

        // 按单元格选择时选区画在行上，列宽、列的显示隐藏变了要重画。
        (TemplatedParent as TreeDataGridRow)?.OnCellsArranged();
        return result;
    }

    protected override Size MeasureElement(int index, Control element, Size availableSize)
    {
        element.Measure(availableSize);
        return Columns!.CellMeasured(index, RowIndex, element.DesiredSize);
    }

    protected override Control GetElementFromFactory(TreeDataGridColumn column, int index)
    {
        var model = _rows!.RealizeCell(column, RowIndex);
        var cell = (TreeDataGridCell)GetElementFromFactory(model, index, this);
        cell.Realize(ElementFactory!, GetSelection(), model, Columns!.Visible.ToColumnIndex(index), RowIndex);
        return cell;
    }

    protected override void RealizeElement(Control element, TreeDataGridColumn column, int index)
    {
        var cell = (TreeDataGridCell)element;
        var columnIndex = Columns!.Visible.ToColumnIndex(index);
        UpdateZIndex(element, index);

        if (cell.ColumnIndex == columnIndex && cell.RowIndex == RowIndex)
        {
            ChildIndexChanged?.Invoke(this, new ChildIndexChangedEventArgs(element, index));
        }
        else if (cell.ColumnIndex == -1 && cell.RowIndex == -1)
        {
            var model = _rows!.RealizeCell(column, RowIndex);
            cell.Realize(ElementFactory!, GetSelection(), model, columnIndex, RowIndex);
            ChildIndexChanged?.Invoke(this, new ChildIndexChangedEventArgs(element, index));
        }
        else
        {
            throw new InvalidOperationException("Cell already realized");
        }
    }

    protected override void UnrealizeElement(Control element)
    {
        var cell = (TreeDataGridCell)element;

        if (cell.Model is { } model)
            TreeDataGridRows.UnrealizeCell(model);

        cell.Unrealize();
        ChildIndexChanged?.Invoke(this, new ChildIndexChangedEventArgs(element, -1));
    }

    protected override void UpdateElementIndex(Control element, int oldIndex, int newIndex)
    {
        UpdateZIndex(element, newIndex);
        ChildIndexChanged?.Invoke(this, new ChildIndexChangedEventArgs(element, newIndex));
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == BackgroundProperty)
            InvalidateVisual();
    }

    internal void UpdateSelection(ITreeDataGridSelectionInteraction? selection)
    {
        foreach (var element in RealizedElements)
        {
            if (element is TreeDataGridCell { RowIndex: >= 0, ColumnIndex: >= 0 } cell)
                cell.UpdateSelection(selection);
        }
    }

    internal void UnrealizeOnRowRemoved()
    {
        if (RowIndex == -1)
            throw new InvalidOperationException("Row is not realized.");

        RowIndex = -1;
        RecycleAllElementsOnItemRemoved();
    }

    private ITreeDataGridSelectionInteraction? GetSelection()
    {
        return this.FindAncestorOfType<TreeDataGrid>()?.SelectionInteraction;
    }
}
