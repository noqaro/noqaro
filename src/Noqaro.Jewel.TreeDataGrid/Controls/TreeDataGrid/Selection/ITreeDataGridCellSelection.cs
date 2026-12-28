namespace Noqaro.Jewel.Controls.Selection;

public interface ITreeDataGridCellSelection
{
    CellIndex SelectedIndex { get; set; }

    IReadOnlyList<CellIndex> SelectedIndexes { get; }

    bool IsSelected(CellIndex index);
}
