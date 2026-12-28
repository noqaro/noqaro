using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Metadata;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.VisualTree;
using Noqaro.Jewel.Controls.Models;
using Noqaro.Jewel.Controls.Selection;

namespace Noqaro.Jewel.Controls.Primitives;

[TemplatePart("PART_ContentPresenter", typeof(ContentPresenter))]
public class TreeDataGridTemplateCell : TreeDataGridCell
{
    public static readonly DirectProperty<TreeDataGridTemplateCell, object?> ContentProperty =
        AvaloniaProperty.RegisterDirect<TreeDataGridTemplateCell, object?>(
            nameof(Content),
            x => x.Content);

    public static readonly DirectProperty<TreeDataGridTemplateCell, IDataTemplate?> ContentTemplateProperty =
        AvaloniaProperty.RegisterDirect<TreeDataGridTemplateCell, IDataTemplate?>(
            nameof(ContentTemplate),
            x => x.ContentTemplate,
            (x, v) => x.ContentTemplate = v);

    public static readonly DirectProperty<TreeDataGridTemplateCell, IDataTemplate?> EditingTemplateProperty =
        AvaloniaProperty.RegisterDirect<TreeDataGridTemplateCell, IDataTemplate?>(
            nameof(EditingTemplate),
            x => x.EditingTemplate,
            (x, v) => x.EditingTemplate = v);

    private object? _content;
    private IDataTemplate? _contentTemplate;
    private IDataTemplate? _editingTemplate;
    private ContentPresenter? _presenter;
    private IDataTemplate? _realizedTemplate;
    private Control? _realizedView;
    private bool _isRealized;

    public object? Content
    {
        get => _content;
        private set => SetAndRaise(ContentProperty, ref _content, value);
    }

    public IDataTemplate? ContentTemplate
    {
        get => _contentTemplate;
        set => SetAndRaise(ContentTemplateProperty, ref _contentTemplate, value);
    }

    public IDataTemplate? EditingTemplate
    {
        get => _editingTemplate;
        set => SetAndRaise(EditingTemplateProperty, ref _editingTemplate, value);
    }

    public override void Realize(
        TreeDataGridElementFactory factory,
        ITreeDataGridSelectionInteraction? selection,
        ITreeDataGridCellModel model,
        int columnIndex,
        int rowIndex)
    {
        if (model is TemplateCellModel cell)
        {
            ContentTemplate = cell.CellTemplate;
            EditingTemplate = cell.CellEditingTemplate;
        }

        _isRealized = true;
        Content = model.Value;
        DataContext = model.Value;
        SyncRealizedView();
        base.Realize(factory, selection, model, columnIndex, rowIndex);
    }

    public override void Unrealize()
    {
        if (IsEditing && OwnerCell is not null)
        {
            OnCancelEdit();
            LeaveEditingState();
        }

        _isRealized = false;
        Content = null;
        DataContext = null;

        if (_realizedTemplate is not IRecyclingDataTemplate)
        {
            _realizedView = null;
            _realizedTemplate = null;
            if (_presenter is not null)
                _presenter.Content = null;
        }

        base.Unrealize();
    }

    internal override void OnBeginEdit(string? initialText)
    {
        (Model as TemplateCellModel)?.BeginEdit();
        SyncRealizedView();
        FocusEditor();
    }

    internal override bool OnCommitEdit(out bool changed)
    {
        (Model as TemplateCellModel)?.EndEdit();
        changed = true;
        return true;
    }

    internal override void OnCancelEdit() => (Model as TemplateCellModel)?.CancelEdit();

    internal override void OnEndEdit()
    {
        SyncRealizedView();
    }

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        base.OnApplyTemplate(e);
        _presenter = e.NameScope.Find<ContentPresenter>("PART_ContentPresenter");

        if (_isRealized)
        {
            SyncRealizedView();
            if (IsEditing)
                FocusEditor();
        }
    }

    private void SyncRealizedView()
    {
        if (_presenter is null || !_isRealized)
            return;

        var template = IsEditing ? _editingTemplate ?? _contentTemplate : _contentTemplate;
        Control? view;

        if (template is IRecyclingDataTemplate recycling)
        {
            var candidate = ReferenceEquals(_realizedTemplate, template) ? _realizedView : null;
            view = recycling.Build(_content, candidate);
        }
        else if (template is not null)
        {
            view = template.Build(_content);
        }
        else
        {
            view = _content as Control;
        }

        _realizedTemplate = template;
        _realizedView = view;

        if (!ReferenceEquals(_presenter.Content, view))
            _presenter.Content = view;
    }

    private void FocusEditor()
    {
        if (_presenter is not { } presenter)
            return;

        presenter.UpdateChild();

        foreach (var descendant in presenter.GetVisualDescendants())
        {
            if (descendant is InputElement { Focusable: true, IsEffectivelyEnabled: true, IsEffectivelyVisible: true } input)
            {
                input.Focus(NavigationMethod.Pointer);
                return;
            }
        }
    }
}
