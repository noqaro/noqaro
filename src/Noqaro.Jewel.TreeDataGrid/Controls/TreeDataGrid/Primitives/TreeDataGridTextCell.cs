using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Metadata;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using Noqaro.Jewel.Controls.Models;
using Noqaro.Jewel.Controls.Selection;

namespace Noqaro.Jewel.Controls.Primitives;

[TemplatePart("PART_Edit", typeof(TextBox))]
public class TreeDataGridTextCell : TreeDataGridCell
{
    public static readonly DirectProperty<TreeDataGridTextCell, TextTrimming> TextTrimmingProperty =
        AvaloniaProperty.RegisterDirect<TreeDataGridTextCell, TextTrimming>(
            nameof(TextTrimming),
            o => o.TextTrimming,
            (o, v) => o.TextTrimming = v);

    public static readonly DirectProperty<TreeDataGridTextCell, TextWrapping> TextWrappingProperty =
        AvaloniaProperty.RegisterDirect<TreeDataGridTextCell, TextWrapping>(
            nameof(TextWrapping),
            o => o.TextWrapping,
            (o, v) => o.TextWrapping = v);

    public static readonly DirectProperty<TreeDataGridTextCell, string?> ValueProperty =
        AvaloniaProperty.RegisterDirect<TreeDataGridTextCell, string?>(
            nameof(Value),
            o => o.Value,
            (o, v) => o.Value = v);

    public static readonly DirectProperty<TreeDataGridTextCell, TextAlignment> TextAlignmentProperty =
        AvaloniaProperty.RegisterDirect<TreeDataGridTextCell, TextAlignment>(
            nameof(TextAlignment),
            o => o.TextAlignment,
            (o, v) => o.TextAlignment = v);

    private string? _value;
    private TextTrimming _textTrimming = TextTrimming.CharacterEllipsis;
    private TextWrapping _textWrapping = TextWrapping.NoWrap;
    private TextAlignment _textAlignment = TextAlignment.Left;
    private TextBox? _edit;
    private bool _settingFromModel;
    private bool _selectAllOnFocus;
    private string? _error;

    public TextTrimming TextTrimming
    {
        get => _textTrimming;
        set => SetAndRaise(TextTrimmingProperty, ref _textTrimming, value);
    }

    public TextWrapping TextWrapping
    {
        get => _textWrapping;
        set => SetAndRaise(TextWrappingProperty, ref _textWrapping, value);
    }

    public string? Value
    {
        get => _value;
        set
        {
            if (!SetAndRaise(ValueProperty, ref _value, value) || _settingFromModel)
                return;

            if (IsEditing)
            {
                // 用户改了输入：先前的错误提示去掉，下次提交时重新判断。
                ClearError();
            }
            else if (Model is TextCellModel text && text.CanEdit)
            {
                text.BeginEdit();

                if (text.TryCommit(value, out _, out _, out var changed) && changed)
                    RaiseCellValueChanged();

                text.EndEdit();
                SetFromModel(text.Text);
            }
        }
    }

    public TextAlignment TextAlignment
    {
        get => _textAlignment;
        set => SetAndRaise(TextAlignmentProperty, ref _textAlignment, value);
    }

    public override void Realize(
        TreeDataGridElementFactory factory,
        ITreeDataGridSelectionInteraction? selection,
        ITreeDataGridCellModel model,
        int columnIndex,
        int rowIndex)
    {
        if (model is TextCellModel text)
        {
            SetFromModel(text.Text);
            TextTrimming = text.TextTrimming;
            TextWrapping = text.TextWrapping;
            TextAlignment = text.TextAlignment;
        }
        else
        {
            SetFromModel(model.Value?.ToString());
        }

        base.Realize(factory, selection, model, columnIndex, rowIndex);
        SubscribeToModelChanges();
    }

    public override void Unrealize()
    {
        // 作为展开单元格的内容时编辑由展开单元格管理；回收前结束编辑状态（放弃）。
        if (IsEditing && OwnerCell is not null)
        {
            OnCancelEdit();
            LeaveEditingState();
            OnEndEdit();
        }

        UnsubscribeFromModelChanges();
        base.Unrealize();
    }

    internal override void OnBeginEdit(string? initialText)
    {
        var raw = (Model as TextCellModel)?.BeginEdit() ?? Value;
        _selectAllOnFocus = initialText is null;
        SetFromModel(initialText ?? raw);
        ClearError();

        // 模板已经是编辑模板（如 BeginEdit 紧接着 CancelEdit 再 BeginEdit）时直接聚焦，否则在应用模板时聚焦。
        if (_edit is not null)
            FocusEditor();
    }

    internal override bool OnCommitEdit(out bool changed)
    {
        changed = false;

        if (Model is not TextCellModel text)
            return true;

        if (text.TryCommit(Value, out var kind, out var message, out changed))
            return true;

        ShowError(kind switch
        {
            EditErrorKind.InvalidFormat => FindText("CaliperTreeDataGridInvalidValueText", "The value is not in a valid format."),
            EditErrorKind.NotAccepted => FindText("CaliperTreeDataGridValueNotAcceptedText", "The value was not accepted."),
            _ => message ?? FindText("CaliperTreeDataGridValueNotAcceptedText", "The value was not accepted."),
        });

        return false;
    }

    internal override void OnEndEdit()
    {
        ClearError();

        if (Model is TextCellModel text)
        {
            text.EndEdit();
            SetFromModel(text.Text);
        }
    }

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        base.OnApplyTemplate(e);
        _edit = e.NameScope.Find<TextBox>("PART_Edit");

        if (_edit is not null && IsEditing)
            FocusEditor();
    }

    protected override void OnModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        base.OnModelPropertyChanged(sender, e);

        // 编辑期间数据被外部修改时不覆盖输入框，提交时写入用户输入。
        if (e.PropertyName == nameof(ITreeDataGridCellModel.Value) && !IsEditing)
        {
            SetFromModel((Model as TextCellModel)?.Text ?? Model?.Value?.ToString());

            // Auto 列：显示中的单元格最后是按列宽测量的，文字变长也不会超出列宽；让所在行重新测量（按内容宽度），列才能跟着变宽。
            if (Model is CellModelBase { Column.Width.IsAuto: true } && this.GetVisualParent() is Layoutable parent)
                parent.InvalidateMeasure();
        }
    }

    private void SetFromModel(string? value)
    {
        _settingFromModel = true;

        try
        {
            Value = value;
        }
        finally
        {
            _settingFromModel = false;
        }
    }

    private void FocusEditor()
    {
        if (_edit is not { } edit)
            return;

        edit.Focus();

        if (_selectAllOnFocus)
            edit.SelectAll();
        else
            edit.CaretIndex = edit.Text?.Length ?? 0;
    }

    private void ShowError(string message)
    {
        _error = message;

        if (_edit is not { } edit)
            return;

        DataValidationErrors.SetErrors(edit, new object[] { message });
        var tip = new ToolTip { Content = message };
        tip.Classes.Add("danger");
        ToolTip.SetTip(edit, tip);
        ToolTip.SetIsOpen(edit, true);
    }

    private void ClearError()
    {
        if (_error is null)
            return;

        _error = null;

        if (_edit is { } edit)
        {
            DataValidationErrors.ClearErrors(edit);
            ToolTip.SetIsOpen(edit, false);
            edit.ClearValue(ToolTip.TipProperty);
        }
    }

    private string FindText(string key, string fallback)
    {
        return this.TryFindResource(key, ActualThemeVariant, out var value) && value is string s ? s : fallback;
    }
}
