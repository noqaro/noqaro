using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Layout;
using Noqaro.Jewel.Controls.Utils;
using Noqaro.Jewel.Controls.Models;

namespace Noqaro.Jewel.Controls;

public abstract class TreeDataGridColumn : AvaloniaObject
{
    public static readonly StyledProperty<object?> HeaderProperty =
        AvaloniaProperty.Register<TreeDataGridColumn, object?>(nameof(Header));

    public static readonly StyledProperty<GridLength> WidthProperty =
        AvaloniaProperty.Register<TreeDataGridColumn, GridLength>(nameof(Width), GridLength.Auto);

    public static readonly StyledProperty<GridLength> MinWidthProperty =
        AvaloniaProperty.Register<TreeDataGridColumn, GridLength>(nameof(MinWidth), new GridLength(30, GridUnitType.Pixel));

    public static readonly StyledProperty<GridLength?> MaxWidthProperty =
        AvaloniaProperty.Register<TreeDataGridColumn, GridLength?>(nameof(MaxWidth));

    public static readonly DirectProperty<TreeDataGridColumn, double> ActualWidthProperty =
        AvaloniaProperty.RegisterDirect<TreeDataGridColumn, double>(nameof(ActualWidth), o => o.ActualWidth);

    public static readonly StyledProperty<bool> IsVisibleProperty =
        AvaloniaProperty.Register<TreeDataGridColumn, bool>(nameof(IsVisible), true);

    public static readonly StyledProperty<bool?> CanUserResizeProperty =
        AvaloniaProperty.Register<TreeDataGridColumn, bool?>(nameof(CanUserResize));

    public static readonly StyledProperty<bool?> CanUserSortProperty =
        AvaloniaProperty.Register<TreeDataGridColumn, bool?>(nameof(CanUserSort));

    public static readonly StyledProperty<bool?> AllowTriStateSortingProperty =
        AvaloniaProperty.Register<TreeDataGridColumn, bool?>(nameof(AllowTriStateSorting));

    public static readonly StyledProperty<Comparison<object?>?> CompareAscendingProperty =
        AvaloniaProperty.Register<TreeDataGridColumn, Comparison<object?>?>(nameof(CompareAscending));

    public static readonly StyledProperty<Comparison<object?>?> CompareDescendingProperty =
        AvaloniaProperty.Register<TreeDataGridColumn, Comparison<object?>?>(nameof(CompareDescending));

    public static readonly StyledProperty<ListSortDirection?> SortDirectionProperty =
        AvaloniaProperty.Register<TreeDataGridColumn, ListSortDirection?>(nameof(SortDirection));

    public static readonly StyledProperty<HorizontalAlignment> HorizontalContentAlignmentProperty =
        AvaloniaProperty.Register<TreeDataGridColumn, HorizontalAlignment>(nameof(HorizontalContentAlignment), HorizontalAlignment.Left);

    public static readonly StyledProperty<VerticalAlignment> VerticalContentAlignmentProperty =
        AvaloniaProperty.Register<TreeDataGridColumn, VerticalAlignment>(nameof(VerticalContentAlignment), VerticalAlignment.Center);

    public static readonly StyledProperty<object?> TagProperty =
        AvaloniaProperty.Register<TreeDataGridColumn, object?>(nameof(Tag));

    public static readonly StyledProperty<BeginEditGestures> BeginEditGesturesProperty =
        AvaloniaProperty.Register<TreeDataGridColumn, BeginEditGestures>(nameof(BeginEditGestures), BeginEditGestures.Default);

    private double _actualWidth = double.NaN;
    private double _autoWidth = double.NaN;
    private double _starWidth = double.NaN;
    private bool _starWidthWasConstrained;

    private protected TreeDataGridColumn()
    {
    }

    public object? Header
    {
        get => GetValue(HeaderProperty);
        set => SetValue(HeaderProperty, value);
    }

    public GridLength Width
    {
        get => GetValue(WidthProperty);
        set => SetValue(WidthProperty, value);
    }

    public GridLength MinWidth
    {
        get => GetValue(MinWidthProperty);
        set => SetValue(MinWidthProperty, value);
    }

    public GridLength? MaxWidth
    {
        get => GetValue(MaxWidthProperty);
        set => SetValue(MaxWidthProperty, value);
    }

    public double ActualWidth
    {
        get => _actualWidth;
        private set => SetAndRaise(ActualWidthProperty, ref _actualWidth, value);
    }

    public bool IsVisible
    {
        get => GetValue(IsVisibleProperty);
        set => SetValue(IsVisibleProperty, value);
    }

    public bool? CanUserResize
    {
        get => GetValue(CanUserResizeProperty);
        set => SetValue(CanUserResizeProperty, value);
    }

    public bool? CanUserSort
    {
        get => GetValue(CanUserSortProperty);
        set => SetValue(CanUserSortProperty, value);
    }

    public bool? AllowTriStateSorting
    {
        get => GetValue(AllowTriStateSortingProperty);
        set => SetValue(AllowTriStateSortingProperty, value);
    }

