using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Metadata;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Noqaro.Jewel.Controls.Models;
using Noqaro.Jewel.Controls.Selection;

namespace Noqaro.Jewel.Controls.Primitives;

[PseudoClasses(":selected", ":editing")]
public abstract class TreeDataGridCell : TemplatedControl
{
    public static readonly DirectProperty<TreeDataGridCell, bool> IsSelectedProperty =
        AvaloniaProperty.RegisterDirect<TreeDataGridCell, bool>(
            nameof(IsSelected),
            o => o.IsSelected);

    public static readonly DirectProperty<TreeDataGridCell, bool> IsEditingProperty =
        AvaloniaProperty.RegisterDirect<TreeDataGridCell, bool>(
            nameof(IsEditing),
            o => o.IsEditing);

    public static readonly StyledProperty<HorizontalAlignment> HorizontalContentAlignmentProperty =
        ContentControl.HorizontalContentAlignmentProperty.AddOwner<TreeDataGridCell>();

    public static readonly StyledProperty<VerticalAlignment> VerticalContentAlignmentProperty =
        ContentControl.VerticalContentAlignmentProperty.AddOwner<TreeDataGridCell>();

    private static readonly Point s_invalidPoint = new(double.NaN, double.NaN);

    private bool _isSelected;
    private bool _isEditing;
    private TreeDataGrid? _treeDataGrid;
    private TreeDataGridExpanderCell? _ownerCell;
    private Point _tapPressedPoint = s_invalidPoint;
    private bool _selectedBeforeGesture;
    private bool _focusCheckPending;

    static TreeDataGridCell()
    {
        FocusableProperty.OverrideDefaultValue<TreeDataGridCell>(true);
    }

    public int ColumnIndex { get; private set; } = -1;

    public int RowIndex { get; private set; } = -1;

    public bool IsEditing
    {
        get => _isEditing;
        private set => SetAndRaise(IsEditingProperty, ref _isEditing, value);
    }

    public ITreeDataGridCellModel? Model { get; private set; }

    internal TreeDataGridExpanderCell? OwnerCell
    {
        get => _ownerCell;
        set
        {
            _ownerCell = value;

            if (value is not null)
                Focusable = false;
            else
                ClearValue(FocusableProperty);
        }
    }

    public bool IsSelected
    {
        get => _isSelected;
        private set => SetAndRaise(IsSelectedProperty, ref _isSelected, value);
    }

    public bool IsEffectivelySelected => IsSelected || this.FindAncestorOfType<TreeDataGridRow>()?.IsSelected == true;

    public HorizontalAlignment HorizontalContentAlignment
    {
        get => GetValue(HorizontalContentAlignmentProperty);
        set => SetValue(HorizontalContentAlignmentProperty, value);
    }

    public VerticalAlignment VerticalContentAlignment
    {
        get => GetValue(VerticalContentAlignmentProperty);
        set => SetValue(VerticalContentAlignmentProperty, value);
    }

    internal TreeDataGrid? Owner => _treeDataGrid;

    public virtual void Realize(
        TreeDataGridElementFactory factory,
        ITreeDataGridSelectionInteraction? selection,
        ITreeDataGridCellModel model,
        int columnIndex,
        int rowIndex)
    {
        if (ColumnIndex >= 0 || RowIndex >= 0)
            throw new InvalidOperationException("Cell is already realized.");
        if (columnIndex < 0)
            throw new IndexOutOfRangeException("Invalid column index.");
        if (rowIndex < 0)
            throw new IndexOutOfRangeException("Invalid row index.");

        ColumnIndex = columnIndex;
        RowIndex = rowIndex;
        Model = model;
        HorizontalContentAlignment = model.HorizontalContentAlignment;
        VerticalContentAlignment = model.VerticalContentAlignment;
        IsSelected = selection?.IsCellSelected(columnIndex, rowIndex) ?? false;

        if (_ownerCell is null)
            _treeDataGrid?.RaiseCellPrepared(this, columnIndex, RowIndex);
    }

    public virtual void Unrealize()
    {
        if (IsEditing && _ownerCell is null)
            CancelEdit(restoreFocus: false);

        if (_ownerCell is null)
            _treeDataGrid?.RaiseCellClearing(this, ColumnIndex, RowIndex);

        ColumnIndex = RowIndex = -1;
        Model = null;
    }

    internal bool BeginEdit(string? initialText = null)
    {
        if (IsEditing)
            return true;

        if (_ownerCell is not null ||
            Model is not { CanEdit: true } ||
            ColumnIndex < 0 ||
            !IsEffectivelyEnabled)
        {
            return false;
        }

        if (_treeDataGrid is { } grid && !grid.OnCellBeginningEdit(this))
            return false;

        EnterEditingState();
        OnBeginEdit(initialText);

        // 部分在视口外的单元格（如双击右边露出一半的列）整个滚入视图（表格的 ScrollViewer 不随焦点自动滚动）。
        this.BringIntoView();
        return true;
    }

