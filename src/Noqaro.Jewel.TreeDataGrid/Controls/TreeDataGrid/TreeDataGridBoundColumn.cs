using Avalonia;
using Avalonia.Data;
using Avalonia.Metadata;
using Noqaro.Jewel.Controls.Utils;

namespace Noqaro.Jewel.Controls;

public abstract class TreeDataGridBoundColumn : TreeDataGridColumn
{
    public static readonly StyledProperty<BindingBase?> BindingProperty =
        AvaloniaProperty.Register<TreeDataGridBoundColumn, BindingBase?>(nameof(Binding));

    public static readonly StyledProperty<bool> IsReadOnlyProperty =
        AvaloniaProperty.Register<TreeDataGridBoundColumn, bool>(nameof(IsReadOnly));

    // 显示中的单元格各用一个求值对象；回收后放回池中复用，滚动时不反复创建。
    private readonly Stack<BindingEvaluator> _evaluators = new();
    private readonly Stack<BindingEvaluator> _twoWayEvaluators = new();

    private protected TreeDataGridBoundColumn()
    {
    }

    [AssignBinding]
    [InheritDataTypeFromItems(nameof(TreeDataGrid.ItemsSource), AncestorType = typeof(TreeDataGrid))]
    public BindingBase? Binding
    {
        get => GetValue(BindingProperty);
        set => SetValue(BindingProperty, value);
    }

    public bool IsReadOnly
    {
        get => GetValue(IsReadOnlyProperty);
        set => SetValue(IsReadOnlyProperty, value);
    }

    internal override bool HasSortMeans => base.HasSortMeans || Binding is not null;

    internal override BindingBase? SortBinding => Binding;

    internal override bool AffectsCells(AvaloniaProperty property)
    {
        return property == BindingProperty || property == IsReadOnlyProperty || base.AffectsCells(property);
    }

    internal BindingEvaluator? RentEvaluator(object? model, bool twoWay)
    {
        if (Binding is not { } binding)
            return null;

        var pool = twoWay ? _twoWayEvaluators : _evaluators;
        var evaluator = pool.Count > 0 ? pool.Pop() : new BindingEvaluator(binding, twoWay);
        evaluator.Evaluate(model);
        return evaluator;
    }

    internal void ReturnEvaluator(BindingEvaluator evaluator, bool twoWay)
    {
        // Binding 已经换了：旧绑定的求值对象不再复用。
        if (!ReferenceEquals(evaluator.Binding, Binding))
        {
            evaluator.Dispose();
            return;
        }

        evaluator.ClearHandlers();
        evaluator.Evaluate(null);
        (twoWay ? _twoWayEvaluators : _evaluators).Push(evaluator);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        if (change.Property == BindingProperty)
        {
            DisposePool(_evaluators);
            DisposePool(_twoWayEvaluators);
        }

        base.OnPropertyChanged(change);
    }

    private static void DisposePool(Stack<BindingEvaluator> pool)
    {
        while (pool.Count > 0)
            pool.Pop().Dispose();
    }
}
