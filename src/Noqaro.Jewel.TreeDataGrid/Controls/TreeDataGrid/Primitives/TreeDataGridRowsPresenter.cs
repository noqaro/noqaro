using System.Collections.Specialized;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using Noqaro.Jewel.Controls.Models;
using Noqaro.Jewel.Controls.Selection;

namespace Noqaro.Jewel.Controls.Primitives;

public class TreeDataGridRowsPresenter : TreeDataGridPresenterBase<ITreeDataGridRowModel>, IChildIndexProvider
{
    public static readonly DirectProperty<TreeDataGridRowsPresenter, TreeDataGridColumns?> ColumnsProperty =
        AvaloniaProperty.RegisterDirect<TreeDataGridRowsPresenter, TreeDataGridColumns?>(
            nameof(Columns),
            o => o.Columns,
            (o, v) => o.Columns = v);

    private TreeDataGridColumns? _columns;
    private ScrollViewer? _scrollViewer;

    public event EventHandler<ChildIndexChangedEventArgs>? ChildIndexChanged;

    public TreeDataGridColumns? Columns
    {
        get => _columns;
        set => SetAndRaise(ColumnsProperty, ref _columns, value);
    }

    protected override Orientation Orientation => Orientation.Vertical;

    public int GetChildIndex(ILogical child) => child is TreeDataGridRow row ? row.RowIndex : -1;

    public bool TryGetTotalCount(out int count)
    {
        count = Items?.Count ?? 0;
        return Items is not null;
    }

    protected override void RealizeElement(Control element, ITreeDataGridRowModel rowModel, int index)
    {
        var row = (TreeDataGridRow)element;
        row.Realize(ElementFactory, GetSelection(), Columns, Items as TreeDataGridRows, index);
        ChildIndexChanged?.Invoke(this, new ChildIndexChangedEventArgs(element, index));
    }

    protected override void UpdateElementIndex(Control element, int oldIndex, int newIndex)
    {
        ((TreeDataGridRow)element).UpdateIndex(newIndex);
        ChildIndexChanged?.Invoke(this, new ChildIndexChangedEventArgs(element, newIndex));
    }

    protected override void UnrealizeElement(Control element)
    {
        ((TreeDataGridRow)element).Unrealize();
        ChildIndexChanged?.Invoke(this, new ChildIndexChangedEventArgs(element, -1));
    }

    protected override void UnrealizeElementOnItemRemoved(Control element)
    {
        ((TreeDataGridRow)element).UnrealizeOnItemRemoved();
        ChildIndexChanged?.Invoke(this, new ChildIndexChangedEventArgs(element, -1));
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var result = base.MeasureOverride(availableSize);

        // 没有行时，宽度取列宽之和（仍然可以横向滚动看表头）。
        if (Columns is not null && (Items is null || Items.Count == 0))
            result = result.WithWidth(Columns.GetEstimatedWidth(availableSize.Width));

        return result;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        Columns?.CommitActualWidths();
        return base.ArrangeOverride(finalSize);
    }

    protected override void OnEffectiveViewportChanged(object? sender, EffectiveViewportChangedEventArgs e)
    {
        base.OnEffectiveViewportChanged(sender, e);

        if (_scrollViewer is null)
            Columns?.ViewportChanged(Viewport);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);

        // * 列按表格自身的滚动区域宽度分配，避免页面局部露出或横向滚动时被压缩。
        _scrollViewer = this.FindAncestorOfType<ScrollViewer>();

        if (_scrollViewer is not null)
        {
            _scrollViewer.PropertyChanged += OnScrollViewerPropertyChanged;
            Columns?.ViewportChanged(new Rect(_scrollViewer.Viewport));
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);

        if (_scrollViewer is not null)
        {
            _scrollViewer.PropertyChanged -= OnScrollViewerPropertyChanged;
            _scrollViewer = null;
        }
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        if (change.Property == ColumnsProperty)
        {
            var oldValue = change.GetOldValue<TreeDataGridColumns?>();
            var newValue = change.GetNewValue<TreeDataGridColumns?>();

            if (oldValue is not null)
                oldValue.LayoutInvalidated -= OnColumnLayoutInvalidated;

            if (newValue is not null)
            {
                newValue.LayoutInvalidated += OnColumnLayoutInvalidated;

                // 换了列集合：新的集合还没有收到视口，* 列无法分配。
                newValue.ViewportChanged(_scrollViewer is not null ? new Rect(_scrollViewer.Viewport) : Viewport);
            }
        }
        else if (change.Property == ItemsProperty)
        {
            if (change.GetOldValue<IReadOnlyList<ITreeDataGridRowModel>?>() is INotifyCollectionChanged oldIncc)
                oldIncc.CollectionChanged -= OnRowsCountChanged;

            if (change.GetNewValue<IReadOnlyList<ITreeDataGridRowModel>?>() is INotifyCollectionChanged newIncc)
                newIncc.CollectionChanged += OnRowsCountChanged;
        }

        base.OnPropertyChanged(change);
    }

    internal void UpdateSelection(ITreeDataGridSelectionInteraction? selection)
    {
        foreach (var element in RealizedElements)
        {
            if (element is TreeDataGridRow { RowIndex: >= 0 } row)
                row.UpdateSelection(selection);
        }
    }

    private void OnColumnLayoutInvalidated(object? sender, EventArgs e)
    {
        InvalidateMeasure();

        foreach (var element in RealizedElements)
        {
            if (element is TreeDataGridRow row)
                row.CellsPresenter?.InvalidateMeasure();
        }
    }

    private void OnScrollViewerPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == ScrollViewer.ViewportProperty)
            Columns?.ViewportChanged(new Rect(e.GetNewValue<Size>()));
    }

    private void OnRowsCountChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        // 行数变化时让 :nth-last-child 重新匹配（最后一行的底线画在行外）。
        if (e.Action != NotifyCollectionChangedAction.Move && e.Action != NotifyCollectionChangedAction.Replace)
            ChildIndexChanged?.Invoke(this, ChildIndexChangedEventArgs.TotalCountChanged);
    }

    private ITreeDataGridSelectionInteraction? GetSelection()
    {
        return this.FindAncestorOfType<TreeDataGrid>()?.SelectionInteraction;
    }
}
