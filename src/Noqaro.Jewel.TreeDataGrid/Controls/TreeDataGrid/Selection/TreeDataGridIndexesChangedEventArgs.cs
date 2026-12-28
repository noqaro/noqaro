namespace Noqaro.Jewel.Controls.Selection;

public class TreeDataGridIndexesChangedEventArgs : EventArgs
{
    public TreeDataGridIndexesChangedEventArgs(IndexPath parentIndex, int startIndex, int endIndex, int delta)
    {
        ParentIndex = parentIndex;
        StartIndex = startIndex;
        EndIndex = endIndex;
        Delta = delta;
    }

    public IndexPath ParentIndex { get; }

    public int StartIndex { get; }

    public int EndIndex { get; }

    public int Delta { get; }
}

public class TreeDataGridItemsResetEventArgs : EventArgs
{
    public TreeDataGridItemsResetEventArgs(IndexPath parentIndex)
    {
        ParentIndex = parentIndex;
    }

    public IndexPath ParentIndex { get; }
}
