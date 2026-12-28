using System.Diagnostics;
using Avalonia.Controls;
using Noqaro.Jewel.Controls.Models;

namespace Noqaro.Jewel.Controls.Primitives;

public class TreeDataGridElementFactory
{
    private readonly Dictionary<object, List<Control>> _recyclePool = new();

    public Control GetOrCreateElement(object? data, Control parent)
    {
        var recycleKey = GetDataRecycleKey(data);

        if (_recyclePool.TryGetValue(recycleKey, out var elements) && elements.Count > 0)
        {
            for (var i = elements.Count - 1; i >= 0; i--)
            {
                var e = elements[i];

                if (e.Parent == parent)
                {
                    parent.InvalidateMeasure();
                    elements.RemoveAt(i);
                    return e;
                }
            }

            for (var i = elements.Count - 1; i >= 0; i--)
            {
                var e = elements[i];
                var parentPanel = e.Parent as Panel;

                if (e.Parent is null || parentPanel is not null)
                {
                    parent.InvalidateMeasure();
                    parentPanel?.Children.Remove(e);
                    Debug.Assert(e.Parent is null);
                    elements.RemoveAt(i);
                    return e;
                }
            }
        }

        return CreateElement(data);
    }

    public void RecycleElement(Control element)
    {
        var recycleKey = GetElementRecycleKey(element);

        if (!_recyclePool.TryGetValue(recycleKey, out var elements))
        {
            elements = new List<Control>();
            _recyclePool.Add(recycleKey, elements);
        }

        elements.Add(element);
    }

    protected virtual Control CreateElement(object? data) => data switch
    {
        ExpanderCellModel => new TreeDataGridExpanderCell(),
        CheckBoxCellModel => new TreeDataGridCheckBoxCell(),
        TemplateCellModel => new TreeDataGridTemplateCell(),
        ITreeDataGridCellModel => new TreeDataGridTextCell(),
        TreeDataGridColumn => new TreeDataGridColumnHeader(),
        ITreeDataGridRowModel => new TreeDataGridRow(),
        _ => throw new NotSupportedException(),
    };

    protected virtual object GetDataRecycleKey(object? data) => data switch
    {
        ExpanderCellModel => typeof(TreeDataGridExpanderCell),
        CheckBoxCellModel => typeof(TreeDataGridCheckBoxCell),
        TemplateCellModel { CellTemplate: { } template } => template,
        TemplateCellModel => typeof(TreeDataGridTemplateCell),
        ITreeDataGridCellModel => typeof(TreeDataGridTextCell),
        TreeDataGridColumn => typeof(TreeDataGridColumnHeader),
        ITreeDataGridRowModel => typeof(TreeDataGridRow),
        _ => throw new NotSupportedException(),
    };

    protected virtual object GetElementRecycleKey(Control element) => element switch
    {
        TreeDataGridTemplateCell { ContentTemplate: { } template } => template,
        _ => element.GetType(),
    };
}
