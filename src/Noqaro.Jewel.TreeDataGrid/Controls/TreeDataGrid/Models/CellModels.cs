using System.Collections;
using System.ComponentModel;
using System.Globalization;
using Avalonia.Controls.Templates;
using Avalonia.Threading;
using Avalonia.Layout;
using Avalonia.Media;
using Noqaro.Jewel.Controls.Utils;

namespace Noqaro.Jewel.Controls.Models;

internal enum EditErrorKind
{
    None,

    InvalidFormat,

    Rejected,

    NotAccepted,
}

internal abstract class CellModelBase : ITreeDataGridCellModel, INotifyPropertyChanged, IDisposable
{
    protected CellModelBase(TreeDataGridColumn column)
    {
        Column = column;
        HorizontalContentAlignment = column.HorizontalContentAlignment;
        VerticalContentAlignment = column.VerticalContentAlignment;
        EditGestures = column.BeginEditGestures;
    }

    public abstract object? Value { get; }

    public abstract bool CanEdit { get; }

    public BeginEditGestures EditGestures { get; }

    public TreeDataGridColumn Column { get; }

    public HorizontalAlignment HorizontalContentAlignment { get; }

    public VerticalAlignment VerticalContentAlignment { get; }

    public event PropertyChangedEventHandler? PropertyChanged;

    public virtual void Dispose()
    {
        PropertyChanged = null;
    }

    protected void RaiseValueChanged()
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Value)));
    }
}

internal sealed class TextCellModel : CellModelBase
{
    private readonly TreeDataGridTextColumn _column;
    private readonly object? _model;
    private BindingEvaluator? _evaluator;
    private BindingEvaluator? _editEvaluator;
    private object? _editOriginalValue;
    private string? _editOriginalText;

    public TextCellModel(TreeDataGridTextColumn column, object? model)
        : base(column)
    {
        _column = column;
        _model = model;
        TextAlignment = column.TextAlignment;
        TextTrimming = column.TextTrimming;
        TextWrapping = column.TextWrapping;
        _evaluator = column.RentEvaluator(model, twoWay: false);

        if (_evaluator is not null)
            _evaluator.ValueChanged += OnEvaluatorValueChanged;
    }

    public override object? Value => _evaluator?.Value;

    public override bool CanEdit => !_column.IsReadOnly && _column.Binding is { } binding && !BindingEvaluator.IsReadOnlyMode(binding);

    public string? Text => Convert.ToString(Value, CultureInfo.CurrentCulture);

    public TextAlignment TextAlignment { get; }

    public TextTrimming TextTrimming { get; }

    public TextWrapping TextWrapping { get; }

    public string? BeginEdit()
    {
        EndEdit();

        if (_column.Binding is not { } binding)
            return Text;

        _editEvaluator = BindingEvaluator.CreateForEditing(binding);
        _editOriginalValue = _editEvaluator.Evaluate(_model);
        _editOriginalText = Convert.ToString(_editOriginalValue, CultureInfo.CurrentCulture);
        return _editOriginalText;
    }

    public bool TryCommit(string? text, out EditErrorKind kind, out string? error, out bool changed)
    {
        kind = EditErrorKind.None;
        error = null;
        changed = false;

        if (_editEvaluator is not { } evaluator)
            return true;

        // 没改动：不写回。
        if (string.Equals(text ?? string.Empty, _editOriginalText ?? string.Empty, StringComparison.Ordinal))
            return true;

        var old = _editOriginalValue;

        // 空文字：原值为字符串时写空字符串，否则写 null（可空类型清空；不可空的类型由绑定报转换错误）。
        object? value = string.IsNullOrEmpty(text) && old is not string ? null : text;

        if (evaluator.WriteForEditing(value) is { } exception)
        {
            if (exception is InvalidCastException or FormatException or OverflowException)
            {
                kind = EditErrorKind.InvalidFormat;
            }
            else
            {
                kind = EditErrorKind.Rejected;
                error = exception.Message;
            }

            return false;
        }

        var actual = evaluator.Value;

        if (Equals(actual, old))
        {
            // 值没变：输入与原值等价（如 12.50 与 12.5）时算成功；否则数据没有接受（属性只读、setter 忽略了这个值）。
            if (!IsEquivalent(text, old))
            {
                kind = EditErrorKind.NotAccepted;
                return false;
            }

            return true;
        }

        _editOriginalValue = actual;
        _editOriginalText = Convert.ToString(actual, CultureInfo.CurrentCulture);
        changed = true;
        return true;
    }

