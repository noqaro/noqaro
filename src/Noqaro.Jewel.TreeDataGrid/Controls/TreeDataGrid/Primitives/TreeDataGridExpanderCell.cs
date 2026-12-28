using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Metadata;
using Avalonia.Controls.Primitives;
using Avalonia.Threading;
using Noqaro.Jewel.Controls.Models;
using Noqaro.Jewel.Controls.Selection;

namespace Noqaro.Jewel.Controls.Primitives;

[TemplatePart("PART_Content", typeof(Decorator))]
public class TreeDataGridExpanderCell : TreeDataGridCell
{
    public static readonly DirectProperty<TreeDataGridExpanderCell, int> IndentProperty =
        AvaloniaProperty.RegisterDirect<TreeDataGridExpanderCell, int>(
            nameof(Indent),
            o => o.Indent);

    public static readonly DirectProperty<TreeDataGridExpanderCell, bool> IsExpandedProperty =
        AvaloniaProperty.RegisterDirect<TreeDataGridExpanderCell, bool>(
            nameof(IsExpanded),
            o => o.IsExpanded,
            (o, v) => o.IsExpanded = v);

    public static readonly DirectProperty<TreeDataGridExpanderCell, bool> ShowExpanderProperty =
        AvaloniaProperty.RegisterDirect<TreeDataGridExpanderCell, bool>(
            nameof(ShowExpander),
            o => o.ShowExpander);

    private Decorator? _contentContainer;
    private Type? _contentType;
    private TreeDataGridElementFactory? _factory;
    private int _indent;
    private bool _isExpanded;
    private ExpanderCellModel? _model;
    private bool _showExpander;

    public int Indent
    {
        get => _indent;
        private set => SetAndRaise(IndentProperty, ref _indent, value);
    }

    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (_model is null)
                return;

            _model.IsExpanded = value;

            // 没能展开（没有子项）：行的状态没变，界面上已经切换的箭头要恢复。推迟到绑定的这一轮更新之后。
            if (_model.IsExpanded != value)
                Dispatcher.UIThread.Post(() => RaisePropertyChanged(IsExpandedProperty, value, _isExpanded));
        }
    }

    public bool ShowExpander
    {
        get => _showExpander;
        private set => SetAndRaise(ShowExpanderProperty, ref _showExpander, value);
    }

    public override void Realize(
        TreeDataGridElementFactory factory,
        ITreeDataGridSelectionInteraction? selection,
        ITreeDataGridCellModel model,
        int columnIndex,
        int rowIndex)
    {
        if (_model is not null)
            throw new InvalidOperationException("Cell is already realized.");

        if (model is not ExpanderCellModel expander)
            throw new InvalidOperationException("Invalid cell model.");

        _factory = factory;
        _model = expander;
        Indent = expander.Indent;
        ShowExpander = expander.ShowExpander;

        SetAndRaise(IsExpandedProperty, ref _isExpanded, expander.IsExpanded);

        expander.PropertyChanged += OnExpanderModelPropertyChanged;
        base.Realize(factory, selection, model, columnIndex, rowIndex);
        UpdateContent();
    }

    public override void Unrealize()
    {
        if (_model is not null)
            _model.PropertyChanged -= OnExpanderModelPropertyChanged;

        _model = null;
        base.Unrealize();
        UpdateContent();
    }

    internal override void UpdateRowIndex(int index)
    {
        base.UpdateRowIndex(index);

        if (_contentContainer?.Child is TreeDataGridCell { RowIndex: >= 0 } inner)
            inner.UpdateRowIndex(index);
    }

    internal new void RaiseCellValueChanged() => base.RaiseCellValueChanged();

    private TreeDataGridCell? ContentCell => _contentContainer?.Child as TreeDataGridCell;

    internal override void OnBeginEdit(string? initialText)
    {
        if (ContentCell is { } content)
        {
            content.EnterEditingState();
            content.OnBeginEdit(initialText);
        }
    }

    internal override bool OnCommitEdit(out bool changed)
    {
        changed = false;
        return ContentCell is not { IsEditing: true } content || content.OnCommitEdit(out changed);
    }

    internal override void OnCancelEdit()
    {
        if (ContentCell is { IsEditing: true } content)
            content.OnCancelEdit();
    }

    internal override void OnEndEdit()
    {
        if (ContentCell is { IsEditing: true } content)
        {
            content.LeaveEditingState();
            content.OnEndEdit();
        }
    }

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        base.OnApplyTemplate(e);

        if (_contentContainer?.Child is TreeDataGridCell old)
        {
            if (old.ColumnIndex >= 0)
                old.Unrealize();

            old.OwnerCell = null;
            _contentContainer.Child = null;
        }

        _contentContainer = e.NameScope.Find<Decorator>("PART_Content");
        _contentType = null;
        UpdateContent();
    }

    private void UpdateContent()
    {
        if (_contentContainer is null)
            return;

        if (_model?.Inner is { } innerModel && _factory is not null)
        {
            var contentType = innerModel.GetType();

            if (contentType != _contentType || _contentContainer.Child is not TreeDataGridCell)
            {
                if (_contentContainer.Child is TreeDataGridCell old)
                {
                    if (old.ColumnIndex >= 0)
                        old.Unrealize();

                    old.OwnerCell = null;
                }

                var element = (TreeDataGridCell)_factory.GetOrCreateElement(innerModel, this);
                element.IsVisible = true;
                element.OwnerCell = this;
                _contentContainer.Child = element;
                _contentType = contentType;
            }

            var inner = (TreeDataGridCell)_contentContainer.Child!;

            if (inner.ColumnIndex >= 0)
                inner.Unrealize();

            inner.Realize(_factory, null, innerModel, ColumnIndex, RowIndex);
        }
        else if (_contentContainer.Child is TreeDataGridCell { ColumnIndex: >= 0 } inner)
        {
            inner.Unrealize();
        }
    }

    private void OnExpanderModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_model is null)
            return;

        if (e.PropertyName == nameof(ExpanderCellModel.IsExpanded))
            SetAndRaise(IsExpandedProperty, ref _isExpanded, _model.IsExpanded);
        else if (e.PropertyName == nameof(ExpanderCellModel.ShowExpander))
            ShowExpander = _model.ShowExpander;
    }
}
