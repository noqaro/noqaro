using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Metadata;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Noqaro.Jewel.Controls.Utils;

namespace Noqaro.Jewel.Controls.Primitives;

[TemplatePart("PART_Resizer", typeof(Thumb))]
[PseudoClasses(":resizable", ":sortable")]
public class TreeDataGridColumnHeader : Button
{
    public static readonly DirectProperty<TreeDataGridColumnHeader, bool> CanUserResizeProperty =
        AvaloniaProperty.RegisterDirect<TreeDataGridColumnHeader, bool>(
            nameof(CanUserResize),
            x => x.CanUserResize);

    public static readonly DirectProperty<TreeDataGridColumnHeader, object?> HeaderProperty =
        AvaloniaProperty.RegisterDirect<TreeDataGridColumnHeader, object?>(
            nameof(Header),
            o => o.Header);

    public static readonly DirectProperty<TreeDataGridColumnHeader, ListSortDirection?> SortDirectionProperty =
        AvaloniaProperty.RegisterDirect<TreeDataGridColumnHeader, ListSortDirection?>(
            nameof(SortDirection),
            o => o.SortDirection);

    private bool _canUserResize;
    private object? _header;
    private TreeDataGridColumn? _model;
    private ListSortDirection? _sortDirection;
    private TreeDataGrid? _owner;
    private Thumb? _resizer;

    public bool CanUserResize
    {
        get => _canUserResize;
        private set => SetAndRaise(CanUserResizeProperty, ref _canUserResize, value);
    }

    public int ColumnIndex { get; private set; } = -1;

    public object? Header
    {
        get => _header;
        private set => SetAndRaise(HeaderProperty, ref _header, value);
    }

    public ListSortDirection? SortDirection
    {
        get => _sortDirection;
        private set => SetAndRaise(SortDirectionProperty, ref _sortDirection, value);
    }

    public void Realize(TreeDataGridColumns columns, int columnIndex)
    {
        if (_model is not null)
            throw new InvalidOperationException("Column header is already realized.");

        _model = columns[columnIndex];
        ColumnIndex = columnIndex;
        _model.PropertyChanged += OnModelPropertyChanged;
        UpdatePropertiesFromModel();
    }

    public void UpdateColumnIndex(int columnIndex)
    {
        ColumnIndex = columnIndex;
    }

    public void Unrealize()
    {
        if (_model is not null)
            _model.PropertyChanged -= OnModelPropertyChanged;

        _model = null;
        ColumnIndex = -1;
        UpdatePropertiesFromModel();
    }

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        if (_resizer is not null)
        {
            _resizer.DragDelta -= ResizerDragDelta;
            _resizer.DoubleTapped -= ResizerDoubleTapped;
        }

        base.OnApplyTemplate(e);
        _resizer = e.NameScope.Find<Thumb>("PART_Resizer");

        if (_resizer is not null)
        {
            _resizer.DragDelta += ResizerDragDelta;
            _resizer.DoubleTapped += ResizerDoubleTapped;
        }
    }

    protected override void OnAttachedToLogicalTree(LogicalTreeAttachmentEventArgs e)
    {
        base.OnAttachedToLogicalTree(e);
        SetOwner(this.FindLogicalAncestorOfType<TreeDataGrid>());
    }

    protected override void OnDetachedFromLogicalTree(LogicalTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromLogicalTree(e);
        SetOwner(null);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        // DPI 缩放下文字有时被截断，宽度多留 1 像素。
        return base.MeasureOverride(availableSize).Inflate(new Thickness(1, 0));
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        if (change.Property == CanUserResizeProperty)
            PseudoClasses.Set(":resizable", change.GetNewValue<bool>());

        base.OnPropertyChanged(change);
    }

    private void SetOwner(TreeDataGrid? owner)
    {
        if (_owner == owner)
            return;

        if (_owner is not null)
            _owner.PropertyChanged -= OnOwnerPropertyChanged;

        _owner = owner;

        if (_owner is not null)
            _owner.PropertyChanged += OnOwnerPropertyChanged;

        UpdatePropertiesFromModel();
    }

    private void OnModelPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == TreeDataGridColumn.CanUserResizeProperty ||
            e.Property == TreeDataGridColumn.CanUserSortProperty ||
            e.Property == TreeDataGridColumn.HeaderProperty ||
            e.Property == TreeDataGridColumn.SortDirectionProperty ||
            e.Property == TreeDataGridColumn.HorizontalContentAlignmentProperty ||
            e.Property == TreeDataGridColumn.CompareAscendingProperty ||
            e.Property == TreeDataGridColumn.CompareDescendingProperty ||
            e.Property == TreeDataGridBoundColumn.BindingProperty)
        {
            UpdatePropertiesFromModel();
        }
    }

    private void OnOwnerPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == TreeDataGrid.CanUserResizeColumnsProperty ||
            e.Property == TreeDataGrid.CanUserSortColumnsProperty ||
            e.Property == TreeDataGrid.SourceProperty)
        {
            UpdatePropertiesFromModel();
        }
    }

    private void ResizerDragDelta(object? sender, VectorEventArgs e)
    {
        if (_model is null || !CanUserResize || MathUtilities.IsZero(e.Vector.X))
            return;

        var pixelWidth = _model.Width.IsAbsolute ? _model.Width.Value : Bounds.Width;

        if (double.IsNaN(pixelWidth) || double.IsInfinity(pixelWidth) || pixelWidth + e.Vector.X < 0)
            return;

        _model.Width = new GridLength(pixelWidth + e.Vector.X, GridUnitType.Pixel);
    }

    private void ResizerDoubleTapped(object? sender, RoutedEventArgs e)
    {
        if (_model is not null && CanUserResize)
        {
            _model.Width = GridLength.Auto;
            e.Handled = true;
        }
    }

    private void UpdatePropertiesFromModel()
    {
        CanUserResize = _model?.CanUserResize ?? _owner?.EffectiveCanUserResizeColumns ?? false;
        Header = _model?.Header;
        SortDirection = _model?.SortDirection;
        HorizontalContentAlignment = _model?.HorizontalContentAlignment ?? Avalonia.Layout.HorizontalAlignment.Left;

        var canSort = _model is not null &&
            (_model.CanUserSort ?? _owner?.EffectiveCanUserSortColumns ?? false) &&
            _model.HasSortMeans;
        PseudoClasses.Set(":sortable", canSort);
    }
}
