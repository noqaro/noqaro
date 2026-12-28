using System.Collections;
using Noqaro.Jewel.Controls.Selection;

namespace Noqaro.Jewel.Controls;

public abstract class TreeDataGridSource<TModel> : TreeDataGridSource
{
    private protected TreeDataGridSource(TreeDataGridColumns? columns)
        : base(columns)
    {
    }

    public new abstract IEnumerable<TModel> Items { get; set; }

    public TreeDataGridRowSelectionModel<TModel>? RowSelection => Selection as TreeDataGridRowSelectionModel<TModel>;

    public TreeDataGridCellSelectionModel<TModel>? CellSelection => Selection as TreeDataGridCellSelectionModel<TModel>;

    internal TreeDataGridRowSelectionModel<TModel>? SelectedRowsModel => Selection switch
    {
        TreeDataGridRowSelectionModel<TModel> rows => rows,
        TreeDataGridCellSelectionModel<TModel> cells => cells.Rows,
        _ => null,
    };

    internal abstract IEnumerable ItemsForSelection { get; }

    internal virtual IEnumerable? GetModelChildren(TModel model) => null;

    internal abstract Func<TModel, bool>? CurrentFilter { get; }

    private protected void OnFilterApplied(TreeDataGridRows rows, RowsFilterChange? change)
    {
        if (change is null)
            return;

        try
        {
            SelectedRowsModel?.DeselectFilteredOut(rows.IsFilteredOut);
        }
        finally
        {
            // SelectionChanged 的处理中抛出异常时也要通知 TreeDataGrid 过滤结束（否则它一直认为过滤在进行中）。
            rows.RaiseFilterChanged(change);
        }
    }

    private protected IndexPath GetEditingRow() => EditingRowProvider?.Invoke() ?? default;
}
