using System.Collections;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Metadata;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Metadata;
using Avalonia.Styling;
using Avalonia.Threading;
using Noqaro.Jewel.Assists;
using Noqaro.Jewel.Controls.Utils;
using Avalonia.VisualTree;
using Noqaro.Jewel.Controls.Primitives;
using Noqaro.Jewel.Controls.Selection;

namespace Noqaro.Jewel.Controls;

[TemplatePart("PART_ScrollViewer", typeof(ScrollViewer))]
[TemplatePart("PART_RowsPresenter", typeof(TreeDataGridRowsPresenter))]
[PseudoClasses(":empty")]
public partial class TreeDataGrid : TemplatedControl, ICustomKeyboardNavigation, ISpeedSearchTarget
{
    public static readonly StyledProperty<bool> AllowTriStateSortingProperty =
        AvaloniaProperty.Register<TreeDataGrid, bool>(nameof(AllowTriStateSorting));

    public static readonly StyledProperty<bool> CanUserResizeColumnsProperty =
        AvaloniaProperty.Register<TreeDataGrid, bool>(nameof(CanUserResizeColumns), true);

    public static readonly StyledProperty<bool> CanUserSortColumnsProperty =
        AvaloniaProperty.Register<TreeDataGrid, bool>(nameof(CanUserSortColumns), true);

    public static readonly StyledProperty<bool> ShowColumnHeadersProperty =
        AvaloniaProperty.Register<TreeDataGrid, bool>(nameof(ShowColumnHeaders), true);

    public static readonly StyledProperty<TreeDataGridGridLinesVisibility> GridLinesVisibilityProperty =
        TreeDataGridCellsPresenter.GridLinesVisibilityProperty.AddOwner<TreeDataGrid>();

    public static readonly StyledProperty<IEnumerable?> ItemsSourceProperty =
        AvaloniaProperty.Register<TreeDataGrid, IEnumerable?>(nameof(ItemsSource));

    public static readonly StyledProperty<ControlTheme?> RowThemeProperty =
        AvaloniaProperty.Register<TreeDataGrid, ControlTheme?>(nameof(RowTheme));

    public static readonly StyledProperty<ControlTheme?> ColumnHeaderThemeProperty =
        AvaloniaProperty.Register<TreeDataGrid, ControlTheme?>(nameof(ColumnHeaderTheme));

    public static readonly StyledProperty<object?> EmptyContentProperty =
        AvaloniaProperty.Register<TreeDataGrid, object?>(nameof(EmptyContent));

    public static readonly StyledProperty<IDataTemplate?> EmptyContentTemplateProperty =
        AvaloniaProperty.Register<TreeDataGrid, IDataTemplate?>(nameof(EmptyContentTemplate));

    public static readonly StyledProperty<TreeDataGridSelectionMode> SelectionModeProperty =
        AvaloniaProperty.Register<TreeDataGrid, TreeDataGridSelectionMode>(
            nameof(SelectionMode),
            TreeDataGridSelectionMode.Row);

    public static readonly DirectProperty<TreeDataGrid, TreeDataGridColumns> ColumnsProperty =
        AvaloniaProperty.RegisterDirect<TreeDataGrid, TreeDataGridColumns>(nameof(Columns), o => o.Columns);

    public static readonly DirectProperty<TreeDataGrid, TreeDataGridElementFactory> ElementFactoryProperty =
        AvaloniaProperty.RegisterDirect<TreeDataGrid, TreeDataGridElementFactory>(
            nameof(ElementFactory),
            o => o.ElementFactory,
            (o, v) => o.ElementFactory = v);

    public static readonly DirectProperty<TreeDataGrid, TreeDataGridRows?> RowsProperty =
        AvaloniaProperty.RegisterDirect<TreeDataGrid, TreeDataGridRows?>(nameof(Rows), o => o.Rows);

    public static readonly DirectProperty<TreeDataGrid, IScrollable?> ScrollProperty =
        AvaloniaProperty.RegisterDirect<TreeDataGrid, IScrollable?>(nameof(Scroll), o => o.Scroll);

    public static readonly DirectProperty<TreeDataGrid, IndexPath> SelectedIndexProperty =
        AvaloniaProperty.RegisterDirect<TreeDataGrid, IndexPath>(
            nameof(SelectedIndex),
            o => o.SelectedIndex,
            (o, v) => o.SelectedIndex = v,
            unsetValue: IndexPath.Unselected,
            defaultBindingMode: BindingMode.TwoWay);

    public static readonly DirectProperty<TreeDataGrid, object?> SelectedItemProperty =
        AvaloniaProperty.RegisterDirect<TreeDataGrid, object?>(
            nameof(SelectedItem),
            o => o.SelectedItem,
            (o, v) => o.SelectedItem = v,
            defaultBindingMode: BindingMode.TwoWay);

