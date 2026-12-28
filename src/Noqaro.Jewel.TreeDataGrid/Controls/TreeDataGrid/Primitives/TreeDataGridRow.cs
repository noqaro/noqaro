using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Metadata;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Noqaro.Jewel.Controls.Selection;

namespace Noqaro.Jewel.Controls.Primitives;

[TemplatePart("PART_CellsPresenter", typeof(TreeDataGridCellsPresenter))]
[PseudoClasses(":selected", ":pressed", ":focus-visible-within", ":cell-selection")]
public class TreeDataGridRow : TemplatedControl
{
    public static readonly DirectProperty<TreeDataGridRow, TreeDataGridColumns?> ColumnsProperty =
        AvaloniaProperty.RegisterDirect<TreeDataGridRow, TreeDataGridColumns?>(
            nameof(Columns),
            o => o.Columns);

    public static readonly DirectProperty<TreeDataGridRow, TreeDataGridElementFactory?> ElementFactoryProperty =
        AvaloniaProperty.RegisterDirect<TreeDataGridRow, TreeDataGridElementFactory?>(
            nameof(ElementFactory),
            o => o.ElementFactory,
            (o, v) => o.ElementFactory = v);

    public static readonly DirectProperty<TreeDataGridRow, bool> IsSelectedProperty =
        AvaloniaProperty.RegisterDirect<TreeDataGridRow, bool>(
            nameof(IsSelected),
            o => o.IsSelected);

    public static readonly DirectProperty<TreeDataGridRow, TreeDataGridRows?> RowsProperty =
        AvaloniaProperty.RegisterDirect<TreeDataGridRow, TreeDataGridRows?>(
            nameof(Rows),
            o => o.Rows);

    private TreeDataGridColumns? _columns;
    private TreeDataGridElementFactory? _elementFactory;
    private bool _isSelected;
    private TreeDataGridRows? _rows;
    private TreeDataGrid? _treeDataGrid;
    private ITreeDataGridSelectionInteraction? _selection;
    private bool _isCellSelectionMode;
    private readonly List<TreeDataGridCellSelectionOverlay> _overlays = new();

    public TreeDataGridColumns? Columns
    {
        get => _columns;
        private set => SetAndRaise(ColumnsProperty, ref _columns, value);
    }

    public TreeDataGridElementFactory? ElementFactory
    {
        get => _elementFactory;
        set => SetAndRaise(ElementFactoryProperty, ref _elementFactory, value);
    }

    public bool IsSelected
    {
        get => _isSelected;
        private set => SetAndRaise(IsSelectedProperty, ref _isSelected, value);
    }

    public object? Model => DataContext;

    public TreeDataGridRows? Rows
    {
        get => _rows;
        private set => SetAndRaise(RowsProperty, ref _rows, value);
    }

    public TreeDataGridCellsPresenter? CellsPresenter { get; private set; }

    public int RowIndex { get; private set; } = -1;

    public void Realize(
        TreeDataGridElementFactory? elementFactory,
        ITreeDataGridSelectionInteraction? selection,
        TreeDataGridColumns? columns,
        TreeDataGridRows? rows,
        int rowIndex)
    {
        ElementFactory = elementFactory;
        Columns = columns;
        Rows = rows;
        DataContext = rows?[rowIndex].Model;
        RowIndex = rowIndex;
        UpdateSelection(selection);
        CellsPresenter?.Realize(rowIndex);
        _treeDataGrid?.RaiseRowPrepared(this, RowIndex);
    }

    public Control? TryGetCell(int columnIndex)
    {
        if (Columns is not { } columns || CellsPresenter is not { } presenter)
            return null;

        var visibleIndex = columns.Visible.ToVisibleIndex(columnIndex);
        return visibleIndex >= 0 ? presenter.TryGetElement(visibleIndex) : null;
    }

    public void UpdateIndex(int index)
    {
        if (RowIndex == -1)
            throw new InvalidOperationException("Row is not realized.");

        RowIndex = index;
        CellsPresenter?.UpdateRowIndex(index);
        InvalidateCellOverlays();
    }

    public void Unrealize()
    {
        _treeDataGrid?.RaiseRowClearing(this, RowIndex);
        RowIndex = -1;
        DataContext = null;
        IsSelected = false;
        PseudoClasses.Set(":pressed", false);
        CellsPresenter?.Unrealize();
    }

