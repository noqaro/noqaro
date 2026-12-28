using System.Collections;
using System.ComponentModel;
using Avalonia;
using Avalonia.Data;
using Avalonia.Metadata;
using Avalonia.Threading;
using Noqaro.Jewel.Controls.Models;
using Noqaro.Jewel.Controls.Utils;

namespace Noqaro.Jewel.Controls;

public class TreeDataGridHierarchicalExpanderColumn : TreeDataGridColumn
{
    public static readonly StyledProperty<TreeDataGridColumn?> InnerProperty =
        AvaloniaProperty.Register<TreeDataGridHierarchicalExpanderColumn, TreeDataGridColumn?>(nameof(Inner));

    public static readonly StyledProperty<BindingBase?> ChildrenBindingProperty =
        AvaloniaProperty.Register<TreeDataGridHierarchicalExpanderColumn, BindingBase?>(nameof(ChildrenBinding));

    public static readonly StyledProperty<BindingBase?> HasChildrenBindingProperty =
        AvaloniaProperty.Register<TreeDataGridHierarchicalExpanderColumn, BindingBase?>(nameof(HasChildrenBinding));

    public static readonly StyledProperty<BindingBase?> IsExpandedBindingProperty =
        AvaloniaProperty.Register<TreeDataGridHierarchicalExpanderColumn, BindingBase?>(nameof(IsExpandedBinding));

    // 单次求值用的共享求值对象（展开、读取初始状态、写回）；用完后在空闲时放开数据，不让它们一直引用某一行。
    private BindingEvaluator? _childrenEvaluator;
    private BindingEvaluator? _hasChildrenEvaluator;
    private BindingEvaluator? _isExpandedEvaluator;
    private BindingEvaluator? _isExpandedWriter;
    private bool _releaseScheduled;

    // 显示中的单元格跟踪数据变化用的求值对象（回收后放回池中）。
    private readonly Stack<BindingEvaluator> _childrenPool = new();
    private readonly Stack<BindingEvaluator> _hasChildrenPool = new();
    private readonly Stack<BindingEvaluator> _isExpandedPool = new();

    private bool _namesValid;
    private string? _childrenPropertyName;
    private string? _isExpandedPropertyName;

    [Content]
    public TreeDataGridColumn? Inner
    {
        get => GetValue(InnerProperty);
        set => SetValue(InnerProperty, value);
    }

    [AssignBinding]
    [InheritDataTypeFromItems(nameof(TreeDataGrid.ItemsSource), AncestorType = typeof(TreeDataGrid))]
    public BindingBase? ChildrenBinding
    {
        get => GetValue(ChildrenBindingProperty);
        set => SetValue(ChildrenBindingProperty, value);
    }

    [AssignBinding]
    [InheritDataTypeFromItems(nameof(TreeDataGrid.ItemsSource), AncestorType = typeof(TreeDataGrid))]
    public BindingBase? HasChildrenBinding
    {
        get => GetValue(HasChildrenBindingProperty);
        set => SetValue(HasChildrenBindingProperty, value);
    }

    [AssignBinding]
    [InheritDataTypeFromItems(nameof(TreeDataGrid.ItemsSource), AncestorType = typeof(TreeDataGrid))]
    public BindingBase? IsExpandedBinding
    {
        get => GetValue(IsExpandedBindingProperty);
        set => SetValue(IsExpandedBindingProperty, value);
    }

    public IEnumerable? GetChildModels(object model)
    {
        return Evaluate(ref _childrenEvaluator, ChildrenBinding, model) as IEnumerable;
    }

    public bool HasChildren(object model)
    {
        if (HasChildrenBinding is { } binding)
            return Evaluate(ref _hasChildrenEvaluator, binding, model) is true;

        return HasAny(GetChildModels(model));
    }

    public bool GetModelIsExpanded(object model)
    {
        return Evaluate(ref _isExpandedEvaluator, IsExpandedBinding, model) is true;
    }

