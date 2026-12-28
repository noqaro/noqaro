using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.VisualTree;
using Noqaro.Jewel.Controls.Models;
using Noqaro.Jewel.Controls.Primitives;

namespace Noqaro.Jewel.Controls.Selection;

public partial class TreeDataGridRowSelectionModel<TModel> : ITreeDataGridSelectionInteraction
{
    private const double TapThreshold = 3;
    private static readonly Point s_invalidPoint = new(double.NegativeInfinity, double.NegativeInfinity);

    private EventHandler? _viewSelectionChanged;
    private bool _raiseViewSelectionChanged;
    private Point _pressedPoint = s_invalidPoint;

    event EventHandler? ITreeDataGridSelectionInteraction.SelectionChanged
    {
        add => _viewSelectionChanged += value;
        remove => _viewSelectionChanged -= value;
    }

    bool ITreeDataGridSelectionInteraction.IsRowSelected(ITreeDataGridRowModel rowModel)
    {
        return IsSelected(rowModel.ModelIndexPath);
    }

    bool ITreeDataGridSelectionInteraction.IsRowSelected(int rowIndex)
    {
        var rows = _owner.Rows;
        return rowIndex >= 0 && rowIndex < rows.Count && IsSelected(rows.RowIndexToModelIndex(rowIndex));
    }

    void ITreeDataGridSelectionInteraction.OnKeyDown(TreeDataGrid sender, KeyEventArgs e)
    {
        if (e.Handled || sender.RowsPresenter is null || !IsNavigationSource(sender, e.Source))
            return;

        var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        var rows = _owner.Rows;

        switch (e.Key)
        {
            case Key.Up:
            case Key.Down:
            case Key.Home:
            case Key.End:
            {
                if (rows.Count == 0)
                    return;

                var current = GetCurrentRowIndex();
                var target = e.Key switch
                {
                    Key.Up => Math.Max(0, current - 1),
                    Key.Down => Math.Min(rows.Count - 1, current + 1),
                    Key.Home => 0,
                    _ => rows.Count - 1,
                };

                // 没有当前行时，↑ / ↓ 落在第一行。
                if (current < 0 && e.Key is Key.Up or Key.Down)
                    target = 0;

                if (target != current)
                    MoveCurrentRow(sender, target, shift, ctrl);
                else
                    FocusRow(sender, sender.RowsPresenter.BringIntoView(target));

                e.Handled = true;
                break;
            }
            case Key.Left:
            case Key.Right:
                // 树形数据下 ← / → 用于收起/展开和父子行导航，不再横向滚动。
                if (_owner is HierarchicalTreeDataGridSource<TModel> tree)
                {
                    if (rows.Count > 0)
                        HandleTreeArrowKey(sender, tree, e.Key == Key.Right, shift, ctrl);

                    e.Handled = true;
                }
                else if (sender.Scroll is ScrollViewer scroll)
                {
                    if (e.Key == Key.Left)
                        scroll.LineLeft();
                    else
                        scroll.LineRight();

                    e.Handled = true;
                }
                break;
            case Key.Space:
            case Key.Enter:
            {
                var current = GetCurrentRowIndex();

                if (current < 0)
                    return;

                var modelIndex = rows.RowIndexToModelIndex(current);

                if (ctrl && !SingleSelect && e.Key == Key.Space)
                {
                    if (!sender.QueryCancelSelection())
                    {
                        if (IsSelected(modelIndex))
                            Deselect(modelIndex);
                        else
                            Select(modelIndex);
                    }
                }
                else if (!IsSelected(modelIndex) || Count > 1)
                {
                    if (!sender.QueryCancelSelection())
                        SelectedIndex = modelIndex;
                }

                e.Handled = true;
                break;
            }
            case Key.A when ctrl && !shift:
                if (!SingleSelect && rows.Count > 0 && !sender.QueryCancelSelection())
                    SelectAll();
                e.Handled = !SingleSelect;
                break;
            // 小键盘 + / − 展开 / 收起当前行，* / ÷ 展开 / 收起当前行及其所有子孙（同 Avalonia TreeView）。
            case Key.Add or Key.Subtract or Key.Multiply or Key.Divide when !ctrl &&
                                                                         _owner is HierarchicalTreeDataGridSource<TModel> numpadTree:
                HandleTreeNumpadKey(sender, numpadTree, e.Key);
                e.Handled = true;
                break;
        }
    }

