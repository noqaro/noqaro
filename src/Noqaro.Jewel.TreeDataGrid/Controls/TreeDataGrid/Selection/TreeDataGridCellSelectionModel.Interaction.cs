using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;

using Noqaro.Jewel.Controls.Primitives;

namespace Noqaro.Jewel.Controls.Selection;

public partial class TreeDataGridCellSelectionModel<TModel> : ITreeDataGridSelectionInteraction
{
    private const double TapThreshold = 3;
    private static readonly Point s_invalidPoint = new(double.NegativeInfinity, double.NegativeInfinity);

    private EventHandler? _viewSelectionChanged;
    private Point _pressedPoint = s_invalidPoint;
    private TreeDataGrid? _dragOwner;
    private (int Column, int Row) _dragStart;
    private Point _dragPoint;
    private bool _dragging;
    private DispatcherTimer? _autoScrollTimer;

    event EventHandler? ITreeDataGridSelectionInteraction.SelectionChanged
    {
        add => _viewSelectionChanged += value;
        remove => _viewSelectionChanged -= value;
    }

    bool ITreeDataGridSelectionInteraction.IsCellSelected(int columnIndex, int rowIndex)
    {
        var rows = _owner.Rows;
        return rowIndex >= 0 && rowIndex < rows.Count && IsSelected(columnIndex, rows.RowIndexToModelIndex(rowIndex));
    }

    void ITreeDataGridSelectionInteraction.OnKeyDown(TreeDataGrid sender, KeyEventArgs e)
    {
        if (e.Handled || sender.RowsPresenter is null || !IsNavigationSource(sender, e.Source))
            return;

        var rows = _owner.Rows;
        var visible = _owner.Columns.Visible;

        if (rows.Count == 0 || visible.Count == 0)
            return;

        var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        var (column, row) = GetCurrent();
        var (movingColumn, movingRow) = shift ? GetExtent() : (column, row);
        var visibleColumn = Math.Max(0, visible.ToVisibleIndex(movingColumn));

        switch (e.Key)
        {
            case Key.Up:
            case Key.Down:
            case Key.Left:
            case Key.Right:
            case Key.Home:
            case Key.End:
            {
                var (targetVisibleColumn, targetRow) = e.Key switch
                {
                    Key.Up => (visibleColumn, movingRow - 1),
                    Key.Down => (visibleColumn, movingRow + 1),
                    Key.Left => (visibleColumn - 1, movingRow),
                    Key.Right => (visibleColumn + 1, movingRow),
                    Key.Home when ctrl => (0, 0),
                    Key.Home => (0, movingRow),
                    Key.End when ctrl => (visible.Count - 1, rows.Count - 1),
                    _ => (visible.Count - 1, movingRow),
                };

                // 没有当前单元格时落在第一格。
                if (row < 0)
                    (targetVisibleColumn, targetRow) = (0, 0);

                targetVisibleColumn = Math.Clamp(targetVisibleColumn, 0, visible.Count - 1);
                targetRow = Math.Clamp(targetRow, 0, rows.Count - 1);
                MoveTo(sender, visible.ToColumnIndex(targetVisibleColumn), targetRow, shift && row >= 0);
                e.Handled = true;
                break;
            }
            case Key.A when ctrl && !shift:
                if (!SingleSelect && !sender.QueryCancelSelection())
                    SelectAll();
                e.Handled = !SingleSelect;
                break;
            case Key.Space when !ctrl && !shift:
                // 当前单元格是可写勾选框时直接切换。
                if (row >= 0 && column >= 0 && FocusCell(sender, column, row) is TreeDataGridCheckBoxCell checkBox)
                {
                    checkBox.Toggle();
                    e.Handled = true;
                }
                break;
            // 小键盘 + / − 展开 / 收起当前行，* / ÷ 展开 / 收起当前行及其所有子孙（同按行选择）。
            case Key.Add or Key.Subtract or Key.Multiply or Key.Divide when !ctrl &&
                                                                         _owner is HierarchicalTreeDataGridSource<TModel> tree:
                if (row >= 0)
                    HandleTreeNumpadKey(sender, tree, e.Key, column, row);
                e.Handled = true;
                break;
        }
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

        if (rows.Count == 0 || _owner.Columns.Visible.Count == 0)
            return;

        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        var (column, row) = GetCurrent();
        var (movingColumn, movingRow) = shift && row >= 0 ? GetExtent() : (column, row);

        if (movingColumn < 0)
            movingColumn = _owner.Columns.Visible.ToColumnIndex(0);

        // 同一列按完整显示的行数翻页，列不变。
        var page = Math.Max(1, CountFullyVisibleRows(presenter) - 1);
        var target = e.Key == Key.PageDown ? movingRow + page : movingRow - page;
        MoveTo(sender, movingColumn, Math.Clamp(target, 0, rows.Count - 1), shift && row >= 0);
        e.Handled = true;
    }

