using System.ComponentModel;
using System.Runtime.CompilerServices;
using Noqaro.Jewel.Controls.Selection;

namespace Noqaro.Jewel.Controls;

public abstract class TreeDataGridSource : INotifyPropertyChanged
{
    private bool _allowTriStateSorting;
    private bool _canUserResizeColumns = true;
    private bool _canUserSortColumns = true;
    private bool _showColumnHeaders = true;

    private protected TreeDataGridSource(TreeDataGridColumns? columns)
    {
        Columns = columns ?? new TreeDataGridColumns();
    }

    public IEnumerable<object> Items
    {
        get => GetUntypedItems();
        set => SetUntypedItems(value);
    }

    public TreeDataGridColumns Columns { get; }

    public abstract TreeDataGridRows Rows { get; }

    public abstract TreeDataGridSelectionModel? Selection { get; set; }

    public abstract bool IsSorted { get; }

    public abstract bool IsHierarchical { get; }

    public abstract bool IsFiltered { get; }

    public bool AllowTriStateSorting
    {
        get => _allowTriStateSorting;
        set => SetField(ref _allowTriStateSorting, value);
    }

    public bool CanUserResizeColumns
    {
        get => _canUserResizeColumns;
        set => SetField(ref _canUserResizeColumns, value);
    }

    public bool CanUserSortColumns
    {
        get => _canUserSortColumns;
        set => SetField(ref _canUserSortColumns, value);
    }

    public bool ShowColumnHeaders
    {
        get => _showColumnHeaders;
        set => SetField(ref _showColumnHeaders, value);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public abstract bool SortBy(TreeDataGridColumn column, ListSortDirection direction);

    public abstract void ClearSort(TreeDataGridColumn column);

    public int ModelIndexToRowIndex(IndexPath modelIndex) => Rows.ModelIndexToRowIndex(modelIndex);

    public IndexPath RowIndexToModelIndex(int rowIndex) => Rows.RowIndexToModelIndex(rowIndex);

    internal ITreeDataGridRowSelection? RowSelectionUntyped => Selection as ITreeDataGridRowSelection;

    internal abstract IndexPath FindModelIndex(object? item);

    internal abstract object? GetModelAt(IndexPath index);

    internal virtual void ExpandAncestors(IndexPath index)
    {
    }

    internal bool IsFilteredOut(IndexPath index) => IsFiltered && Rows.IsFilteredOut(index);

    internal Func<IndexPath>? EditingRowProvider { get; set; }

    internal virtual void ReleaseHeldRows()
    {
    }

    private protected abstract IEnumerable<object> GetUntypedItems();

    private protected abstract void SetUntypedItems(IEnumerable<object> items);

    private protected void RaisePropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }

    private void SetField(ref bool field, bool value, [CallerMemberName] string? propertyName = null)
    {
        if (field != value)
        {
            field = value;
            RaisePropertyChanged(propertyName);
        }
    }
}
