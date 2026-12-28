using System.Collections;
using System.ComponentModel;

namespace Noqaro.Jewel.Controls.Selection;

public abstract class TreeDataGridSelectionModel : INotifyPropertyChanged
{
    protected TreeDataGridSelectionModel()
    {
    }

    public abstract bool IsCellSelectionModel { get; }

    public abstract bool SingleSelect { get; set; }

    public abstract IEnumerable? Source { get; set; }

    public event EventHandler<TreeDataGridSelectionChangedEventArgs>? SelectionChanged;

    public event EventHandler<TreeDataGridIndexesChangedEventArgs>? IndexesChanged;

    public event EventHandler<TreeDataGridItemsResetEventArgs>? SourceReset;

    public event PropertyChangedEventHandler? PropertyChanged;

    private protected bool HasSelectionChangedHandlers => SelectionChanged is not null;

    protected void RaiseSelectionChanged(TreeDataGridSelectionChangedEventArgs e) => SelectionChanged?.Invoke(this, e);

    protected void RaiseIndexesChanged(TreeDataGridIndexesChangedEventArgs e) => IndexesChanged?.Invoke(this, e);

    protected void RaiseSourceReset(TreeDataGridItemsResetEventArgs e) => SourceReset?.Invoke(this, e);

    protected void RaisePropertyChanged(string propertyName)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