    void ITreeDataGridSelectionInteraction.OnPointerPressed(TreeDataGrid sender, PointerPressedEventArgs e)
    {
        _pressedPoint = s_invalidPoint;

        if (e.Handled || e.Source is not Control source || !sender.TryGetCell(source, out var cell))
            return;

        var point = e.GetCurrentPoint(sender);
        var isRight = point.Properties.PointerUpdateKind == PointerUpdateKind.RightButtonPressed;

        // 鼠标按下就选中（触摸、笔的主键在抬起时选中，以免滑动滚动时误选）。
        var selectOnPress = e.Pointer.Type switch
        {
            PointerType.Mouse => true,
            PointerType.Pen => point.Properties.IsRightButtonPressed,
            _ => false,
        };

        if (!selectOnPress)
        {
            _pressedPoint = e.GetPosition(sender);
            return;
        }

        PointerSelect(sender, cell, isRight, e.KeyModifiers.HasFlag(KeyModifiers.Shift));

        // 左键按下：多选时开始准备拖动框选（移动超过 3px 才算拖动）。
        if (!isRight && point.Properties.IsLeftButtonPressed && !SingleSelect)
        {
            var anchor = GetCurrent();
            _dragOwner = sender;
            _dragStart = anchor.Column >= 0 ? anchor : (cell.ColumnIndex, cell.RowIndex);
            _dragPoint = e.GetPosition(sender);
            _pressedPoint = _dragPoint;
            _dragging = false;
        }

        e.Handled = true;
    }

    void ITreeDataGridSelectionInteraction.OnPointerMoved(TreeDataGrid sender, PointerEventArgs e)
    {
        if (_dragOwner != sender || !e.GetCurrentPoint(sender).Properties.IsLeftButtonPressed)
            return;

        var p = e.GetPosition(sender);

        if (!_dragging)
        {
            if (Math.Abs(p.X - _pressedPoint.X) <= TapThreshold && Math.Abs(p.Y - _pressedPoint.Y) <= TapThreshold)
                return;

            _dragging = true;
            e.Pointer.Capture(sender);
        }

        _dragPoint = p;
        UpdateDragSelection(sender);
        UpdateAutoScroll(sender);
        e.Handled = true;
    }

    void ITreeDataGridSelectionInteraction.OnPointerReleased(TreeDataGrid sender, PointerReleasedEventArgs e)
    {
        var pressed = _pressedPoint;
        var wasDragging = _dragging;
        EndDrag(e.Pointer);

        if (wasDragging || e.Handled || pressed == s_invalidPoint || e.Pointer.Type == PointerType.Mouse)
            return;

        // 触摸、笔：抬起时、在点击范围内才选中。
        if (e.Source is Control source && sender.TryGetCell(source, out var cell))
        {
            var p = e.GetPosition(sender);

            if (Math.Abs(p.X - pressed.X) <= TapThreshold && Math.Abs(p.Y - pressed.Y) <= TapThreshold)
                PointerSelect(sender, cell, isRight: false, range: e.KeyModifiers.HasFlag(KeyModifiers.Shift));
        }
    }

    private void RaiseViewSelectionChanged() => _viewSelectionChanged?.Invoke(this, EventArgs.Empty);

    private (int Column, int Row) GetCurrent()
    {
        var current = SelectedIndex;

        if (current.ColumnIndex < 0)
            return (-1, -1);

        var row = _owner.Rows.ModelIndexToRowIndex(current.RowIndex);
        return row < 0 ? (-1, -1) : (current.ColumnIndex, row);
    }

    private (int Column, int Row) GetExtent()
    {
        var extent = Extent;

        if (extent.ColumnIndex >= 0 && _owner.Rows.ModelIndexToRowIndex(extent.RowIndex) is var row and >= 0)
            return (extent.ColumnIndex, row);

        return GetCurrent();
    }

