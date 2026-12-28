using System.Collections;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia;
using Noqaro.Jewel.Controls.Utils;

namespace Noqaro.Jewel.Controls;

public class TreeDataGridColumns : Collection<TreeDataGridColumn>,
    IReadOnlyList<TreeDataGridColumn>,
    INotifyCollectionChanged,
    INotifyPropertyChanged
{
    private bool _initialized;
    private double _viewportWidth;

    public TreeDataGridColumns()
    {
        Visible = new TreeDataGridVisibleColumns(this);
    }

    public event NotifyCollectionChangedEventHandler? CollectionChanged;

    public event PropertyChangedEventHandler? PropertyChanged;

    internal event EventHandler? LayoutInvalidated;

    internal TreeDataGridVisibleColumns Visible { get; }

    public void AddRange(IEnumerable<TreeDataGridColumn> items)
    {
        ArgumentNullException.ThrowIfNull(items);

        foreach (var item in items)
            Add(item);
    }

    public void Move(int oldIndex, int newIndex)
    {
        if (oldIndex == newIndex)
            return;

        var item = this[oldIndex];
        base.RemoveItem(oldIndex);
        base.InsertItem(newIndex, item);
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Move, item, newIndex, oldIndex));
    }

    protected override void InsertItem(int index, TreeDataGridColumn item)
    {
        ArgumentNullException.ThrowIfNull(item);
        Attach(item);
        base.InsertItem(index, item);
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Add, item, index));
    }

    protected override void RemoveItem(int index)
    {
        var item = this[index];
        base.RemoveItem(index);
        Detach(item);
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Remove, item, index));
    }

    protected override void SetItem(int index, TreeDataGridColumn item)
    {
        ArgumentNullException.ThrowIfNull(item);
        var old = this[index];
        Attach(item);
        base.SetItem(index, item);
        Detach(old);
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Replace, item, old, index));
    }

    protected override void ClearItems()
    {
        foreach (var item in this)
            Detach(item);

        base.ClearItems();
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }


    internal Size CellMeasured(int visibleIndex, int rowIndex, Size size)
    {
        var column = Visible[visibleIndex];
        _initialized = true;
        return new Size(column.CellMeasured(size.Width, rowIndex), size.Height);
    }

    internal (int index, double x) GetColumnAt(double x)
    {
        var start = 0.0;

        for (var i = 0; i < Visible.Count; ++i)
        {
            var column = Visible[i];
            var end = start + column.ActualWidth;

            if (x >= start && x < end)
                return (i, start);

            if (double.IsNaN(column.ActualWidth))
                return (-1, -1);

            start += column.ActualWidth;
        }

        return (-1, -1);
    }

    internal double GetColumnStart(int visibleIndex)
    {
        var start = 0.0;
        var known = 0.0;
        var knownCount = 0;

        for (var i = 0; i < visibleIndex; ++i)
        {
            var w = Visible[i].ActualWidth;

            if (!double.IsNaN(w))
            {
                start += w;
                known += w;
                ++knownCount;
            }
        }

        var unknown = visibleIndex - knownCount;

        if (unknown > 0)
            start += (knownCount > 0 ? known / knownCount : 100) * unknown;

        return start;
    }

    internal double GetEstimatedWidth(double constraint)
    {
        var hasStar = false;
        var totalMeasured = 0.0;
        var measuredCount = 0;
        var unmeasuredCount = 0;

        for (var i = 0; i < Visible.Count; ++i)
        {
            var column = Visible[i];

            if (column.Width.IsStar)
            {
                hasStar = true;
                totalMeasured += column.MinActualWidth;
            }
            else if (!double.IsNaN(column.ActualWidth))
            {
                totalMeasured += column.ActualWidth;
                ++measuredCount;
            }
            else
            {
                ++unmeasuredCount;
            }
        }

        // 有 * 列、且已测量的列放得下时，撑满可用宽度。
        if (hasStar && !double.IsInfinity(constraint) && totalMeasured < constraint)
            return constraint;

        // 已测量与未测量的列混合时，用已测量列的平均宽度估算未测量的列。
        if (measuredCount > 0 && unmeasuredCount > 0)
            return totalMeasured + totalMeasured / measuredCount * unmeasuredCount;

        return totalMeasured;
    }

    internal void CommitActualWidths() => UpdateColumnSizes();

    internal void ViewportChanged(Rect viewport)
    {
        if (_viewportWidth != viewport.Width)
        {
            _viewportWidth = viewport.Width;

            if (_initialized)
                UpdateColumnSizes();
        }
    }

    internal bool HasStarColumns
    {
        get
        {
            foreach (var column in Visible)
            {
                if (column.Width.IsStar)
                    return true;
            }

            return false;
        }
    }

    internal double ViewportWidth => _viewportWidth;

    internal void OnColumnPropertyChanged(TreeDataGridColumn column, AvaloniaPropertyChangedEventArgs change)
    {
        var property = change.Property;

        if (property == TreeDataGridColumn.IsVisibleProperty)
        {
            Visible.Rebuild();
            LayoutInvalidated?.Invoke(this, EventArgs.Empty);
            UpdateColumnSizes();
        }
        else if (property == TreeDataGridColumn.WidthProperty ||
                 property == TreeDataGridColumn.MinWidthProperty ||
                 property == TreeDataGridColumn.MaxWidthProperty)
        {
            if (column.IsVisible)
            {
                LayoutInvalidated?.Invoke(this, EventArgs.Empty);
                UpdateColumnSizes();
            }
        }
        else if (column.IsVisible && column.AffectsCells(property))
        {
            // 列的显示方式变了：显示中的单元格全部重新创建。
            Visible.Rebuild();
        }
    }

    internal void InvalidateCells(TreeDataGridColumn column)
    {
        if (column.IsVisible && Contains(column))
            Visible.Rebuild();
    }

    private void UpdateColumnSizes()
    {
        var totalStars = 0.0;
        var availableSpace = _viewportWidth;
        var invalidated = false;

        // 先提交非 * 列的宽度，并统计 * 的总份数。
        for (var i = 0; i < Visible.Count; ++i)
        {
            var column = Visible[i];

            if (!column.Width.IsStar)
            {
                invalidated |= column.CommitActualWidth();
                availableSpace -= NotNaN(column.ActualWidth);
            }
            else
            {
                totalStars += column.Width.Value;
            }
        }

        if (totalStars > 0)
        {
            var starWidthWasConstrained = false;
            availableSpace = Math.Max(0, availableSpace);

            // 第一遍：按份数分配。
            for (var i = 0; i < Visible.Count; ++i)
            {
                var column = Visible[i];

                if (column.Width.IsStar)
                {
                    column.CalculateStarWidth(availableSpace, totalStars);
                    starWidthWasConstrained |= column.StarWidthWasConstrained;
                }
            }

            // 有 * 列被 Min / Max 限制、且确实有空间可分时，把剩下的重新分给没被限制的 * 列。
            if (starWidthWasConstrained && MathUtilities.GreaterThan(availableSpace, 0))
            {
                for (var i = 0; i < Visible.Count; ++i)
                {
                    var column = Visible[i];

                    // 扣除刚算出的受限宽度（首次布局时上一次 ActualWidth 为 NaN）。
                    if (column.StarWidthWasConstrained)
                    {
                        availableSpace -= column.StarWidth;
                        totalStars -= column.Width.Value;
                    }
                }

                for (var i = 0; i < Visible.Count; ++i)
                {
                    var column = Visible[i];

                    if (column.Width.IsStar && !column.StarWidthWasConstrained && totalStars > 0)
                        column.CalculateStarWidth(Math.Max(0, availableSpace), totalStars);
                }
            }

            // 最后提交 * 列的宽度。
            for (var i = 0; i < Visible.Count; ++i)
            {
                var column = Visible[i];

                if (column.Width.IsStar)
                    invalidated |= column.CommitActualWidth();
            }
        }

        if (invalidated)
            LayoutInvalidated?.Invoke(this, EventArgs.Empty);
    }

    private void Attach(TreeDataGridColumn column)
    {
        if (column.Owner is { } owner && owner != this)
            throw new InvalidOperationException("The column already belongs to another TreeDataGridColumns collection.");

        column.Owner = this;
    }

    private void Detach(TreeDataGridColumn column)
    {
        if (column.Owner == this && !Contains(column))
            column.Owner = null;
    }

    private void OnCollectionChanged(NotifyCollectionChangedEventArgs e)
    {
        Visible.Rebuild();
        CollectionChanged?.Invoke(this, e);
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Count)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
    }

    private static double NotNaN(double v) => double.IsNaN(v) ? 0 : v;
}