    internal bool CommitEdit(NavigationMethod focusMethod = NavigationMethod.Unspecified)
    {
        if (!IsEditing)
            return false;

        if (!OnCommitEdit(out var changed))
            return false;

        EndEditCore(restoreFocus: true, focusMethod);

        if (changed)
            RaiseCellValueChanged();

        return true;
    }

    internal bool CancelEdit(bool restoreFocus = true, NavigationMethod focusMethod = NavigationMethod.Unspecified)
    {
        if (!IsEditing)
            return false;

        OnCancelEdit();
        EndEditCore(restoreFocus, focusMethod);
        return true;
    }

    internal void CommitOrCancelEdit()
    {
        if (IsEditing && !CommitEdit())
            CancelEdit();
    }

    internal void EnterEditingState()
    {
        IsEditing = true;
        PseudoClasses.Set(":editing", true);
    }

    internal void LeaveEditingState()
    {
        IsEditing = false;
        PseudoClasses.Set(":editing", false);
    }

    internal virtual void OnBeginEdit(string? initialText)
    {
    }

    internal virtual bool OnCommitEdit(out bool changed)
    {
        changed = false;
        return true;
    }

    internal virtual void OnCancelEdit()
    {
    }

    internal virtual void OnEndEdit()
    {
    }

    protected void SubscribeToModelChanges()
    {
        if (Model is INotifyPropertyChanged inpc)
            inpc.PropertyChanged += OnModelPropertyChanged;
    }

    protected void UnsubscribeFromModelChanges()
    {
        if (Model is INotifyPropertyChanged inpc)
            inpc.PropertyChanged -= OnModelPropertyChanged;
    }

    protected void RaiseCellValueChanged()
    {
        if (_ownerCell is not null)
            _ownerCell.RaiseCellValueChanged();
        else if (ColumnIndex != -1 && RowIndex != -1)
            _treeDataGrid?.RaiseCellValueChanged(this, ColumnIndex, RowIndex);
    }