    public void UnrealizeOnItemRemoved()
    {
        _treeDataGrid?.RaiseRowClearing(this, RowIndex);
        RowIndex = -1;
        DataContext = null;
        IsSelected = false;
        CellsPresenter?.UnrealizeOnRowRemoved();
    }

    protected override void OnAttachedToLogicalTree(LogicalTreeAttachmentEventArgs e)
    {
        _treeDataGrid = this.FindLogicalAncestorOfType<TreeDataGrid>();
        base.OnAttachedToLogicalTree(e);
    }

    protected override void OnDetachedFromLogicalTree(LogicalTreeAttachmentEventArgs e)
    {
        _treeDataGrid = null;
        base.OnDetachedFromLogicalTree(e);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);

        // 行可能在加入可视树之前就绑定了：这时在这里补发 RowPrepared。
        if (_treeDataGrid is not null && RowIndex >= 0)
            _treeDataGrid.RaiseRowPrepared(this, RowIndex);
    }

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        base.OnApplyTemplate(e);
        CellsPresenter = e.NameScope.Find<TreeDataGridCellsPresenter>("PART_CellsPresenter");

        if (RowIndex >= 0)
            CellsPresenter?.Realize(RowIndex);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);

        // 同 TableView 的行：左键按住时显示按下色（模板列里的按钮等控件自己处理了按下时不显示）。
        if (!e.Handled && e.GetCurrentPoint(this).Properties.PointerUpdateKind == PointerUpdateKind.LeftButtonPressed)
            PseudoClasses.Set(":pressed", true);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        PseudoClasses.Set(":pressed", false);
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        PseudoClasses.Set(":pressed", false);
    }

    protected override void OnGotFocus(FocusChangedEventArgs e)
    {
        base.OnGotFocus(e);

        // 行内的元素经键盘（Tab、方向键）获得焦点时显示焦点环，同 :focus-visible 的判定。
        PseudoClasses.Set(
            ":focus-visible-within",
            e.NavigationMethod is NavigationMethod.Tab or NavigationMethod.Directional);
        InvalidateCellOverlays();
    }

    protected override void OnLostFocus(FocusChangedEventArgs e)
    {
        base.OnLostFocus(e);
        PseudoClasses.Set(":focus-visible-within", false);
        InvalidateCellOverlays();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        if (change.Property == IsSelectedProperty)
            PseudoClasses.Set(":selected", IsSelected);
        else if (change.Property == IsKeyboardFocusWithinProperty && !change.GetNewValue<bool>())
            PseudoClasses.Set(":focus-visible-within", false);

        base.OnPropertyChanged(change);
    }

    internal ITreeDataGridSelectionInteraction? SelectionInteraction => _selection;

    internal bool IsCellSelectionMode => _isCellSelectionMode;

    internal void UpdateSelection(ITreeDataGridSelectionInteraction? selection)
    {
        _selection = selection;
        IsSelected = selection?.IsRowSelected(RowIndex) ?? false;
        CellsPresenter?.UpdateSelection(selection);

        var cellMode = selection is TreeDataGridSelectionModel { IsCellSelectionModel: true };

        if (cellMode != _isCellSelectionMode)
        {
            _isCellSelectionMode = cellMode;
            PseudoClasses.Set(":cell-selection", cellMode);

            if (!cellMode)
                ClearValue(ZIndexProperty);
        }

        if (cellMode)
        {
            // 有选中单元格的行叠在上面：选区的上边画在上一行的底线上（同按行选择时选中行的 ZIndex）。
            SetValue(ZIndexProperty, HasSelectedCells() ? 1 : 0);
        }

        InvalidateCellOverlays();
    }

    internal void OnCellsArranged()
    {
        if (_isCellSelectionMode)
            InvalidateCellOverlays();
    }

    internal void RegisterOverlay(TreeDataGridCellSelectionOverlay overlay)
    {
        if (!_overlays.Contains(overlay))
            _overlays.Add(overlay);
    }

    internal void UnregisterOverlay(TreeDataGridCellSelectionOverlay overlay) => _overlays.Remove(overlay);

    private void InvalidateCellOverlays()
    {
        foreach (var overlay in _overlays)
            overlay.InvalidateVisual();
    }

    private bool HasSelectedCells()
    {
        if (_selection is null || RowIndex < 0 || Columns is not { } columns)
            return false;

        var visible = columns.Visible;

        for (var i = 0; i < visible.Count; ++i)
        {
            if (_selection.IsCellSelected(visible.ToColumnIndex(i), RowIndex))
                return true;
        }

        return false;
    }
}