    private void HandleTreeArrowKey(TreeDataGrid sender, HierarchicalTreeDataGridSource<TModel> tree, bool right, bool shift, bool ctrl)
    {
        if (tree.HierarchicalRows is not { } rows)
            return;

        var current = GetCurrentRowIndex();

        if (current < 0)
            return;

        var row = rows.GetRow(current);

        if (right)
        {
            if (!row.IsExpanded)
            {
                // 收起着且有子项：展开（没有子项时不做任何事）。
                if (row.ShowExpander)
                {
                    row.Expand();
                    FocusRow(sender, sender.RowsPresenter?.BringIntoView(current));
                }
            }
            else if (current + 1 < rows.Count && rows.GetRow(current + 1).Depth > row.Depth)
            {
                // 已展开：移到第一个子行。
                MoveCurrentRow(sender, current + 1, shift, ctrl);
            }
        }
        else if (row.IsExpanded)
        {
            row.Collapse();
            FocusRow(sender, sender.RowsPresenter?.BringIntoView(rows.GetFlatIndex(row)));
        }
        else if (row.Parent is { } parent && rows.GetFlatIndex(parent) is var parentIndex and >= 0)
        {
            // 收起着或没有子项：移到父行。
            MoveCurrentRow(sender, parentIndex, shift, ctrl);
        }
    }

    private void HandleTreeNumpadKey(TreeDataGrid sender, HierarchicalTreeDataGridSource<TModel> tree, Key key)
    {
        if (tree.HierarchicalRows is not { } rows)
            return;

        var current = GetCurrentRowIndex();

        if (current < 0)
            return;

        var row = rows.GetRow(current);

        switch (key)
        {
            case Key.Add:
                row.Expand();
                break;
            case Key.Subtract:
                row.Collapse();
                break;
            case Key.Multiply:
                tree.ExpandCollapseRecursive(row, _ => true);
                break;
            default:
                tree.ExpandCollapseRecursive(row, _ => false);
                break;
        }

        // 子孙全部展开 / 收起时行视图整体重建：焦点放回当前行。
        if (!row.IsDisposed && rows.GetFlatIndex(row) is var index and >= 0)
            FocusRow(sender, sender.RowsPresenter?.BringIntoView(index));
    }

    void ITreeDataGridSelectionInteraction.OnPreviewKeyDown(TreeDataGrid sender, KeyEventArgs e)
    {
        if (e.Handled ||
            e.Key is not (Key.PageUp or Key.PageDown) ||
            sender.RowsPresenter is not { } presenter ||
            !IsNavigationSource(sender, e.Source))
        {
            return;
        }

        var rows = _owner.Rows;
        var children = presenter.RealizedElements;
        var childrenCount = children.Count;

        if (rows.Count == 0 || childrenCount == 0)
            return;

        // 翻页：当前行完整可见且不在可见区域的首/末行时先移到首/末行，否则按可见行数翻页。
        var current = Math.Max(0, GetCurrentRowIndex());
        var newIndex = 0;
        var isIndexSet = false;

        if (e.Key == Key.PageDown)
        {
            for (var i = childrenCount - 1; i >= 0; i--)
            {
                if (GetRowIndexIfFullyVisible(children[i], out var index))
                {
                    newIndex = index;
                    isIndexSet = true;
                    break;
                }
            }

            if (!(isIndexSet &&
                  current != newIndex &&
                  sender.TryGetRow(current) is { } row &&
                  IsRowFullyVisibleToUser(row)))
            {
                newIndex = childrenCount + current - 1 <= rows.Count ?
                    childrenCount + current - 2 :
                    rows.Count - 1;
            }
        }
        else
        {
            for (var i = 0; i < childrenCount; i++)
            {
                if (GetRowIndexIfFullyVisible(children[i], out var index))
                {
                    newIndex = index;
                    isIndexSet = true;
                    break;
                }
            }

            if (!(isIndexSet &&
                  current != newIndex &&
                  sender.TryGetRow(current) is { } row &&
                  IsRowFullyVisibleToUser(row)))
            {
                newIndex = isIndexSet && current - childrenCount + 2 > 0 ?
                    current - childrenCount + 2 :
                    0;
            }
        }

        newIndex = Math.Clamp(newIndex, 0, rows.Count - 1);
        MoveCurrentRow(
            sender,
            newIndex,
            e.KeyModifiers.HasFlag(KeyModifiers.Shift),
            e.KeyModifiers.HasFlag(KeyModifiers.Control));
        e.Handled = true;
    }