    public void EndEdit()
    {
        _editEvaluator?.Dispose();
        _editEvaluator = null;
        _editOriginalValue = null;
        _editOriginalText = null;
    }

    private static bool IsEquivalent(string? text, object? old)
    {
        if (old is null)
            return string.IsNullOrEmpty(text);

        try
        {
            var type = old.GetType();
            var converted = type.IsEnum ?
                Enum.Parse(type, text ?? string.Empty, ignoreCase: true) :
                Convert.ChangeType(text, type, CultureInfo.CurrentCulture);
            return Equals(converted, old);
        }
        catch (Exception ex) when (ex is FormatException or InvalidCastException or OverflowException or ArgumentException)
        {
            // 转换不了（不是 IConvertible 的类型）：无法判断，按成功处理。
            return true;
        }
    }

    public override void Dispose()
    {
        EndEdit();

        if (_evaluator is not null)
        {
            _column.ReturnEvaluator(_evaluator, twoWay: false);
            _evaluator = null;
        }

        base.Dispose();
    }

    private void OnEvaluatorValueChanged(object? sender, EventArgs e) => RaiseValueChanged();
}

internal sealed class CheckBoxCellModel : CellModelBase
{
    private readonly TreeDataGridCheckBoxColumn _column;
    private BindingEvaluator? _evaluator;

    public CheckBoxCellModel(TreeDataGridCheckBoxColumn column, object? model)
        : base(column)
    {
        _column = column;
        IsThreeState = column.IsThreeState;
        IsReadOnly = column.IsReadOnly;
        _evaluator = column.RentEvaluator(model, twoWay: !column.IsReadOnly);

        if (_evaluator is not null)
            _evaluator.ValueChanged += OnEvaluatorValueChanged;
    }

    public override object? Value => CheckedValue;

    public override bool CanEdit => false;

    public bool? CheckedValue => _evaluator?.Value is bool b ? b : null;

    public bool IsThreeState { get; }

    public bool IsReadOnly { get; }

    public bool? Write(bool? value)
    {
        if (!IsReadOnly && _evaluator is not null)
            _evaluator.Write(value);

        return CheckedValue;
    }

    public override void Dispose()
    {
        if (_evaluator is not null)
        {
            _column.ReturnEvaluator(_evaluator, twoWay: !IsReadOnly);
            _evaluator = null;
        }

        base.Dispose();
    }

    private void OnEvaluatorValueChanged(object? sender, EventArgs e) => RaiseValueChanged();
}

internal sealed class ExpanderCellModel : ITreeDataGridCellModel, INotifyPropertyChanged, IDisposable
{
    private readonly TreeDataGridHierarchicalExpanderColumn _column;
    private BindingEvaluator? _hasChildren;
    private BindingEvaluator? _children;
    private BindingEvaluator? _isExpanded;
    private System.Collections.Specialized.INotifyCollectionChanged? _childrenIncc;
    private bool _disposed;

    public ExpanderCellModel(TreeDataGridHierarchicalExpanderColumn column, IHierarchicalRowModel row, ITreeDataGridCellModel inner)
    {
        _column = column;
        Row = row;
        Inner = inner;
        Row.PropertyChanged += OnRowPropertyChanged;

        if (column.HasChildrenBinding is not null)
        {
            _hasChildren = column.RentEvaluator(ExpanderBinding.HasChildren, row.Model);

            if (_hasChildren is not null)
            {
                Row.UpdateShowExpander(_hasChildren.Value is true);
                _hasChildren.ValueChanged += OnHasChildrenChanged;
            }
        }

        UpdateChildrenTracking();

        if (column.IsExpandedBinding is not null)
        {
            _isExpanded = column.RentEvaluator(ExpanderBinding.IsExpanded, row.Model);

            if (_isExpanded is not null)
            {
                _isExpanded.ValueChanged += OnIsExpandedChanged;

                // 数据中的状态与行不一致（多段路径的绑定，不在显示中时改了数据）：显示出来时同步。
                // 这时正在布局中，推迟到布局之后再展开 / 收起（会增删行）。
                if (_isExpanded.Value is bool b && b != Row.IsExpanded)
                    Dispatcher.UIThread.Post(SyncIsExpandedFromModel, DispatcherPriority.Background);
            }
        }
    }

    public IHierarchicalRowModel Row { get; }

    public ITreeDataGridCellModel Inner { get; }

    public object? Value => Inner.Value;

    public bool CanEdit => Inner.CanEdit;

    public BeginEditGestures EditGestures => Inner.EditGestures;

