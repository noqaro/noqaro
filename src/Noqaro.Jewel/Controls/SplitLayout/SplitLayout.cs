using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Metadata;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Noqaro.Jewel.Primitives;

namespace Noqaro.Jewel.Controls;

[TemplatePart("PART_LayoutGrid", typeof(Grid))]
[TemplatePart("PART_First", typeof(ContentPresenter))]
[TemplatePart("PART_Splitter", typeof(SplitterBar))]
[TemplatePart("PART_Second", typeof(ContentPresenter))]
[PseudoClasses(":horizontal", ":vertical")]
public class SplitLayout : TemplatedControl
{
    public static readonly StyledProperty<object?> FirstProperty =
        AvaloniaProperty.Register<SplitLayout, object?>(nameof(First));

    public static readonly StyledProperty<object?> SecondProperty =
        AvaloniaProperty.Register<SplitLayout, object?>(nameof(Second));

    public static readonly StyledProperty<bool> IsFirstVisibleProperty =
        AvaloniaProperty.Register<SplitLayout, bool>(nameof(IsFirstVisible), defaultValue: true);

    public static readonly StyledProperty<bool> IsSecondVisibleProperty =
        AvaloniaProperty.Register<SplitLayout, bool>(nameof(IsSecondVisible), defaultValue: true);

    public static readonly StyledProperty<Orientation> OrientationProperty =
        AvaloniaProperty.Register<SplitLayout, Orientation>(nameof(Orientation), Orientation.Horizontal);

    public static readonly StyledProperty<double> SplitFractionProperty =
        AvaloniaProperty.Register<SplitLayout, double>(
            nameof(SplitFraction),
            defaultValue: 0.5,
            coerce: static (_, v) => Math.Clamp(v, 0.05, 0.95));

    public static readonly StyledProperty<double> MinFirstSizeProperty =
        AvaloniaProperty.Register<SplitLayout, double>(nameof(MinFirstSize), 40.0);

    public static readonly StyledProperty<double> MinSecondSizeProperty =
        AvaloniaProperty.Register<SplitLayout, double>(nameof(MinSecondSize), 40.0);

    private Grid? _layoutGrid;
    private SplitterBar? _splitter;

    static SplitLayout()
    {
        IsFirstVisibleProperty.Changed.AddClassHandler<SplitLayout>((s, _) => s.ApplyGridDefinitions());
        IsSecondVisibleProperty.Changed.AddClassHandler<SplitLayout>((s, _) => s.ApplyGridDefinitions());
        OrientationProperty.Changed.AddClassHandler<SplitLayout>((s, _) => s.ApplyGridDefinitions());
        SplitFractionProperty.Changed.AddClassHandler<SplitLayout>((s, _) => s.ApplyGridDefinitions());
        MinFirstSizeProperty.Changed.AddClassHandler<SplitLayout>((s, _) => s.ApplyGridDefinitions());
        MinSecondSizeProperty.Changed.AddClassHandler<SplitLayout>((s, _) => s.ApplyGridDefinitions());
    }

    public object? First
    {
        get => GetValue(FirstProperty);
        set => SetValue(FirstProperty, value);
    }

    public object? Second
    {
        get => GetValue(SecondProperty);
        set => SetValue(SecondProperty, value);
    }

    public bool IsFirstVisible
    {
        get => GetValue(IsFirstVisibleProperty);
        set => SetValue(IsFirstVisibleProperty, value);
    }

    public bool IsSecondVisible
    {
        get => GetValue(IsSecondVisibleProperty);
        set => SetValue(IsSecondVisibleProperty, value);
    }

    public Orientation Orientation
    {
        get => GetValue(OrientationProperty);
        set => SetValue(OrientationProperty, value);
    }

    public double SplitFraction
    {
        get => GetValue(SplitFractionProperty);
        set => SetValue(SplitFractionProperty, value);
    }

    public double MinFirstSize
    {
        get => GetValue(MinFirstSizeProperty);
        set => SetValue(MinFirstSizeProperty, value);
    }

    public double MinSecondSize
    {
        get => GetValue(MinSecondSizeProperty);
        set => SetValue(MinSecondSizeProperty, value);
    }

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        if (_splitter is not null)
        {
            _splitter.DragDelta -= OnSplitterDragDelta;
        }

        base.OnApplyTemplate(e);
        _layoutGrid = e.NameScope.Find<Grid>("PART_LayoutGrid");
        _splitter = e.NameScope.Find<SplitterBar>("PART_Splitter");
        if (_splitter is not null)
        {
            _splitter.DragDelta += OnSplitterDragDelta;
        }