    public Comparison<object?>? CompareAscending
    {
        get => GetValue(CompareAscendingProperty);
        set => SetValue(CompareAscendingProperty, value);
    }

    public Comparison<object?>? CompareDescending
    {
        get => GetValue(CompareDescendingProperty);
        set => SetValue(CompareDescendingProperty, value);
    }

    public ListSortDirection? SortDirection
    {
        get => GetValue(SortDirectionProperty);
        set => SetValue(SortDirectionProperty, value);
    }

    public HorizontalAlignment HorizontalContentAlignment
    {
        get => GetValue(HorizontalContentAlignmentProperty);
        set => SetValue(HorizontalContentAlignmentProperty, value);
    }

    public VerticalAlignment VerticalContentAlignment
    {
        get => GetValue(VerticalContentAlignmentProperty);
        set => SetValue(VerticalContentAlignmentProperty, value);
    }

    public object? Tag
    {
        get => GetValue(TagProperty);
        set => SetValue(TagProperty, value);
    }

    public BeginEditGestures BeginEditGestures
    {
        get => GetValue(BeginEditGesturesProperty);
        set => SetValue(BeginEditGesturesProperty, value);
    }

    internal TreeDataGridColumns? Owner { get; set; }

    internal TreeDataGridHierarchicalExpanderColumn? ParentColumn { get; set; }

    internal virtual bool HasSortMeans => CompareAscending is not null || CompareDescending is not null;

    internal virtual bool CanEditCells => false;

    internal virtual BeginEditGestures EditGesturesForCells => BeginEditGestures;

    internal virtual BindingBase? SortBinding => null;

    internal virtual Comparison<object?>? GetComparison(ListSortDirection direction)
    {
        return direction == ListSortDirection.Ascending ? CompareAscending : CompareDescending;
    }

    internal double MinActualWidth => CoerceActualWidth(0);

    internal double MaxActualWidth => CoerceActualWidth(double.PositiveInfinity);

    internal bool StarWidthWasConstrained => _starWidthWasConstrained;

    internal double StarWidth => _starWidth;

    internal abstract ITreeDataGridCellModel CreateCell(ITreeDataGridRowModel row);

    internal double CellMeasured(double width, int rowIndex)
    {
        _autoWidth = Math.Max(NonNaN(_autoWidth), CoerceActualWidth(width));
        return Width.GridUnitType == GridUnitType.Auto || double.IsNaN(ActualWidth) ?
            _autoWidth : ActualWidth;
    }

    internal void CalculateStarWidth(double availableWidth, double totalStars)
    {
        if (!Width.IsStar)
            throw new InvalidOperationException("Attempt to calculate star width on a non-star column.");

        var width = availableWidth / totalStars * Width.Value;
        _starWidth = CoerceActualWidth(width);
        _starWidthWasConstrained = !MathUtilities.AreClose(_starWidth, width);
    }

    internal bool CommitActualWidth()
    {
        var width = Width.GridUnitType switch
        {
            GridUnitType.Auto => _autoWidth,
            GridUnitType.Pixel => CoerceActualWidth(Width.Value),
            GridUnitType.Star => _starWidth,
            _ => throw new NotSupportedException(),
        };

        var oldWidth = ActualWidth;
        ActualWidth = width;
        _starWidthWasConstrained = false;

        // 尚未显示过单元格的 Auto 列宽度为 NaN：两次均为 NaN 时不能算作变化，否则会触发无限重排。
        if (double.IsNaN(oldWidth) && double.IsNaN(ActualWidth))
            return false;

        return !MathUtilities.AreClose(oldWidth, ActualWidth);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == WidthProperty)
        {
            var width = change.GetNewValue<GridLength>();

            if (width.IsAbsolute)
                ActualWidth = CoerceActualWidth(width.Value);
        }

        if (change.Property != ActualWidthProperty)
        {
            Owner?.OnColumnPropertyChanged(this, change);
            ParentColumn?.OnInnerColumnPropertyChanged(this, change);
        }
    }

    internal virtual bool AffectsCells(AvaloniaProperty property)
    {
        return property == HorizontalContentAlignmentProperty ||
            property == VerticalContentAlignmentProperty ||
            property == BeginEditGesturesProperty;
    }

    private double CoerceActualWidth(double width)
    {
        width = MinWidth.GridUnitType switch
        {
            GridUnitType.Auto => Math.Max(width, NonNaN(_autoWidth)),
            GridUnitType.Pixel => Math.Max(width, MinWidth.Value),
            _ => width,
        };

        return MaxWidth?.GridUnitType switch
        {
            GridUnitType.Auto when !double.IsNaN(_autoWidth) => Math.Min(width, _autoWidth),
            GridUnitType.Pixel => Math.Min(width, MaxWidth.Value.Value),
            _ => width,
        };
    }

    private static double NonNaN(double v) => double.IsNaN(v) ? 0 : v;
}