    private void MoveTo(TreeDataGrid sender, int column, int row, bool extend)
    {
        var (currentColumn, currentRow) = GetCurrent();

        if (!sender.QueryCancelSelection())
        {
            if (extend && !SingleSelect)
                SelectRect(currentColumn, currentRow, column, row);
            else
                SelectSingle(column, _owner.Rows.RowIndexToModelIndex(row));
        }

        // 焦点在当前单元格（锚点）上；Shift 扩展时把移动的一角滚入视图。
        var (focusColumn, focusRow) = GetCurrent();

        if (extend && !SingleSelect)
            BringCellIntoView(sender, column, row);

        if (focusColumn >= 0)
            FocusCell(sender, focusColumn, focusRow, bringIntoView: !(extend && !SingleSelect));
    }

    private void PointerSelect(TreeDataGrid sender, TreeDataGridCell cell, bool isRight, bool range)
    {
        var column = cell.ColumnIndex;
        var row = cell.RowIndex;
        var modelIndex = _owner.Rows.RowIndexToModelIndex(row);

        if (modelIndex == default)
            return;

        if (isRight)
        {
            // 右键：未选中的格子改为只选中它；已选中的格子保留选区（给右键菜单用）。
            if (!IsSelected(column, modelIndex) && !sender.QueryCancelSelection())
                SelectSingle(column, modelIndex);
        }
        else if (range && !SingleSelect && GetCurrent() is { Column: >= 0 } current)
        {
            if (!sender.QueryCancelSelection())
                SelectRect(current.Column, current.Row, column, row);
        }
        else if (SelectedIndex != new CellIndex(column, modelIndex) || Count > 1)
        {
            // Ctrl+单击同单击（官方只支持一个矩形区域）。
            if (!sender.QueryCancelSelection())
                SelectSingle(column, modelIndex);
        }
    }

    private void UpdateDragSelection(TreeDataGrid sender)
    {
        if (sender.RowsPresenter is not { } presenter || HitTestCell(sender, presenter, _dragPoint) is not { } target)
            return;

        var extent = GetExtent();

        if (target != extent || SelectedIndex.ColumnIndex < 0)
            SelectRect(_dragStart.Column, _dragStart.Row, target.Column, target.Row);
    }

    private (int Column, int Row)? HitTestCell(TreeDataGrid sender, TreeDataGridRowsPresenter presenter, Point p)
    {
        var rows = presenter.GetRealizedElements().OfType<TreeDataGridRow>().Where(r => r.RowIndex >= 0 && r.IsVisible).ToList();

        if (rows.Count == 0)
            return null;

        TreeDataGridRow? best = null;
        var bestDistance = double.PositiveInfinity;

        foreach (var r in rows)
        {
            if (r.TranslatePoint(default, sender) is not { } origin)
                continue;

            var top = origin.Y;
            var bottom = top + r.Bounds.Height;
            var distance = p.Y < top ? top - p.Y : p.Y > bottom ? p.Y - bottom : 0;

            if (distance < bestDistance || (distance == bestDistance && best is not null && r.RowIndex > best.RowIndex == p.Y > bottom))
            {
                best = r;
                bestDistance = distance;
            }
        }

        if (best?.CellsPresenter is not { } cells)
            return null;

        TreeDataGridCell? bestCell = null;
        bestDistance = double.PositiveInfinity;

        foreach (var c in cells.GetRealizedElements().OfType<TreeDataGridCell>())
        {
            if (c.ColumnIndex < 0 || !c.IsVisible || c.TranslatePoint(default, sender) is not { } origin)
                continue;

            var left = origin.X;
            var right = left + c.Bounds.Width;
            var distance = p.X < left ? left - p.X : p.X > right ? p.X - right : 0;

            if (distance < bestDistance)
            {
                bestCell = c;
                bestDistance = distance;
            }
        }

        return bestCell is null ? null : (bestCell.ColumnIndex, best.RowIndex);
    }

    private void UpdateAutoScroll(TreeDataGrid sender)
    {
        if (GetAutoScrollDelta(sender) == default)
        {
            _autoScrollTimer?.Stop();
            return;
        }

        // 指针移动时先滚一步；指针停在外面不动时由定时器继续滚动。
        AutoScrollStep(sender);
        _autoScrollTimer ??= new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(16) };
        _autoScrollTimer.Tick -= OnAutoScrollTick;
        _autoScrollTimer.Tick += OnAutoScrollTick;