internal sealed class TreeDataGridVisibleColumns : IReadOnlyList<TreeDataGridColumn>, INotifyCollectionChanged
{
    private static readonly NotifyCollectionChangedEventArgs s_reset = new(NotifyCollectionChangedAction.Reset);
    private readonly TreeDataGridColumns _owner;
    private readonly List<TreeDataGridColumn> _items = new();
    private readonly List<int> _columnIndexes = new();

    public TreeDataGridVisibleColumns(TreeDataGridColumns owner) => _owner = owner;

    public int Count => _items.Count;

    public TreeDataGridColumn this[int index] => _items[index];

    public event NotifyCollectionChangedEventHandler? CollectionChanged;

    public int ToColumnIndex(int visibleIndex) => _columnIndexes[visibleIndex];

    public int ToVisibleIndex(int columnIndex)
    {
        // 列数一般很少，线性查找即可。
        return _columnIndexes.IndexOf(columnIndex);
    }

    public void Rebuild()
    {
        _items.Clear();
        _columnIndexes.Clear();

        for (var i = 0; i < _owner.Count; ++i)
        {
            var column = _owner[i];

            if (column.IsVisible)
            {
                _items.Add(column);
                _columnIndexes.Add(i);
            }
        }

        CollectionChanged?.Invoke(this, s_reset);
    }

    public IEnumerator<TreeDataGridColumn> GetEnumerator() => _items.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