    public HorizontalAlignment HorizontalContentAlignment => Inner.HorizontalContentAlignment;

    public VerticalAlignment VerticalContentAlignment => Inner.VerticalContentAlignment;

    public bool IsExpanded
    {
        get => Row.IsExpanded;
        set => Row.IsExpanded = value;
    }

    public bool ShowExpander => Row.ShowExpander;

    public int Indent => Row.Indent;

    public event PropertyChangedEventHandler? PropertyChanged;

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        Row.PropertyChanged -= OnRowPropertyChanged;
        TrackChildrenCollection(null);

        if (_hasChildren is not null)
        {
            _column.ReturnEvaluator(ExpanderBinding.HasChildren, _hasChildren);
            _hasChildren = null;
        }

        if (_children is not null)
        {
            _column.ReturnEvaluator(ExpanderBinding.Children, _children);
            _children = null;
        }

        if (_isExpanded is not null)
        {
            _column.ReturnEvaluator(ExpanderBinding.IsExpanded, _isExpanded);
            _isExpanded = null;
        }

        TreeDataGridRows.UnrealizeCell(Inner);
        PropertyChanged = null;
    }

    private void UpdateChildrenTracking()
    {
        var need = !_disposed && (_column.HasChildrenBinding is null || Row.IsExpanded);

        if (need && _children is null)
        {
            _children = _column.RentEvaluator(ExpanderBinding.Children, Row.Model);

            if (_children is not null)
            {
                _children.ValueChanged += OnChildrenChanged;
                TrackChildrenCollection(_children.Value as IEnumerable);
            }
        }
        else if (!need && _children is not null)
        {
            TrackChildrenCollection(null);
            _column.ReturnEvaluator(ExpanderBinding.Children, _children);
            _children = null;
        }
    }

    private void TrackChildrenCollection(IEnumerable? children)
    {
        if (_childrenIncc is not null)
            _childrenIncc.CollectionChanged -= OnChildrenCollectionChanged;

        _childrenIncc = children as System.Collections.Specialized.INotifyCollectionChanged;

        if (_childrenIncc is not null)
            _childrenIncc.CollectionChanged += OnChildrenCollectionChanged;

        if (_column.HasChildrenBinding is null)
            Row.UpdateShowExpander(TreeDataGridHierarchicalExpanderColumn.HasAny(children));

        Row.InvalidateFilterExpander();
    }

    private void OnChildrenCollectionChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        if (_column.HasChildrenBinding is null)
            Row.UpdateShowExpander(TreeDataGridHierarchicalExpanderColumn.HasAny(sender as IEnumerable));

        // 过滤时：新加入的子项在加入时求值，箭头随之显示 / 隐藏（行展开过时由子行列表通知，这里管没展开过的行）。
        Row.InvalidateFilterExpander();
    }

    private void OnChildrenChanged(object? sender, EventArgs e)
    {
        TrackChildrenCollection(_children?.Value as IEnumerable);
        Row.OnChildrenMaybeReplaced();
    }

    private void OnHasChildrenChanged(object? sender, EventArgs e)
    {
        if (_hasChildren is not null)
            Row.UpdateShowExpander(_hasChildren.Value is true);
    }

    private void OnIsExpandedChanged(object? sender, EventArgs e) => SyncIsExpandedFromModel();

    private void SyncIsExpandedFromModel()
    {
        if (!_disposed && _isExpanded?.Value is bool value)
            Row.OnModelIsExpandedChanged(value);
    }

    private void OnRowPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(IHierarchicalRowModel.IsExpanded))
        {
            UpdateChildrenTracking();
            PropertyChanged?.Invoke(this, e);
        }
        else if (e.PropertyName == nameof(IHierarchicalRowModel.ShowExpander))
        {
            PropertyChanged?.Invoke(this, e);
        }
    }
}

internal sealed class TemplateCellModel : CellModelBase, IEditableObject
{
    public TemplateCellModel(TreeDataGridTemplateColumn column, object? model)
        : base(column)
    {
        Value = model;
        CellTemplate = column.CellTemplate;
        CellEditingTemplate = column.CellEditingTemplate;
    }

    public override object? Value { get; }

    public override bool CanEdit => CellEditingTemplate is not null;

    public IDataTemplate? CellTemplate { get; }

    public IDataTemplate? CellEditingTemplate { get; }

    public void BeginEdit() => (Value as IEditableObject)?.BeginEdit();

    public void CancelEdit() => (Value as IEditableObject)?.CancelEdit();

    public void EndEdit() => (Value as IEditableObject)?.EndEdit();
}