        if (!_autoScrollTimer.IsEnabled)
            _autoScrollTimer.Start();
    }

    private void OnAutoScrollTick(object? sender, EventArgs e)
    {
        if (_dragOwner is not { } owner || !_dragging || !AutoScrollStep(owner))
            _autoScrollTimer?.Stop();
    }

    private bool AutoScrollStep(TreeDataGrid owner)
    {
        if (owner.Scroll is not ScrollViewer scroll)
            return false;

        var delta = GetAutoScrollDelta(owner);

        if (delta == default)
            return false;

        var max = new Vector(
            Math.Max(0, scroll.Extent.Width - scroll.Viewport.Width),
            Math.Max(0, scroll.Extent.Height - scroll.Viewport.Height));
        var offset = scroll.Offset + delta;
        scroll.Offset = new Vector(Math.Clamp(offset.X, 0, max.X), Math.Clamp(offset.Y, 0, max.Y));
        owner.UpdateLayout();
        UpdateDragSelection(owner);
        return true;
    }

    private Vector GetAutoScrollDelta(TreeDataGrid sender)
    {
        if (sender.RowsPresenter?.FindAncestorOfType<ScrollContentPresenter>() is not { } viewport ||
            viewport.TranslatePoint(default, sender) is not { } origin)
        {
            return default;
        }

        var bounds = new Rect(origin, viewport.Bounds.Size);
        var p = _dragPoint;

        static double Speed(double outside) => outside <= 0 ? 0 : Math.Min(40, 2 + outside * 0.5);

        var dx = p.X < bounds.Left ? -Speed(bounds.Left - p.X) : p.X > bounds.Right ? Speed(p.X - bounds.Right) : 0;
        var dy = p.Y < bounds.Top ? -Speed(bounds.Top - p.Y) : p.Y > bounds.Bottom ? Speed(p.Y - bounds.Bottom) : 0;
        return new Vector(dx, dy);
    }

    private void EndDrag(IPointer pointer)
    {
        if (_dragging && pointer.Captured is Visual captured && captured == _dragOwner)
            pointer.Capture(null);

        _autoScrollTimer?.Stop();
        _dragOwner = null;
        _dragging = false;
    }

    private void HandleTreeNumpadKey(TreeDataGrid sender, HierarchicalTreeDataGridSource<TModel> tree, Key key, int column, int row)
    {
        if (tree.HierarchicalRows is not { } rows)
            return;

        var model = rows.GetRow(row);

        switch (key)
        {
            case Key.Add:
                model.Expand();
                break;
            case Key.Subtract:
                model.Collapse();
                break;
            case Key.Multiply:
                tree.ExpandCollapseRecursive(model, _ => true);
                break;
            default:
                tree.ExpandCollapseRecursive(model, _ => false);
                break;
        }

        if (!model.IsDisposed && rows.GetFlatIndex(model) is var index and >= 0)
            FocusCell(sender, column, index);
    }

    private TreeDataGridCell? FocusCell(TreeDataGrid sender, int column, int row, bool bringIntoView = true)
    {
        var cell = bringIntoView ? BringCellIntoView(sender, column, row) : sender.TryGetCell(column, row) as TreeDataGridCell;

        if (cell is { Focusable: true })
            cell.Focus(NavigationMethod.Directional);

        return cell;
    }

    private TreeDataGridCell? BringCellIntoView(TreeDataGrid sender, int column, int row)
    {
        if (sender.RowsPresenter?.BringIntoView(row) is not TreeDataGridRow r)
            return null;

        if (r.CellsPresenter is { } cells && _owner.Columns.Visible.ToVisibleIndex(column) is var visibleIndex and >= 0)
            cells.BringIntoView(visibleIndex);

        return r.TryGetCell(column) as TreeDataGridCell;
    }

    private static int CountFullyVisibleRows(TreeDataGridRowsPresenter presenter)
    {
        if (presenter.FindAncestorOfType<ScrollContentPresenter>() is not { } viewport)
            return 1;

        var count = 0;
        var bounds = new Rect(viewport.Bounds.Size);

        foreach (var element in presenter.GetRealizedElements())
        {
            if (element is TreeDataGridRow { RowIndex: >= 0, IsVisible: true } row &&
                row.TransformToVisual(viewport) is { } transform &&
                bounds.Contains(new Rect(row.Bounds.Size).TransformToAABB(transform)))
            {
                ++count;
            }
        }

        return Math.Max(1, count);
    }

    private static bool IsNavigationSource(TreeDataGrid sender, object? source)
    {
        return source == sender || source is TreeDataGridRow or TreeDataGridCell;
    }
}
