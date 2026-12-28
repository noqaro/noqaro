using Avalonia;
using Avalonia.Controls;
using Avalonia.LogicalTree;

namespace Noqaro.Jewel.Controls.Primitives;

public class TreeDataGridColumnHeadersPresenter : TreeDataGridColumnarPresenterBase<TreeDataGridColumn>, IChildIndexProvider
{
    public event EventHandler<ChildIndexChangedEventArgs>? ChildIndexChanged;

    public int GetChildIndex(ILogical child)
    {
        return child is TreeDataGridColumnHeader { ColumnIndex: >= 0 } header && Columns is { } columns ?
            columns.Visible.ToVisibleIndex(header.ColumnIndex) :
            -1;
    }

    public bool TryGetTotalCount(out int count)
    {
        count = LayoutItems?.Count ?? 0;
        return LayoutItems is not null;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        Columns?.CommitActualWidths();
        return base.ArrangeOverride(finalSize);
    }

    protected override Size MeasureElement(int index, Control element, Size availableSize)
    {
        element.Measure(availableSize);
        return Columns!.CellMeasured(index, -1, element.DesiredSize);
    }

    protected override void RealizeElement(Control element, TreeDataGridColumn column, int index)
    {
        var columns = Columns!;
        ((TreeDataGridColumnHeader)element).Realize(columns, columns.Visible.ToColumnIndex(index));
        UpdateZIndex(element, index);
        ChildIndexChanged?.Invoke(this, new ChildIndexChangedEventArgs(element, index));
    }

    protected override void UpdateElementIndex(Control element, int oldIndex, int newIndex)
    {
        if (Columns is { } columns && newIndex < columns.Visible.Count)
            ((TreeDataGridColumnHeader)element).UpdateColumnIndex(columns.Visible.ToColumnIndex(newIndex));

        UpdateZIndex(element, newIndex);
        ChildIndexChanged?.Invoke(this, new ChildIndexChangedEventArgs(element, newIndex));
    }

    protected override void UnrealizeElement(Control element)
    {
        var header = (TreeDataGridColumnHeader)element;
        header.Unrealize();
        ChildIndexChanged?.Invoke(this, new ChildIndexChangedEventArgs(element, -1));
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        if (change.Property == ItemsProperty)
        {
            if (change.GetOldValue<IReadOnlyList<TreeDataGridColumn>?>() is TreeDataGridColumns oldColumns)
            {
                oldColumns.LayoutInvalidated -= OnColumnLayoutInvalidated;
                oldColumns.Visible.CollectionChanged -= OnVisibleColumnsChanged;
            }

            if (change.GetNewValue<IReadOnlyList<TreeDataGridColumn>?>() is TreeDataGridColumns newColumns)
            {
                newColumns.LayoutInvalidated += OnColumnLayoutInvalidated;
                newColumns.Visible.CollectionChanged += OnVisibleColumnsChanged;
            }
        }

        base.OnPropertyChanged(change);
    }

    private void OnColumnLayoutInvalidated(object? sender, EventArgs e) => InvalidateMeasure();

    private void OnVisibleColumnsChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        ChildIndexChanged?.Invoke(this, ChildIndexChangedEventArgs.TotalCountChanged);
    }
}