    public static readonly DirectProperty<TreeDataGrid, TreeDataGridSource?> SourceProperty =
        AvaloniaProperty.RegisterDirect<TreeDataGrid, TreeDataGridSource?>(
            nameof(Source),
            o => o.Source,
            (o, v) => o.Source = v);

    // 与数据源同名的设置：TreeDataGrid 上显式设置的写入数据源，数据源上的变化同步回来（见 TreeDataGridSource 的说明）。
    private static readonly AvaloniaProperty[] s_sourceSettings =
    {
        AllowTriStateSortingProperty,
        CanUserResizeColumnsProperty,
        CanUserSortColumnsProperty,
        ShowColumnHeadersProperty,
    };

    private readonly TreeDataGridColumns _ownColumns = new();
    private readonly HashSet<AvaloniaProperty> _explicitSettings = new();
    private TreeDataGridElementFactory? _elementFactory;
    private TreeDataGridSource? _source;
    private bool _isAutoSource;
    private TreeDataGridRows? _rows;
    private IScrollable? _scroll;
    private ScrollViewer? _headerScroll;
    private TreeDataGridSelectionModel? _selectionModel;
    private ITreeDataGridSelectionInteraction? _selection;
    private IndexPath _selectedIndex;
    private object? _selectedItem;
    private bool _syncingSelection;
    private bool _syncingSettings;
    private bool _focusRestorePending;
    private bool _cellSelectionRefreshPending;
    private InputElement? _lastInnerFocus;
    private TreeDataGridCellEventArgs? _cellArgs;
    private TreeDataGridRowEventArgs? _rowArgs;

    static TreeDataGrid()
    {
        // 表格本身可以获得焦点（grid.Focus()、点击空白处），获得后转给当前行的单元格。
        FocusableProperty.OverrideDefaultValue<TreeDataGrid>(true);
    }

    public TreeDataGrid()
    {
        AddHandler(Button.ClickEvent, OnClick);
        AddHandler(KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);

        // XAML 中 ItemsSource 可能先于列设置：列里加入 / 去掉展开列时，自动建的数据源在平铺与树形之间切换。
        _ownColumns.CollectionChanged += OnOwnColumnsCollectionChanged;
        UpdateEmptyPseudoClass();
    }

    public bool AllowTriStateSorting
    {
        get => GetValue(AllowTriStateSortingProperty);
        set => SetValue(AllowTriStateSortingProperty, value);
    }

    public bool CanUserResizeColumns
    {
        get => GetValue(CanUserResizeColumnsProperty);
        set => SetValue(CanUserResizeColumnsProperty, value);
    }

    public bool CanUserSortColumns
    {
        get => GetValue(CanUserSortColumnsProperty);
        set => SetValue(CanUserSortColumnsProperty, value);
    }

    public bool ShowColumnHeaders
    {
        get => GetValue(ShowColumnHeadersProperty);
        set => SetValue(ShowColumnHeadersProperty, value);
    }

    public TreeDataGridGridLinesVisibility GridLinesVisibility
    {
        get => GetValue(GridLinesVisibilityProperty);
        set => SetValue(GridLinesVisibilityProperty, value);
    }

    public IEnumerable? ItemsSource
    {
        get => GetValue(ItemsSourceProperty);
        set => SetValue(ItemsSourceProperty, value);
    }

    public ControlTheme? RowTheme
    {
        get => GetValue(RowThemeProperty);
        set => SetValue(RowThemeProperty, value);
    }

    public ControlTheme? ColumnHeaderTheme
    {
        get => GetValue(ColumnHeaderThemeProperty);
        set => SetValue(ColumnHeaderThemeProperty, value);
    }

    public TreeDataGridSelectionMode SelectionMode
    {
        get => GetValue(SelectionModeProperty);
        set => SetValue(SelectionModeProperty, value);
    }

    [Content]
    public TreeDataGridColumns Columns => _source?.Columns ?? _ownColumns;