    void ITreeDataGridSelectionInteraction.OnPointerPressed(TreeDataGrid sender, PointerPressedEventArgs e)
    {
        // 按下时就选中：鼠标（触摸、笔的主键在抬起时选中，以免滑动滚动时误选）、
        // 且该行未选中（已选中时等抬起再改选择，以便以后拖动多行）。
        var pointerSupportSelectionOnPress = e.Pointer.Type switch
        {
            PointerType.Mouse => true,
            PointerType.Pen => e.GetCurrentPoint(null).Properties.IsRightButtonPressed,
            _ => false
        };

        if (!e.Handled &&
            pointerSupportSelectionOnPress &&
            e.Source is Control source &&
            sender.TryGetRow(source, out var row) &&
            !IsSelected(_owner.Rows.RowIndexToModelIndex(row.RowIndex)))
        {
            PointerSelect(sender, row, e);
            _pressedPoint = s_invalidPoint;
        }
        else
        {
            _pressedPoint = e.Handled || e.ClickCount > 1 ? s_invalidPoint : e.GetPosition(sender);
        }
    }

    void ITreeDataGridSelectionInteraction.OnPointerReleased(TreeDataGrid sender, PointerReleasedEventArgs e)
    {
        if (!e.Handled &&
            _pressedPoint != s_invalidPoint &&
            e.Source is Control source &&
            sender.TryGetRow(source, out var row))
        {
            var p = e.GetPosition(sender);

            if (Math.Abs(p.X - _pressedPoint.X) <= TapThreshold && Math.Abs(p.Y - _pressedPoint.Y) <= TapThreshold)
                PointerSelect(sender, row, e);
        }

        _pressedPoint = s_invalidPoint;
    }