    internal static bool HasAny(IEnumerable? items)
    {
        switch (items)
        {
            case null:
                return false;
            case ICollection c:
                return c.Count > 0;
            default:
            {
                var e = items.GetEnumerator();

                try
                {
                    return e.MoveNext();
                }
                finally
                {
                    (e as IDisposable)?.Dispose();
                }
            }
        }
    }

    internal void SetModelIsExpanded(object model, bool value)
    {
        if (IsExpandedBinding is not { } binding)
            return;

        _isExpandedWriter ??= new BindingEvaluator(binding, twoWay: true);

        if (_isExpandedWriter.Evaluate(model, refresh: true) is bool current && current == value)
        {
            ScheduleRelease();
            return;
        }

        _isExpandedWriter.Write(value);
        ScheduleRelease();
    }

    internal string? ChildrenPropertyName
    {
        get
        {
            EnsureNames();
            return _childrenPropertyName;
        }
    }

    internal string? IsExpandedPropertyName
    {
        get
        {
            EnsureNames();
            return _isExpandedPropertyName;
        }
    }

    internal event EventHandler? HierarchyBindingChanged;

    internal override bool HasSortMeans => base.HasSortMeans || Inner?.HasSortMeans == true;

    internal override BindingBase? SortBinding => Inner?.SortBinding;

    internal override bool CanEditCells => Inner?.CanEditCells == true;

    internal override BeginEditGestures EditGesturesForCells => Inner?.BeginEditGestures ?? BeginEditGestures.None;

    internal override Comparison<object?>? GetComparison(ListSortDirection direction)
    {
        return base.GetComparison(direction) ?? Inner?.GetComparison(direction);
    }

    internal override ITreeDataGridCellModel CreateCell(ITreeDataGridRowModel row)
    {
        var inner = Inner ?? throw new InvalidOperationException("TreeDataGridHierarchicalExpanderColumn has no Inner column.");
        var innerCell = inner.CreateCell(row);

        // 树形数据之外（ItemsSource 刚设好、TreeDataGrid 还没换成树形数据源的一瞬间）只显示内层列的内容。
        return row is IHierarchicalRowModel hierarchical ? new ExpanderCellModel(this, hierarchical, innerCell) : innerCell;
    }

    internal override bool AffectsCells(AvaloniaProperty property)
    {
        return property == InnerProperty ||
               property == ChildrenBindingProperty ||
               property == HasChildrenBindingProperty ||
               property == IsExpandedBindingProperty ||
               base.AffectsCells(property);
    }

    internal BindingEvaluator? RentEvaluator(ExpanderBinding kind, object? model)
    {
        var (binding, pool) = GetBindingAndPool(kind);

        if (binding is null)
            return null;

        var evaluator = pool.Count > 0 ? pool.Pop() : new BindingEvaluator(binding);
        evaluator.Evaluate(model);
        return evaluator;
    }

    internal void ReturnEvaluator(ExpanderBinding kind, BindingEvaluator evaluator)
    {
        var (binding, pool) = GetBindingAndPool(kind);

        if (!ReferenceEquals(evaluator.Binding, binding))
        {
            evaluator.Dispose();
            return;
        }

        evaluator.ClearHandlers();
        evaluator.Evaluate(null);
        pool.Push(evaluator);
    }