    public TreeDataGridElementFactory ElementFactory
    {
        get => _elementFactory ??= CreateDefaultElementFactory();
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            SetAndRaise(ElementFactoryProperty, ref _elementFactory!, value);
        }
    }

    public TreeDataGridRows? Rows
    {
        get => _rows;
        private set
        {
            var old = _rows;

            if (SetAndRaise(RowsProperty, ref _rows, value))
            {
                // 先于行的 Presenter 订阅：行被删除（收起、数据删除）前还能知道焦点是否在表格内。
                if (old is not null)
                {
                    old.CollectionChanged -= OnRowsCollectionChanged;
                    old.FilterChanging -= OnRowsFilterChanging;
                    old.FilterChanged -= OnRowsFilterChanged;
                }

                if (value is not null)
                {
                    value.CollectionChanged += OnRowsCollectionChanged;
                    value.FilterChanging += OnRowsFilterChanging;
                    value.FilterChanged += OnRowsFilterChanged;
                }

                UpdateEmptyPseudoClass();
            }
        }
    }

    public TreeDataGridColumnHeadersPresenter? ColumnHeadersPresenter { get; private set; }

    public TreeDataGridRowsPresenter? RowsPresenter { get; private set; }

    public IScrollable? Scroll
    {
        get => _scroll;
        private set => SetAndRaise(ScrollProperty, ref _scroll, value);
    }

    public IndexPath SelectedIndex
    {
        get => _selectedIndex;
        set
        {
            if (_syncingSelection)
            {
                SetAndRaise(SelectedIndexProperty, ref _selectedIndex, value);
                return;
            }

            if (_source?.RowSelectionUntyped is { } selection)
                selection.SelectedIndex = value;
            else if (_source?.Selection is ITreeDataGridCellSelection cells)
                SelectCellInRow(cells, value);
            else
                SetAndRaise(SelectedIndexProperty, ref _selectedIndex, value);
        }
    }

    public object? SelectedItem
    {
        get => _selectedItem;
        set
        {
            if (_syncingSelection)
            {
                SetAndRaise(SelectedItemProperty, ref _selectedItem, value);
                return;
            }

            if (_source?.RowSelectionUntyped is { } selection)
                selection.SelectedIndex = value is null ? IndexPath.Unselected : _source.FindModelIndex(value);
            else if (_source?.Selection is ITreeDataGridCellSelection cells)
                SelectCellInRow(cells, value is null ? IndexPath.Unselected : _source.FindModelIndex(value));
            else
            {
                SetAndRaise(SelectedItemProperty, ref _selectedItem, value);
            }
        }
    }

    private void SelectCellInRow(ITreeDataGridCellSelection cells, IndexPath row)
    {
        if (row == default || _source is null || _source.Columns.Visible.Count == 0)
        {
            cells.SelectedIndex = new CellIndex(-1, IndexPath.Unselected);
            return;
        }

        var column = cells.SelectedIndex.ColumnIndex;

        if (column < 0 || column >= _source.Columns.Count || !_source.Columns[column].IsVisible)
            column = _source.Columns.Visible.ToColumnIndex(0);

        cells.SelectedIndex = new CellIndex(column, row);
    }

    public TreeDataGridSelectionModel? Selection => _source?.Selection;

    public TreeDataGridSource? Source
    {
        get => _source;
        set
        {
            if (_source == value)
                return;

            if (value is not null && ItemsSource is not null)
                throw new InvalidOperationException("Cannot set both ItemsSource and Source on a TreeDataGrid.");

            SetSource(value, isAuto: false);
        }
    }

    internal ITreeDataGridSelectionInteraction? SelectionInteraction
    {
        get => _selection;
        private set
        {
            if (_selection != value)
            {
                if (_selection is not null)
                    _selection.SelectionChanged -= OnSelectionInteractionChanged;

                _selection = value;

                if (_selection is not null)
                    _selection.SelectionChanged += OnSelectionInteractionChanged;
            }
        }
    }

    internal bool EffectiveCanUserResizeColumns => _source?.CanUserResizeColumns ?? CanUserResizeColumns;

    internal bool EffectiveCanUserSortColumns => _source?.CanUserSortColumns ?? CanUserSortColumns;

    public event EventHandler<TreeDataGridSelectionChangedEventArgs>? SelectionChanged;

    public event CancelEventHandler? SelectionChanging;

    public event EventHandler<TreeDataGridCellEventArgs>? CellClearing;

    public event EventHandler<TreeDataGridCellEventArgs>? CellPrepared;

    public event EventHandler<TreeDataGridCellEventArgs>? CellValueChanged;

    public event EventHandler<TreeDataGridRowEventArgs>? RowClearing;

    public event EventHandler<TreeDataGridRowEventArgs>? RowPrepared;

    public Control? TryGetCell(int columnIndex, int rowIndex)
    {
        return TryGetRow(rowIndex)?.TryGetCell(columnIndex);
    }

    public TreeDataGridRow? TryGetRow(int rowIndex)
    {
        return RowsPresenter?.TryGetElement(rowIndex) as TreeDataGridRow;
    }

    public bool TryGetCell(Control? element, [NotNullWhen(true)] out TreeDataGridCell? result)
    {
        if (element.FindAncestorOfType<TreeDataGridCell>(true) is { ColumnIndex: >= 0, RowIndex: >= 0 } cell)
        {
            // 展开单元格里的内容单元格：取展开单元格。
            result = cell.OwnerCell ?? cell;
            return true;
        }

        result = null;
        return false;
    }

    public bool TryGetRow(Control? element, [NotNullWhen(true)] out TreeDataGridRow? result)
    {
        if (element is TreeDataGridRow { RowIndex: >= 0 } row)
        {
            result = row;
            return true;
        }

        do
        {
            result = element?.FindAncestorOfType<TreeDataGridRow>();

            if (result?.RowIndex >= 0)
                break;

            element = result;
        } while (result is not null);

        return result is not null;
    }

    public bool TryGetRowModel<TModel>(Control element, [NotNullWhen(true)] out TModel? result)
    {
        if (TryGetRow(element, out var row) && row.Model is TModel model)
        {
            result = model;
            return true;
        }

        result = default;
        return false;
    }

    public Control? BringRowIntoView(IndexPath index, Rect? rect = null)
    {
        if (_source is null || RowsPresenter is null)
            return null;

        var rowIndex = _source.ModelIndexToRowIndex(index);

        // 树形数据：该行被收起的祖先挡住时先展开祖先（被过滤掉的行不展开，返回 null）。
        if (rowIndex < 0 && _source.IsHierarchical && !_source.IsFilteredOut(index))
        {
            _source.ExpandAncestors(index);
            rowIndex = _source.ModelIndexToRowIndex(index);
        }

        return rowIndex >= 0 ? RowsPresenter.BringIntoView(rowIndex, rect) : null;
    }

    (bool handled, IInputElement? next) ICustomKeyboardNavigation.GetNext(IInputElement element, NavigationDirection direction)
    {
        if (direction is not (NavigationDirection.Next or NavigationDirection.Previous))
            return (false, null);

        // 焦点在表格内：Tab 离开表格（同 ListBox，表格只占一个 Tab 位置）。
        if (element is Visual v && (v == this || this.IsVisualAncestorOf(v)))
            return (true, null);

        // 从外面进入：焦点落在当前行（没有当前行时为第一行）。
        return GetFocusTarget() is { } target ? (true, target) : (false, null);
    }

    internal bool QueryCancelSelection()
    {
        if (SelectionChanging is null)
            return false;

        var e = new CancelEventArgs();
        SelectionChanging(this, e);
        return e.Cancel;
    }

    protected virtual TreeDataGridElementFactory CreateDefaultElementFactory() => new();

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        if (Scroll is ScrollViewer oldScroll)
        {
            oldScroll.ScrollChanged -= OnScrollChanged;
            oldScroll.TemplateApplied -= OnScrollTemplateApplied;
        }

        SetHeaderParts(null, null);
        base.OnApplyTemplate(e);

        RowsPresenter = e.NameScope.Find<TreeDataGridRowsPresenter>("PART_RowsPresenter");
        Scroll = e.NameScope.Find<ScrollViewer>("PART_ScrollViewer");

        if (Scroll is ScrollViewer scroll)
        {
            scroll.ScrollChanged += OnScrollChanged;
            scroll.TemplateApplied += OnScrollTemplateApplied;
        }
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        var property = change.Property;

        if (property == ItemsSourceProperty)
        {
            OnItemsSourceChanged(change.GetNewValue<IEnumerable?>());
        }
        else if (property == SelectionModeProperty)
        {
            OnSelectionModeChanged(change.GetNewValue<TreeDataGridSelectionMode>());
        }
        else if (property == ColumnHeaderThemeProperty)
        {
            if (ColumnHeadersPresenter is not null)
                ColumnHeadersPresenter.ItemContainerTheme = ColumnHeaderTheme;
        }
        else if (Array.IndexOf(s_sourceSettings, property) >= 0 && !_syncingSettings)
        {
            // 控件上显式设置（XAML、样式、代码）：记下并写入数据源。
            _explicitSettings.Add(property);
            WriteSettingToSource(property);
        }
    }

    internal Size? MeasureConstraint { get; private set; }

    protected override Size MeasureOverride(Size availableSize)
    {
        MeasureConstraint = availableSize;
        return base.MeasureOverride(availableSize);
    }

    protected override void OnGotFocus(FocusChangedEventArgs e)
    {
        base.OnGotFocus(e);

        if (e.Source != this)
        {
            // 记下表格内最近获得焦点的元素（单元格、编辑框），点击表格自己的部分后放回去。
            _lastInnerFocus = e.Source as InputElement;
            return;
        }

        if (e.NavigationMethod == NavigationMethod.Pointer)
        {
            // 点击了表格自己不可聚焦的部分（滚动条、表头、行下方的空白）：Avalonia 把焦点给最近的可聚焦祖先，即表格本身。
            // 这时不转给当前行：那要把当前行滚入视图，用户正在拖滚动条（滚动条会跳回当前行）。焦点原在表格内的元素（单元格、
            // 编辑框）时放回去，编辑不结束；排在单元格判断“焦点离开”（Input 优先级）之前。
            if (_lastInnerFocus is { } previous && this.IsVisualAncestorOf(previous))
            {
                Dispatcher.UIThread.Post(() =>
                {
                    if (TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() == this)
                        previous.Focus(NavigationMethod.Pointer);
                }, DispatcherPriority.Normal);
            }

            return;
        }

        // 用键盘（Tab）或代码让表格获得焦点：转给当前行（没有当前行时为第一行）的单元格，键盘导航从那里开始。
        if (GetFocusTarget() is { } target)
            target.Focus(e.NavigationMethod, e.KeyModifiers);
    }

    protected void OnPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        _selection?.OnPreviewKeyDown(this, e);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        _selection?.OnKeyDown(this, e);
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        base.OnKeyUp(e);
        _selection?.OnKeyUp(this, e);
    }

    protected override void OnTextInput(TextInputEventArgs e)
    {
        base.OnTextInput(e);

        if (e.Text is { Length: > 0 } && char.IsControl(e.Text[0]))
            return;

        _selection?.OnTextInput(this, e);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        _selection?.OnPointerPressed(this, e);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        _selection?.OnPointerMoved(this, e);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        _selection?.OnPointerReleased(this, e);
    }

    internal void RaiseCellClearing(TreeDataGridCell cell, int columnIndex, int rowIndex)
    {
        if (CellClearing is not null)
        {
            _cellArgs ??= new TreeDataGridCellEventArgs();
            _cellArgs.Update(cell, columnIndex, rowIndex);
            CellClearing(this, _cellArgs);
            _cellArgs.Update(null, -1, -1);
        }
    }

    internal void RaiseCellPrepared(TreeDataGridCell cell, int columnIndex, int rowIndex)
    {
        if (CellPrepared is not null)
        {
            _cellArgs ??= new TreeDataGridCellEventArgs();
            _cellArgs.Update(cell, columnIndex, rowIndex);
            CellPrepared(this, _cellArgs);
            _cellArgs.Update(null, -1, -1);
        }
    }

    internal void RaiseCellValueChanged(TreeDataGridCell cell, int columnIndex, int rowIndex)
    {
        // 这个事件可能被保存或异步处理，不复用参数对象。
        CellValueChanged?.Invoke(this, new TreeDataGridCellEventArgs(cell, columnIndex, rowIndex));
    }

    internal void RaiseRowClearing(TreeDataGridRow row, int rowIndex)
    {
        if (RowClearing is not null)
        {
            _rowArgs ??= new TreeDataGridRowEventArgs();
            _rowArgs.Update(row, rowIndex);
            RowClearing(this, _rowArgs);
            _rowArgs.Update(null, -1);
        }
    }

    internal void RaiseRowPrepared(TreeDataGridRow row, int rowIndex)
    {
        if (RowPrepared is not null)
        {
            _rowArgs ??= new TreeDataGridRowEventArgs();
            _rowArgs.Update(row, rowIndex);
            RowPrepared(this, _rowArgs);
            _rowArgs.Update(null, -1);
        }
    }

    private void OnItemsSourceChanged(IEnumerable? items)
    {
        if (items is not null && _source is not null && !_isAutoSource)
            throw new InvalidOperationException("Cannot set both ItemsSource and Source on a TreeDataGrid.");

        // 记下当前的排序与过滤条件，新的数据源接着用。
        var sortColumn = _isAutoSource ? _ownColumns.FirstOrDefault(c => c.SortDirection is not null) : null;
        var sortDirection = sortColumn?.SortDirection;
        var filter = _isAutoSource ? (_source as TreeDataGridSource<object>)?.CurrentFilter : null;

        if (_isAutoSource && _source is IDisposable old)
            old.Dispose();

        if (items is null)
        {
            if (_isAutoSource)
                SetSource(null, isAuto: false);

            return;
        }

        TreeDataGridSource<object> source = HasExpanderColumn(_ownColumns) ?
            new HierarchicalTreeDataGridSource<object>(items, _ownColumns) :
            new FlatTreeDataGridSource<object>(items, _ownColumns);
        ApplySelectionMode(source, SelectionMode);
        ApplyFilter(source, filter);
        SetSource(source, isAuto: true);

        if (sortColumn is not null && sortDirection is { } direction && !source.SortBy(sortColumn, direction))
            sortColumn.SortDirection = null;
    }

    private void OnSelectionModeChanged(TreeDataGridSelectionMode mode)
    {
        if (_source is null)
            return;

        if (!_isAutoSource)
            throw new InvalidOperationException("Cannot set SelectionMode when Source is set directly; configure the source's Selection instead.");

        ApplySelectionMode((TreeDataGridSource<object>)_source, mode);
    }

    private static bool HasExpanderColumn(TreeDataGridColumns columns)
    {
        foreach (var column in columns)
        {
            if (column is TreeDataGridHierarchicalExpanderColumn)
                return true;
        }

        return false;
    }

    private void OnOwnColumnsCollectionChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        if (_isAutoSource && _source is not null && ItemsSource is { } items && HasExpanderColumn(_ownColumns) != _source.IsHierarchical)
            OnItemsSourceChanged(items);
    }

    private void OnRowsCollectionChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        UpdateEmptyPseudoClass();
        CommitEditBeforeRowsChange(e);

        // 按单元格选择：选区的上下边取决于相邻的行，插入 / 删除行后相邻的行也要重画（布局之后统一刷新一次）。
        if (_selectionModel is { IsCellSelectionModel: true } && !_cellSelectionRefreshPending)
        {
            _cellSelectionRefreshPending = true;
            Dispatcher.UIThread.Post(() =>
            {
                _cellSelectionRefreshPending = false;
                RowsPresenter?.UpdateSelection(SelectionInteraction);
            }, DispatcherPriority.Loaded);
        }

        // 焦点所在的行被删除（收起、数据删除、全部展开时重建）后，焦点放回当前行；当前行不在了就不动（不跳到第一行）。
        // 过滤造成的删除由 OnRowsFilterChanged 处理（焦点移到占它位置的行）。
        if (e.Action is System.Collections.Specialized.NotifyCollectionChangedAction.Remove or
                System.Collections.Specialized.NotifyCollectionChangedAction.Reset &&
            IsKeyboardFocusWithin &&
            !_isFilterChanging &&
            !_focusRestorePending)
        {
            _focusRestorePending = true;
            Dispatcher.UIThread.Post(RestoreFocusAfterRowsChanged, DispatcherPriority.Loaded);
        }
    }

    private void RestoreFocusAfterRowsChanged()
    {
        _focusRestorePending = false;

        if (IsKeyboardFocusWithin || _source is null || RowsPresenter is null)
            return;

        if (_source.Selection is ITreeDataGridCellSelection cells)
        {
            if (cells.SelectedIndex.ColumnIndex >= 0 && GetCurrentCellTarget(cells) is { } cell)
                cell.Focus(NavigationMethod.Pointer);

            return;
        }

        var selection = _source.RowSelectionUntyped;

        if (selection is null)
            return;

        var rowIndex = _source.ModelIndexToRowIndex(selection.AnchorIndex);

        if (rowIndex < 0)
            rowIndex = _source.ModelIndexToRowIndex(selection.SelectedIndex);

        if (rowIndex >= 0)
            SelectionInteractionFocusRow(RowsPresenter.BringIntoView(rowIndex));
    }

    private void SelectionInteractionFocusRow(Control? row)
    {
        if (row is TreeDataGridRow { CellsPresenter: { } cells })
        {
            foreach (var cell in cells.GetRealizedElements())
            {
                if (cell.Focusable && cell.IsEffectivelyVisible)
                {
                    cell.Focus(NavigationMethod.Pointer);
                    return;
                }
            }
        }
    }

    private static void ApplySelectionMode(TreeDataGridSource<object> source, TreeDataGridSelectionMode mode)
    {
        var single = (mode & TreeDataGridSelectionMode.Multiple) == 0;

        if ((mode & TreeDataGridSelectionMode.Cell) != 0)
        {
            var cells = source.Selection as TreeDataGridCellSelectionModel<object> ??
                new TreeDataGridCellSelectionModel<object>(source);
            cells.SingleSelect = single;
            source.Selection = cells;
            return;
        }

        if ((mode & TreeDataGridSelectionMode.Row) == 0)
        {
            source.Selection = null;
            return;
        }

        var selection = source.Selection as TreeDataGridRowSelectionModel<object> ??
            new TreeDataGridRowSelectionModel<object>(source);
        selection.SingleSelect = single;
        source.Selection = selection;
    }

    private void SetSource(TreeDataGridSource? value, bool isAuto)
    {
        // 换数据源会回收所有行：先提交正在编辑的单元格（写不进去时放弃）。
        CommitOrCancelEditing();

        var oldSource = _source;
        var oldColumns = Columns;

        if (oldSource is not null)
        {
            oldSource.PropertyChanged -= OnSourcePropertyChanged;
            oldSource.EditingRowProvider = null;
        }

        _source = value;
        _isAutoSource = isAuto && value is not null;

        if (_source is not null)
        {
            _source.PropertyChanged += OnSourcePropertyChanged;
            _source.EditingRowProvider = GetEditingRowIndex;
            SyncSettingsWithSource();
        }

        Rows = _source?.Rows;
        SetSelectionModel(_source?.Selection);
        RaisePropertyChanged(SourceProperty, oldSource, _source);

        if (!ReferenceEquals(oldColumns, Columns))
            RaisePropertyChanged(ColumnsProperty, oldColumns, Columns);

        if (ColumnHeadersPresenter is not null)
            ColumnHeadersPresenter.Items = Columns;
    }

    private void SetSelectionModel(TreeDataGridSelectionModel? model)
    {
        if (_selectionModel is not null)
        {
            _selectionModel.SelectionChanged -= OnSelectionModelSelectionChanged;
            _selectionModel.PropertyChanged -= OnSelectionModelPropertyChanged;
        }

        _selectionModel = model;

        if (_selectionModel is not null)
        {
            _selectionModel.SelectionChanged += OnSelectionModelSelectionChanged;
            _selectionModel.PropertyChanged += OnSelectionModelPropertyChanged;
        }

        SelectionInteraction = model as ITreeDataGridSelectionInteraction;
        RowsPresenter?.UpdateSelection(SelectionInteraction);
        SyncSelectedFromModel();
    }

    private void SyncSelectedFromModel()
    {
        var selection = _source?.RowSelectionUntyped;
        _syncingSelection = true;

        try
        {
            if (selection is null && _source?.Selection is ITreeDataGridCellSelection cells)
            {
                // 按单元格选择：当前单元格所在的行。
                var row = cells.SelectedIndex.ColumnIndex >= 0 ? cells.SelectedIndex.RowIndex : IndexPath.Unselected;
                SelectedIndex = row;
                SelectedItem = row != default ? _source.GetModelAt(row) : null;
                return;
            }

            SelectedIndex = selection?.SelectedIndex ?? IndexPath.Unselected;
            SelectedItem = selection?.SelectedItem;
        }
        finally
        {
            _syncingSelection = false;
        }
    }

    private void SyncSettingsWithSource()
    {
        foreach (var property in s_sourceSettings)
        {
            if (_explicitSettings.Contains(property))
                WriteSettingToSource(property);
            else
                ReadSettingFromSource(property);
        }
    }

    private void WriteSettingToSource(AvaloniaProperty property)
    {
        if (_source is null)
            return;

        if (property == AllowTriStateSortingProperty)
            _source.AllowTriStateSorting = AllowTriStateSorting;
        else if (property == CanUserResizeColumnsProperty)
            _source.CanUserResizeColumns = CanUserResizeColumns;
        else if (property == CanUserSortColumnsProperty)
            _source.CanUserSortColumns = CanUserSortColumns;
        else if (property == ShowColumnHeadersProperty)
            _source.ShowColumnHeaders = ShowColumnHeaders;
    }

    private void ReadSettingFromSource(AvaloniaProperty property)
    {
        if (_source is null)
            return;

        _syncingSettings = true;

        try
        {
            if (property == AllowTriStateSortingProperty)
                SetCurrentValue(AllowTriStateSortingProperty, _source.AllowTriStateSorting);
            else if (property == CanUserResizeColumnsProperty)
                SetCurrentValue(CanUserResizeColumnsProperty, _source.CanUserResizeColumns);
            else if (property == CanUserSortColumnsProperty)
                SetCurrentValue(CanUserSortColumnsProperty, _source.CanUserSortColumns);
            else if (property == ShowColumnHeadersProperty)
                SetCurrentValue(ShowColumnHeadersProperty, _source.ShowColumnHeaders);
        }
        finally
        {
            _syncingSettings = false;
        }
    }

    private void OnSourcePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(TreeDataGridSource.Selection):
                SetSelectionModel(_source?.Selection);
                break;
            case nameof(TreeDataGridSource.Items):
                Rows = _source?.Rows;
                break;
            case nameof(TreeDataGridSource.AllowTriStateSorting):
                ReadSettingFromSource(AllowTriStateSortingProperty);
                break;
            case nameof(TreeDataGridSource.CanUserResizeColumns):
                ReadSettingFromSource(CanUserResizeColumnsProperty);
                break;
            case nameof(TreeDataGridSource.CanUserSortColumns):
                ReadSettingFromSource(CanUserSortColumnsProperty);
                break;
            case nameof(TreeDataGridSource.ShowColumnHeaders):
                ReadSettingFromSource(ShowColumnHeadersProperty);
                break;
        }
    }

    private void OnSelectionModelSelectionChanged(object? sender, TreeDataGridSelectionChangedEventArgs e)
    {
        SelectionChanged?.Invoke(this, e);
    }

    private void OnSelectionModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is "SelectedIndex" or "SelectedItem")
            SyncSelectedFromModel();
    }

    private void OnSelectionInteractionChanged(object? sender, EventArgs e)
    {
        RowsPresenter?.UpdateSelection(SelectionInteraction);
    }

    private void OnClick(object? sender, RoutedEventArgs e)
    {
        if (_source is null ||
            e.Source is not TreeDataGridColumnHeader { ColumnIndex: >= 0 } header ||
            header.ColumnIndex >= _source.Columns.Count)
        {
            return;
        }

        var column = _source.Columns[header.ColumnIndex];

        if (!(column.CanUserSort ?? EffectiveCanUserSortColumns) || !column.HasSortMeans)
            return;

        var triState = column.AllowTriStateSorting ?? _source.AllowTriStateSorting;
        ListSortDirection? next = column.SortDirection switch
        {
            null => ListSortDirection.Ascending,
            ListSortDirection.Ascending => ListSortDirection.Descending,
            _ => triState ? null : ListSortDirection.Ascending,
        };

        // 排序会重建显示中的行，焦点在表格内时排序后放回当前行。
        var hadFocus = IsKeyboardFocusWithin;

        if (next is { } direction)
            _source.SortBy(column, direction);
        else
            _source.ClearSort(column);

        e.Handled = true;

        if (hadFocus)
            Dispatcher.UIThread.Post(FocusCurrentRow, DispatcherPriority.Loaded);
    }

    private void FocusCurrentRow()
    {
        if (GetFocusTarget() is { } target)
            target.Focus(NavigationMethod.Pointer);
    }

    private Control? GetFocusTarget()
    {
        if (_source is null || RowsPresenter is null || _source.Rows.Count == 0)
            return null;

        if (_source.Selection is ITreeDataGridCellSelection cellSelection && GetCurrentCellTarget(cellSelection) is { } cellTarget)
            return cellTarget;

        var selection = _source.RowSelectionUntyped;
        var rowIndex = selection is not null ? _source.ModelIndexToRowIndex(selection.AnchorIndex) : -1;

        if (rowIndex < 0 && selection is not null)
            rowIndex = _source.ModelIndexToRowIndex(selection.SelectedIndex);

        if (rowIndex < 0)
            rowIndex = 0;

        if (RowsPresenter.BringIntoView(rowIndex) is TreeDataGridRow { CellsPresenter: { } cells })
        {
            foreach (var cell in cells.GetRealizedElements())
            {
                if (cell.Focusable && cell.IsEffectivelyVisible)
                    return cell;
            }
        }

        return null;
    }

    private Control? GetCurrentCellTarget(ITreeDataGridCellSelection cells)
    {
        if (_source is null || RowsPresenter is null || _source.Columns.Visible.Count == 0)
            return null;

        var current = cells.SelectedIndex;
        var rowIndex = current.ColumnIndex >= 0 ? _source.ModelIndexToRowIndex(current.RowIndex) : -1;
        var columnIndex = current.ColumnIndex;

        if (rowIndex < 0 || columnIndex < 0 || !_source.Columns[columnIndex].IsVisible)
        {
            rowIndex = Math.Max(rowIndex, 0);
            columnIndex = _source.Columns.Visible.ToColumnIndex(0);
        }

        if (RowsPresenter.BringIntoView(rowIndex) is not TreeDataGridRow row)
            return null;

        if (row.CellsPresenter is { } presenter && _source.Columns.Visible.ToVisibleIndex(columnIndex) is var visibleIndex and >= 0)
            presenter.BringIntoView(visibleIndex);

        return row.TryGetCell(columnIndex) is { Focusable: true } cell ? cell : null;
    }

    private void OnScrollTemplateApplied(object? sender, TemplateAppliedEventArgs e)
    {
        SetHeaderParts(
            e.NameScope.Find<ScrollViewer>("PART_HeaderScrollViewer"),
            e.NameScope.Find<TreeDataGridColumnHeadersPresenter>("PART_ColumnHeadersPresenter"));
    }

    private void SetHeaderParts(ScrollViewer? headerScroll, TreeDataGridColumnHeadersPresenter? headers)
    {
        if (_headerScroll is not null)
            _headerScroll.ScrollChanged -= OnHeaderScrollChanged;

        _headerScroll = headerScroll;
        ColumnHeadersPresenter = headers;

        if (_headerScroll is not null)
            _headerScroll.ScrollChanged += OnHeaderScrollChanged;

        if (headers is not null)
        {
            headers.ElementFactory = ElementFactory;
            headers.ItemContainerTheme = ColumnHeaderTheme;
            headers.Items = Columns;
        }
    }

    private void OnScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (Scroll is not null && _headerScroll is not null && !MathUtilities.IsZero(e.OffsetDelta.X))
            _headerScroll.Offset = _headerScroll.Offset.WithX(Scroll.Offset.X);
    }

    private void OnHeaderScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (Scroll is ScrollViewer scroll && _headerScroll is not null && !MathUtilities.IsZero(e.OffsetDelta.X))
            scroll.Offset = scroll.Offset.WithX(_headerScroll.Offset.X);
    }
}