    private void OnSourceCollectionChangeFinished()
    {
        if (_raiseViewSelectionChanged)
        {
            _raiseViewSelectionChanged = false;
            _viewSelectionChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private int GetCurrentRowIndex()
    {
        var rows = _owner.Rows;
        var index = rows.ModelIndexToRowIndex(AnchorIndex);

        if (index < 0)
            index = rows.ModelIndexToRowIndex(SelectedIndex);

        return index;
    }

    private void MoveCurrentRow(TreeDataGrid sender, int rowIndex, bool shift, bool ctrl)
    {
        var modelIndex = _owner.Rows.RowIndexToModelIndex(rowIndex);

        if (modelIndex == default)
            return;

        if (!SingleSelect && ctrl && !shift)
        {
            AnchorIndex = modelIndex;
        }
        else if (!SingleSelect && shift)
        {
            if (!sender.QueryCancelSelection())
                SelectRangeFromAnchor(rowIndex);
        }
        else if (SelectedIndex != modelIndex || Count > 1)
        {
            if (!sender.QueryCancelSelection())
                SelectedIndex = modelIndex;
        }
        else
        {
            AnchorIndex = modelIndex;
        }

        FocusRow(sender, sender.RowsPresenter?.BringIntoView(rowIndex));
    }

    private void SelectRangeFromAnchor(int rowIndex)
    {
        var rows = _owner.Rows;
        var rangeAnchor = RangeAnchorIndex;
        var from = Math.Max(rows.ModelIndexToRowIndex(rangeAnchor), 0);

        using var update = BatchUpdate();
        var o = update.Operation;
        Clear();
        SelectRowRange(o, from, rowIndex);
        o.SelectedIndex = rows.RowIndexToModelIndex(from);
        o.RangeAnchorIndex = rows.RowIndexToModelIndex(from);
        o.AnchorIndex = rows.RowIndexToModelIndex(rowIndex);
    }

    private void PointerSelect(TreeDataGrid sender, TreeDataGridRow row, PointerEventArgs e)
    {
        var point = e.GetCurrentPoint(sender);
        var commandModifiers = sender.GetPlatformSettings()?.HotkeyConfiguration.CommandModifiers ??
            KeyModifiers.Control;
        var toggle = e.KeyModifiers.HasFlag(commandModifiers);
        var range = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        var isRightButton = point.Properties.PointerUpdateKind is
            PointerUpdateKind.RightButtonPressed or PointerUpdateKind.RightButtonReleased;
        var modelIndex = _owner.Rows.RowIndexToModelIndex(row.RowIndex);

        if (modelIndex == default)
            return;

        if (isRightButton)
        {
            // 右键：未选中的行改为只选中它；已选中的行保留多选（给右键菜单用）。
            if (!IsSelected(modelIndex) && !sender.QueryCancelSelection())
                SelectedIndex = modelIndex;
        }
        else if (range && !SingleSelect)
        {
            if (!sender.QueryCancelSelection())
                SelectRangeFromAnchor(row.RowIndex);
        }
        else if (toggle && !SingleSelect)
        {
            if (!sender.QueryCancelSelection())
            {
                using var update = BatchUpdate();

                if (IsSelected(modelIndex))
                    Deselect(modelIndex);
                else
                    Select(modelIndex);

                update.Operation.AnchorIndex = modelIndex;
                update.Operation.RangeAnchorIndex = modelIndex;
            }
        }
        else if (toggle)
        {
            // 单选时 Ctrl+单击已选中的行取消选择。
            if (!sender.QueryCancelSelection())
                SelectedIndex = SelectedIndex == modelIndex ? IndexPath.Unselected : modelIndex;
        }
        else if (SelectedIndex != modelIndex || Count > 1)
        {
            if (!sender.QueryCancelSelection())
                SelectedIndex = modelIndex;
        }

        e.Handled = true;
    }

    private static bool IsNavigationSource(TreeDataGrid sender, object? source)
    {
        return source == sender || source is TreeDataGridRow or TreeDataGridCell;
    }

    internal static void FocusRow(TreeDataGrid owner, Control? control)
    {
        if (!owner.TryGetRow(control, out var row) || row.CellsPresenter is null)
            return;

        if (TopLevel.GetTopLevel(owner)?.FocusManager is { } focusManager &&
            focusManager.GetFocusedElement() is Control currentFocus &&
            owner.TryGetCell(currentFocus, out var currentCell) &&
            row.TryGetCell(currentCell.ColumnIndex) is { Focusable: true } newCell)
        {
            newCell.Focus(NavigationMethod.Directional);
            return;
        }

        foreach (var cell in row.CellsPresenter.GetRealizedElements())
        {
            if (cell.Focusable)
            {
                cell.Focus(NavigationMethod.Directional);
                return;
            }
        }
    }

    private static bool IsRowFullyVisibleToUser(TreeDataGridRow row)
    {
        if (row.FindAncestorOfType<ScrollContentPresenter>() is { } scrollContentPresenter &&
            row.TransformToVisual(scrollContentPresenter) is { } transform)
        {
            var bounds = new Rect(row.Bounds.Size).TransformToAABB(transform);
            var viewport = new Rect(scrollContentPresenter.Bounds.Size);
            return viewport.Contains(bounds.TopLeft) && viewport.Contains(bounds.BottomRight);
        }

        return false;
    }

    private static bool GetRowIndexIfFullyVisible(Control? control, out int index)
    {
        if (control is TreeDataGridRow { RowIndex: >= 0 } row && row.IsVisible && IsRowFullyVisibleToUser(row))
        {
            index = row.RowIndex;
            return true;
        }

        index = -1;
        return false;
    }
}
