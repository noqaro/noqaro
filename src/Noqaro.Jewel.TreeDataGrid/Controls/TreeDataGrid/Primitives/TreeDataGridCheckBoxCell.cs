using System.ComponentModel;
using Avalonia;
using Noqaro.Jewel.Controls.Models;
using Noqaro.Jewel.Controls.Selection;

namespace Noqaro.Jewel.Controls.Primitives;

public class TreeDataGridCheckBoxCell : TreeDataGridCell
{
    public static readonly DirectProperty<TreeDataGridCheckBoxCell, bool> IsReadOnlyProperty =
        AvaloniaProperty.RegisterDirect<TreeDataGridCheckBoxCell, bool>(
            nameof(IsReadOnly),
            o => o.IsReadOnly,
            (o, v) => o.IsReadOnly = v);

    public static readonly DirectProperty<TreeDataGridCheckBoxCell, bool> IsThreeStateProperty =
        AvaloniaProperty.RegisterDirect<TreeDataGridCheckBoxCell, bool>(
            nameof(IsThreeState),
            o => o.IsThreeState,
            (o, v) => o.IsThreeState = v);

    public static readonly DirectProperty<TreeDataGridCheckBoxCell, bool?> ValueProperty =
        AvaloniaProperty.RegisterDirect<TreeDataGridCheckBoxCell, bool?>(
            nameof(Value),
            o => o.Value,
            (o, v) => o.Value = v);

    private bool _isReadOnly;
    private bool _isThreeState;
    private bool? _value;
    private bool _updatingFromModel;

    public bool IsReadOnly
    {
        get => _isReadOnly;
        set => SetAndRaise(IsReadOnlyProperty, ref _isReadOnly, value);
    }

    public bool IsThreeState
    {
        get => _isThreeState;
        set => SetAndRaise(IsThreeStateProperty, ref _isThreeState, value);
    }

    public bool? Value
    {
        get => _value;
        set
        {
            var old = _value;

            if (!SetAndRaise(ValueProperty, ref _value, value) || _updatingFromModel)
                return;

            if (Model is CheckBoxCellModel cell)
            {
                // 写回后以数据中的值为准（只读属性或数据拒绝时恢复原值）。
                var actual = cell.Write(value);

                if (actual != value)
                    SetFromModel(actual);

                if (actual != old)
                    RaiseCellValueChanged();
            }
        }
    }

    internal void Toggle()
    {
        if (IsReadOnly || !IsEffectivelyEnabled)
            return;

        Value = Value switch
        {
            false => true,
            true => IsThreeState ? null : false,
            null => false,
        };
    }

    public override void Realize(
        TreeDataGridElementFactory factory,
        ITreeDataGridSelectionInteraction? selection,
        ITreeDataGridCellModel model,
        int columnIndex,
        int rowIndex)
    {
        if (model is not CheckBoxCellModel cell)
            throw new InvalidOperationException("Invalid cell model.");

        IsReadOnly = cell.IsReadOnly;
        IsThreeState = cell.IsThreeState;
        SetFromModel(cell.CheckedValue);
        base.Realize(factory, selection, model, columnIndex, rowIndex);
        SubscribeToModelChanges();
    }

    public override void Unrealize()
    {
        UnsubscribeFromModelChanges();
        base.Unrealize();
    }

    protected override void OnModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        base.OnModelPropertyChanged(sender, e);

        if (e.PropertyName == nameof(ITreeDataGridCellModel.Value) && Model is CheckBoxCellModel cell)
            SetFromModel(cell.CheckedValue);
    }

    private void SetFromModel(bool? value)
    {
        _updatingFromModel = true;

        try
        {
            Value = value;
        }
        finally
        {
            _updatingFromModel = false;
        }
    }
}
