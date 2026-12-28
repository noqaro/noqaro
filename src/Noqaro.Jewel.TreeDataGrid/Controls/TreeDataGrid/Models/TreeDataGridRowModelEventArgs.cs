namespace Noqaro.Jewel.Controls.Models;

public class TreeDataGridRowModelEventArgs : EventArgs
{
    public TreeDataGridRowModelEventArgs(ITreeDataGridRowModel row)
    {
        Row = row;
    }

    public ITreeDataGridRowModel Row { get; set; }
}