    internal void OnInnerColumnPropertyChanged(TreeDataGridColumn column, AvaloniaPropertyChangedEventArgs change)
    {
        if (ReferenceEquals(column, Inner) && column.AffectsCells(change.Property))
            Owner?.InvalidateCells(this);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        if (change.Property == InnerProperty)
        {
            if (change.GetOldValue<TreeDataGridColumn?>() is { } oldInner && ReferenceEquals(oldInner.ParentColumn, this))
                oldInner.ParentColumn = null;

            if (change.GetNewValue<TreeDataGridColumn?>() is { } newInner)
            {
                if (newInner is TreeDataGridHierarchicalExpanderColumn)
                    throw new InvalidOperationException("The inner column of an expander column cannot be another expander column.");
                if (newInner.ParentColumn is { } parent && !ReferenceEquals(parent, this))
                    throw new InvalidOperationException("The column is already the inner column of another expander column.");

                newInner.ParentColumn = this;
            }
        }
        else if (change.Property == ChildrenBindingProperty ||
                 change.Property == HasChildrenBindingProperty ||
                 change.Property == IsExpandedBindingProperty)
        {
            ResetEvaluators(change.Property);
            _namesValid = false;
        }

        base.OnPropertyChanged(change);

        if (change.Property == ChildrenBindingProperty ||
            change.Property == HasChildrenBindingProperty ||
            change.Property == IsExpandedBindingProperty)
        {
            HierarchyBindingChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private object? Evaluate(ref BindingEvaluator? evaluator, BindingBase? binding, object model)
    {
        if (binding is null)
            return null;

        evaluator ??= new BindingEvaluator(binding);
        var value = evaluator.Evaluate(model, refresh: true);
        ScheduleRelease();
        return value;
    }

    private void ScheduleRelease()
    {
        if (_releaseScheduled)
            return;

        _releaseScheduled = true;
        Dispatcher.UIThread.Post(ReleaseEvaluators, DispatcherPriority.Background);
    }

    private void ReleaseEvaluators()
    {
        _releaseScheduled = false;
        _childrenEvaluator?.Evaluate(null);
        _hasChildrenEvaluator?.Evaluate(null);
        _isExpandedEvaluator?.Evaluate(null);
        _isExpandedWriter?.Evaluate(null);
    }

    private void ResetEvaluators(AvaloniaProperty property)
    {
        if (property == ChildrenBindingProperty)
        {
            DisposeAndClear(ref _childrenEvaluator);
            DisposePool(_childrenPool);
        }
        else if (property == HasChildrenBindingProperty)
        {
            DisposeAndClear(ref _hasChildrenEvaluator);
            DisposePool(_hasChildrenPool);
        }
        else
        {
            DisposeAndClear(ref _isExpandedEvaluator);
            DisposeAndClear(ref _isExpandedWriter);
            DisposePool(_isExpandedPool);
        }
    }

    private (BindingBase? binding, Stack<BindingEvaluator> pool) GetBindingAndPool(ExpanderBinding kind)
    {
        return kind switch
        {
            ExpanderBinding.Children => (ChildrenBinding, _childrenPool),
            ExpanderBinding.HasChildren => (HasChildrenBinding, _hasChildrenPool),
            _ => (IsExpandedBinding, _isExpandedPool),
        };
    }

    private void EnsureNames()
    {
        if (_namesValid)
            return;

        _childrenPropertyName = GetSimplePropertyName(ChildrenBinding);
        _isExpandedPropertyName = GetSimplePropertyName(IsExpandedBinding);
        _namesValid = true;
    }

    private static string? GetSimplePropertyName(BindingBase? binding)
    {
        var path = binding switch
        {
            CompiledBinding compiled when compiled.Source == AvaloniaProperty.UnsetValue => compiled.Path?.ToString(),
            ReflectionBinding reflection when reflection.Source == AvaloniaProperty.UnsetValue &&
                                              reflection.ElementName is null &&
                                              reflection.RelativeSource is null => reflection.Path,
            _ => null,
        };

        if (string.IsNullOrEmpty(path) || !(char.IsLetter(path[0]) || path[0] == '_'))
            return null;

        foreach (var c in path)
        {
            if (!(char.IsLetterOrDigit(c) || c == '_'))
                return null;
        }

        return path;
    }

    private static void DisposeAndClear(ref BindingEvaluator? evaluator)
    {
        evaluator?.Dispose();
        evaluator = null;
    }

    private static void DisposePool(Stack<BindingEvaluator> pool)
    {
        while (pool.Count > 0)
            pool.Pop().Dispose();
    }
}

internal enum ExpanderBinding
{
    Children,
    HasChildren,
    IsExpanded,
}
