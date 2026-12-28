namespace Noqaro.Jewel.Controls.Selection;

public interface ITreeDataGridRowSelection
{
    int Count { get; }

    bool SingleSelect { get; set; }

    IndexPath SelectedIndex { get; set; }

    IReadOnlyList<IndexPath> SelectedIndexes { get; }

    object? SelectedItem { get; }

    IReadOnlyList<object?> SelectedItems { get; }

    IndexPath AnchorIndex { get; set; }

    IndexPath RangeAnchorIndex { get; set; }

    void BeginBatchUpdate();

    void EndBatchUpdate();

    void Clear();

    void Deselect(IndexPath index);

    bool IsSelected(IndexPath index);

    void Select(IndexPath index);

    void SelectAll();

    void SelectRange(IndexPath start, IndexPath end);
}