        ApplyGridDefinitions();
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var isHorizontal = Orientation == Orientation.Horizontal;
        var axisAvailable = isHorizontal ? availableSize.Width : availableSize.Height;
        ApplyEffectiveMinSizes(axisAvailable);
        return base.MeasureOverride(availableSize);
    }

    private void OnSplitterDragDelta(object? sender, VectorEventArgs e)
    {
        if (_layoutGrid is null || !IsFirstVisible || !IsSecondVisible)
        {
            return;
        }

        var isHorizontal = Orientation == Orientation.Horizontal;
        var total = isHorizontal ? _layoutGrid.Bounds.Width - 1 : _layoutGrid.Bounds.Height - 1;
        if (total <= 1)
        {
            return;
        }

        var delta = isHorizontal ? e.Vector.X : e.Vector.Y;
        var currentFirst = total * SplitFraction;
        var (effMinFirst, effMinSecond) = ComputeEffectiveMinSizes(total + 1);
        var maxFirst = Math.Max(effMinFirst, total - effMinSecond);
        var nextFirst = Math.Clamp(currentFirst + delta, effMinFirst, maxFirst);
        SplitFraction = nextFirst / total;
    }

    private void ApplyGridDefinitions()
    {
        var isHorizontal = Orientation == Orientation.Horizontal;
        var firstVisible = IsFirstVisible;
        var secondVisible = IsSecondVisible;
        var bothVisible = firstVisible && secondVisible;

        PseudoClasses.Set(":horizontal", isHorizontal);
        PseudoClasses.Set(":vertical", !isHorizontal);

        if (_splitter is not null)
        {
            _splitter.Orientation = Orientation;
            _splitter.IsVisible = bothVisible;
        }

        if (_layoutGrid is null)
        {
            return;
        }

        _layoutGrid.ColumnDefinitions.Clear();
        _layoutGrid.RowDefinitions.Clear();

        if (bothVisible)
        {
            var f = Math.Clamp(SplitFraction, 0.05, 0.95);
            var currentAxis = isHorizontal ? _layoutGrid.Bounds.Width : _layoutGrid.Bounds.Height;
            var (effMinFirst, effMinSecond) = ComputeEffectiveMinSizes(currentAxis > 0 ? currentAxis : double.PositiveInfinity);

            if (isHorizontal)
            {
                _layoutGrid.ColumnDefinitions.Add(new ColumnDefinition(f, GridUnitType.Star) { MinWidth = effMinFirst });
                _layoutGrid.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Pixel));
                _layoutGrid.ColumnDefinitions.Add(new ColumnDefinition(1.0 - f, GridUnitType.Star) { MinWidth = effMinSecond });
            }
            else
            {
                _layoutGrid.RowDefinitions.Add(new RowDefinition(f, GridUnitType.Star) { MinHeight = effMinFirst });
                _layoutGrid.RowDefinitions.Add(new RowDefinition(1, GridUnitType.Pixel));
                _layoutGrid.RowDefinitions.Add(new RowDefinition(1.0 - f, GridUnitType.Star) { MinHeight = effMinSecond });
            }
        }
        else if (isHorizontal)
        {
            _layoutGrid.ColumnDefinitions.Add(firstVisible ? new ColumnDefinition(1, GridUnitType.Star) : new ColumnDefinition(0, GridUnitType.Pixel));
            _layoutGrid.ColumnDefinitions.Add(new ColumnDefinition(0, GridUnitType.Pixel));
            _layoutGrid.ColumnDefinitions.Add(secondVisible ? new ColumnDefinition(1, GridUnitType.Star) : new ColumnDefinition(0, GridUnitType.Pixel));
        }
        else
        {
            _layoutGrid.RowDefinitions.Add(firstVisible ? new RowDefinition(1, GridUnitType.Star) : new RowDefinition(0, GridUnitType.Pixel));
            _layoutGrid.RowDefinitions.Add(new RowDefinition(0, GridUnitType.Pixel));
            _layoutGrid.RowDefinitions.Add(secondVisible ? new RowDefinition(1, GridUnitType.Star) : new RowDefinition(0, GridUnitType.Pixel));
        }

        InvalidateMeasure();
    }

    private void ApplyEffectiveMinSizes(double axisAvailable)
    {
        if (_layoutGrid is null || !IsFirstVisible || !IsSecondVisible)
        {
            return;
        }

        var (effMinFirst, effMinSecond) = ComputeEffectiveMinSizes(axisAvailable);
        if (Orientation == Orientation.Horizontal && _layoutGrid.ColumnDefinitions.Count == 3)
        {
            _layoutGrid.ColumnDefinitions[0].MinWidth = effMinFirst;
            _layoutGrid.ColumnDefinitions[2].MinWidth = effMinSecond;
        }
        else if (Orientation == Orientation.Vertical && _layoutGrid.RowDefinitions.Count == 3)
        {
            _layoutGrid.RowDefinitions[0].MinHeight = effMinFirst;
            _layoutGrid.RowDefinitions[2].MinHeight = effMinSecond;
        }
    }

    private (double First, double Second) ComputeEffectiveMinSizes(double axisAvailable)
    {
        var minFirst = Math.Max(0, MinFirstSize);
        var minSecond = Math.Max(0, MinSecondSize);
        if (double.IsInfinity(axisAvailable) || double.IsNaN(axisAvailable))
        {
            return (minFirst, minSecond);
        }

        var usable = Math.Max(0, axisAvailable - 1);
        var sum = minFirst + minSecond;
        if (sum <= usable || sum <= 0)
        {
            return (minFirst, minSecond);
        }

        var scale = usable / sum;
        return (minFirst * scale, minSecond * scale);
    }
}