    protected virtual void OnModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
    }

    protected override void OnAttachedToLogicalTree(LogicalTreeAttachmentEventArgs e)
    {
        _treeDataGrid = this.FindLogicalAncestorOfType<TreeDataGrid>();
        base.OnAttachedToLogicalTree(e);
    }

    protected override void OnDetachedFromLogicalTree(LogicalTreeAttachmentEventArgs e)
    {
        if (IsEditing && _ownerCell is null)
            CancelEdit(restoreFocus: false);

        _treeDataGrid = null;
        base.OnDetachedFromLogicalTree(e);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);

        // 单元格可能在加入可视树之前就绑定了：这时在这里补发 CellPrepared。
        if (_treeDataGrid is not null && _ownerCell is null && ColumnIndex >= 0 && RowIndex >= 0)
            _treeDataGrid.RaiseCellPrepared(this, ColumnIndex, RowIndex);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        // DPI 缩放下单元格文字有时被截断，宽度多留 1 像素。
        return base.MeasureOverride(availableSize).Inflate(new Thickness(1, 0));
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        if (change.Property == IsSelectedProperty)
            PseudoClasses.Set(":selected", IsSelected);

        base.OnPropertyChanged(change);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);

        if (e.Handled || _ownerCell is not null || Model is null)
            return;

        if (IsEditing)
        {
            switch (e.Key)
            {
                case Key.Enter when e.KeyModifiers == KeyModifiers.None:
                    // 提交并留在原单元格；写不进去时留在编辑状态。
                    CommitEdit(NavigationMethod.Directional);
                    e.Handled = true;
                    break;
                case Key.Escape:
                    // 标为已处理：编辑框在对话框里时，Esc 不会顺带关掉对话框。
                    CancelEdit(focusMethod: NavigationMethod.Directional);
                    e.Handled = true;
                    break;
                case Key.Tab:
                    // 提交后焦点照常离开表格；写不进去时不离开、留在编辑状态。
                    if (!CommitEdit(NavigationMethod.Tab))
                        e.Handled = true;
                    break;
            }
        }
        else if (e.Key == Key.F2 && e.KeyModifiers == KeyModifiers.None && e.Source == this)
        {
            if (_treeDataGrid?.TryBeginEditFromGesture(this, BeginEditGestures.F2, null) ?? BeginEditIfGesture(BeginEditGestures.F2, IsEffectivelySelected, null))
                e.Handled = true;
        }
    }

    protected override void OnTextInput(TextInputEventArgs e)
    {
        base.OnTextInput(e);

        if (e.Handled ||
            _ownerCell is not null ||
            IsEditing ||
            e.Source != this ||
            e.Text is not { Length: > 0 } text ||
            char.IsControl(text[0]))
        {
            return;
        }

        if (_treeDataGrid?.TryBeginEditFromGesture(this, BeginEditGestures.TextInput, text) ?? BeginEditIfGesture(BeginEditGestures.TextInput, IsEffectivelySelected, text))
            e.Handled = true;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        _tapPressedPoint = s_invalidPoint;

        if (_ownerCell is not null || IsEditing || Model is null)
            return;

        var point = e.GetCurrentPoint(this);

        // 记下这次操作之前是否已选中（WhenSelected）：选择在 TreeDataGrid 上处理，晚于这里。双击的第二下沿用第一下之前的状态。
        if (e.ClickCount <= 1)
            _selectedBeforeGesture = IsEffectivelySelected;

        if (!e.Handled &&
            point.Properties.IsLeftButtonPressed &&
            e.KeyModifiers == KeyModifiers.None &&
            e.ClickCount <= 1 &&
            !IsInsideInteractiveControl(e.Source))
        {
            _tapPressedPoint = e.GetPosition(null);
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);

        var pressed = _tapPressedPoint;
        _tapPressedPoint = s_invalidPoint;

        if (e.Handled || double.IsNaN(pressed.X) || IsEditing || Model is not { CanEdit: true } model ||
            !model.EditGestures.HasFlag(BeginEditGestures.Tap) ||
            e.InitialPressMouseButton != MouseButton.Left)
        {
            return;
        }

        var tapSize = TopLevel.GetTopLevel(this)?.GetPlatformSettings()?.GetTapSize(e.Pointer.Type) ?? new Size(4, 4);
        var tapRect = new Rect(pressed, default(Size)).Inflate(new Thickness(tapSize.Width, tapSize.Height));

        if (new Rect(Bounds.Size).ContainsExclusive(e.GetPosition(this)) && tapRect.ContainsExclusive(e.GetPosition(null)))
        {
            // 单击进入编辑：选择照常在 TreeDataGrid 上处理（不标记已处理）。
            BeginEditIfGesture(BeginEditGestures.Tap, _selectedBeforeGesture, null);
        }
    }

    protected override void OnDoubleTapped(TappedEventArgs e)
    {
        base.OnDoubleTapped(e);

        if (e.Handled || _ownerCell is not null || IsEditing || IsInsideInteractiveControl(e.Source))
            return;

        if (BeginEditIfGesture(BeginEditGestures.DoubleTap, _selectedBeforeGesture, null))
            e.Handled = true;
    }

    protected override void OnLostFocus(FocusChangedEventArgs e)
    {
        base.OnLostFocus(e);

        // 焦点离开时提交。等这一轮焦点变化结束再判断：焦点可能进入编辑模板里控件的弹出层（画在窗口覆盖层上，不是可视子元素）。
        if (IsEditing && _ownerCell is null && !_focusCheckPending)
        {
            _focusCheckPending = true;
            Dispatcher.UIThread.Post(CheckFocusAfterLostFocus, DispatcherPriority.Input);
        }
    }

    internal bool BeginEditIfGesture(BeginEditGestures gesture, bool wasSelected, string? initialText)
    {
        return CanBeginEditWithGesture(gesture, wasSelected) && BeginEdit(initialText);
    }

    internal bool CanBeginEditWithGesture(BeginEditGestures gesture, bool wasSelected)
    {
        if (IsEditing || Model is not { CanEdit: true } model || !IsEffectivelyEnabled)
            return false;

        var gestures = model.EditGestures;

        if (!gestures.HasFlag(gesture))
            return false;

        return !gestures.HasFlag(BeginEditGestures.WhenSelected) || wasSelected;
    }

    internal virtual void UpdateRowIndex(int index)
    {
        if (RowIndex == -1)
            throw new InvalidOperationException("Cell is not realized.");

        RowIndex = index;
    }

    internal void UpdateSelection(ITreeDataGridSelectionInteraction? selection)
    {
        IsSelected = selection?.IsCellSelected(ColumnIndex, RowIndex) ?? false;
    }

    internal bool IsFocusWithinCell()
    {
        if (IsKeyboardFocusWithin)
            return true;

        return TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is ILogical focused &&
            this.IsLogicalAncestorOf(focused);
    }

    private void CheckFocusAfterLostFocus()
    {
        _focusCheckPending = false;

        if (!IsEditing || IsFocusWithinCell())
            return;

        // 窗口失去焦点（切到别的窗口）时焦点管理器里没有焦点元素：不算离开单元格，回来后继续编辑。
        if (TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is null)
            return;

        // 写不进去时放弃输入、恢复原值，避免失焦后仍停留在编辑状态。
        CommitOrCancelEdit();
    }

    private void EndEditCore(bool restoreFocus, NavigationMethod focusMethod)
    {
        restoreFocus &= IsFocusWithinCell();
        LeaveEditingState();
        OnEndEdit();
        _treeDataGrid?.OnCellEndedEdit(this);

        // 焦点原在编辑框里时回到单元格。
        if (restoreFocus)
            Focus(focusMethod);
    }

    private bool IsInsideInteractiveControl(object? source)
    {
        for (var v = source as Visual; v is not null && v != this; v = v.GetVisualParent())
        {
            if (v is Button)
                return true;
        }

        return false;
    }
}
