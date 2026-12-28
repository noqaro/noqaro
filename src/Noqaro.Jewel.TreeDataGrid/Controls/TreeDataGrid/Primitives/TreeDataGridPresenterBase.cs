using System.Collections.Specialized;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Styling;
using Avalonia.Threading;
using Noqaro.Jewel.Controls.Utils;
using Avalonia.VisualTree;

namespace Noqaro.Jewel.Controls.Primitives;

public abstract class TreeDataGridPresenterBase<TItem> : Border
{
#pragma warning disable AVP1002
    public static readonly DirectProperty<TreeDataGridPresenterBase<TItem>, TreeDataGridElementFactory?> ElementFactoryProperty =
        AvaloniaProperty.RegisterDirect<TreeDataGridPresenterBase<TItem>, TreeDataGridElementFactory?>(
            nameof(ElementFactory),
            o => o.ElementFactory,
            (o, v) => o.ElementFactory = v);

    public static readonly DirectProperty<TreeDataGridPresenterBase<TItem>, IReadOnlyList<TItem>?> ItemsProperty =
        AvaloniaProperty.RegisterDirect<TreeDataGridPresenterBase<TItem>, IReadOnlyList<TItem>?>(
            nameof(Items),
            o => o.Items,
            (o, v) => o.Items = v);

    public static readonly StyledProperty<ControlTheme?> ItemContainerThemeProperty =
        AvaloniaProperty.Register<TreeDataGridPresenterBase<TItem>, ControlTheme?>(nameof(ItemContainerTheme));
#pragma warning restore AVP1002

    private static readonly Rect s_invalidViewport = new(double.PositiveInfinity, double.PositiveInfinity, 0, 0);
    private static readonly NotifyCollectionChangedEventArgs s_reset = new(NotifyCollectionChangedAction.Reset);
    private readonly Action<Control, int> _recycleElement;
    private readonly Action<Control> _recycleElementOnItemRemoved;
    private readonly Action<Control, int, int> _updateElementIndex;
    private int _scrollToIndex = -1;
    private Control? _scrollToElement;
    private TreeDataGridElementFactory? _elementFactory;
    private bool _isInLayout;
    private bool _isWaitingForViewportUpdate;
    private bool _hasReachedEnd;
    private IReadOnlyList<TItem>? _items;
    private IReadOnlyList<TItem>? _layoutItems;
    private INotifyCollectionChanged? _subscribedItems;
    private RealizedStackElements? _measureElements;
    private RealizedStackElements? _realizedElements;
    private IScrollAnchorProvider? _scrollAnchorProvider;
    private TreeDataGrid? _owner;
    private double _lastEstimatedElementSizeU = 25;
    private Control? _focusedElement;
    private int _focusedIndex = -1;
    private (int Index, double Offset)? _filterAnchor;
    private bool _unrealizedFocusCheckPending;

    protected TreeDataGridPresenterBase()
    {
        _recycleElement = RecycleElement;
        _recycleElementOnItemRemoved = RecycleElementOnItemRemoved;
        _updateElementIndex = UpdateElementIndex;
    }

    public TreeDataGridElementFactory? ElementFactory
    {
        get => _elementFactory;
        set => SetAndRaise(ElementFactoryProperty, ref _elementFactory, value);
    }

    public IReadOnlyList<TItem>? Items
    {
        get => _items;
        set
        {
            if (_items != value)
            {
                UnsubscribeFromItemChanges();
                var oldValue = _items;
                _items = value;
                _layoutItems = GetLayoutItems(value);
                SubscribeToItemChanges();
                RaisePropertyChanged(ItemsProperty, oldValue, _items);
                OnItemsCollectionChanged(null, s_reset);
            }
        }
    }

    public ControlTheme? ItemContainerTheme
    {
        get => GetValue(ItemContainerThemeProperty);
        set => SetValue(ItemContainerThemeProperty, value);
    }

    protected IReadOnlyList<TItem>? LayoutItems => _layoutItems;

    internal IReadOnlyList<Control?> RealizedElements => _realizedElements?.Elements ?? Array.Empty<Control>();

    protected abstract Orientation Orientation { get; }

    protected Rect Viewport { get; private set; } = s_invalidViewport;

    public Control? BringIntoView(int index, Rect? rect = null)
    {
        var items = LayoutItems;

        if (_isInLayout || items is null || index < 0 || index >= items.Count || _realizedElements is null)
            return null;

        if (GetRealizedElement(index) is { } element)
        {
            if (rect.HasValue)
                element.BringIntoView(rect.Value);
            else
                element.BringIntoView();

            return element;
        }

        if (!this.IsAttachedToVisualTree())
            return null;

        // 创建并测量要滚入视图的元素，存起来在布局中复用。
        var scrollToElement = GetOrCreateElement(items, index);
        scrollToElement.Measure(Size.Infinity);

        // 放到估算的位置。
        var anchorU = GetOrEstimateElementU(index);
        var elementRect = Orientation == Orientation.Horizontal ?
            new Rect(anchorU, 0, scrollToElement.DesiredSize.Width, scrollToElement.DesiredSize.Height) :
            new Rect(0, anchorU, scrollToElement.DesiredSize.Width, scrollToElement.DesiredSize.Height);
        scrollToElement.Arrange(elementRect);

        _scrollToElement = scrollToElement;
        _scrollToIndex = index;

        // 该项是上次布局之后才加入的：外层 ScrollViewer 的范围还没更新，先布局一次，它才能滚到这里。
        if (!Bounds.Contains(elementRect) && !Viewport.Contains(elementRect))
        {
            _isWaitingForViewportUpdate = true;
            UpdateLayout();
            _isWaitingForViewportUpdate = false;
        }

        if (rect.HasValue)
            scrollToElement.BringIntoView(rect.Value);
        else
            scrollToElement.BringIntoView();

        // 视口还不包含该项时，等布局系统给出新的视口再测量（先按旧视口的测量什么都不做）。
        _isWaitingForViewportUpdate = !Viewport.Contains(elementRect);
        UpdateLayout();

        // 布局系统没给新视口：再布局一次（刚才那次什么都没做）。
        if (_isWaitingForViewportUpdate)
        {
            _isWaitingForViewportUpdate = false;
            InvalidateMeasure();
            UpdateLayout();
        }

        _scrollToElement = null;
        _scrollToIndex = -1;
        return scrollToElement;
    }

    internal void CaptureFilterAnchor()
    {
        _filterAnchor = null;

        if (_realizedElements is null || Viewport == s_invalidViewport)
            return;

        var horizontal = Orientation == Orientation.Horizontal;
        var start = horizontal ? Viewport.Left : Viewport.Top;
        var u = _realizedElements.StartU;

        if (start <= 0 || MathUtilities.IsZero(start) || double.IsNaN(u))
            return;

        for (var i = 0; i < _realizedElements.Count; ++i)
        {
            if (_realizedElements.Elements[i] is not { } element)
                continue;

            var sizeU = horizontal ? element.DesiredSize.Width : element.DesiredSize.Height;

            if (u + sizeU > start)
            {
                _filterAnchor = (_realizedElements.FirstIndex + i, u - start);
                return;
            }

            u += sizeU;
        }
    }

    internal void RestoreFilterAnchor(RowsFilterChange change)
    {
        if (_filterAnchor is not { } anchor)
            return;

        _filterAnchor = null;
        var items = LayoutItems;

        if (_isInLayout || items is null || items.Count == 0 || !this.IsAttachedToVisualTree())
            return;

        var index = change.MapRowIndex(anchor.Index);
        UpdateLayout();

        if (Viewport == s_invalidViewport)
            return;

        if (index < 0 || index >= items.Count)
        {
            BringIntoView(items.Count - 1);
            return;
        }

        // 目标区域与视口一样大、起点在该项之上 anchor.Offset 处：滚动后该项正好回到原来的位置。
        var rect = Orientation == Orientation.Horizontal ?
            new Rect(-anchor.Offset, Viewport.Y, Viewport.Width, Viewport.Height) :
            new Rect(Viewport.X, -anchor.Offset, Viewport.Width, Viewport.Height);
        BringIntoView(index, rect);
    }

    public IEnumerable<Control> GetRealizedElements()
    {
        if (_realizedElements is not null)
            return _realizedElements.Elements.Where(x => x is not null)!;

        return Array.Empty<Control>();
    }

    public Control? TryGetElement(int index) => GetRealizedElement(index);

    internal void RecycleAllElements() => _realizedElements?.RecycleAllElements(_recycleElement);

    internal void RecycleAllElementsOnItemRemoved()
    {
        if (_realizedElements?.Count > 0)
        {
            _realizedElements.ItemsRemoved(
                _realizedElements.FirstIndex,
                _realizedElements.Count,
                _updateElementIndex,
                _recycleElementOnItemRemoved);
        }
    }

    protected virtual IReadOnlyList<TItem>? GetLayoutItems(IReadOnlyList<TItem>? items) => items;

    protected virtual Rect ArrangeElement(int index, Control element, Rect rect)
    {
        element.Arrange(rect);
        return rect;
    }

    protected virtual Size MeasureElement(int index, Control element, Size availableSize)
    {
        element.Measure(availableSize);
        return element.DesiredSize;
    }

    protected virtual Size GetInitialConstraint(Control element, int index, Size availableSize) => availableSize;

    protected virtual bool ShouldRealizeBeyondViewport(int index) => false;

    protected virtual bool NeedsFinalMeasurePass(int firstIndex, IReadOnlyList<Control?> elements) => false;

    protected virtual Size GetFinalConstraint(Control element, int index, Size availableSize) => element.DesiredSize;

    protected virtual Control GetElementFromFactory(TItem item, int index) => GetElementFromFactory(item!, index, this);

    protected Control GetElementFromFactory(object data, int index, Control parent)
    {
        return _elementFactory!.GetOrCreateElement(data, parent);
    }

    protected virtual double CalculateTotalSizeU(int itemCount, int lastIndex, double realizedEndU)
    {
        var remaining = itemCount - lastIndex - 1;
        return realizedEndU + remaining * _lastEstimatedElementSizeU;
    }

    protected abstract void RealizeElement(Control element, TItem item, int index);

    protected abstract void UpdateElementIndex(Control element, int oldIndex, int newIndex);

    protected abstract void UnrealizeElement(Control element);

    protected virtual void UnrealizeElementOnItemRemoved(Control element) => UnrealizeElement(element);

    protected override Size MeasureOverride(Size availableSize)
    {
        var items = LayoutItems;

        if (items is null || items.Count == 0 || _elementFactory is null)
        {
            TrimUnrealizedChildren();
            return default;
        }

        var orientation = Orientation;

        // 正在把某项滚入视图：等到新的有效视口之前，忽略布局。
        if (_isWaitingForViewportUpdate)
            return EstimateDesiredSize(orientation, items.Count);

        _isInLayout = true;

        try
        {
            _realizedElements?.ValidateStartU(orientation);
            _realizedElements ??= new RealizedStackElements();
            _measureElements ??= new RealizedStackElements();

            // 先算好估算尺寸，CalculateDesiredSize 要用。
            _ = EstimateElementSizeU();

            // 横向布局 U = 水平、V = 垂直；纵向布局 U = 垂直、V = 水平。
            var viewport = CalculateMeasureViewport(items, availableSize);

            // 视口与已实例化的范围不相交：全部回收。
            if (viewport.viewportIsDisjunct)
                _realizedElements.RecycleAllElements(_recycleElement);

            // 测量，按需创建 / 回收元素填满视口；先只写 _measureElements。
            RealizeElements(items, availableSize, ref viewport);

            // 列宽约束下的第二遍测量（单元格按最终列宽重新测量）。
            if (NeedsFinalMeasurePass(_measureElements.FirstIndex, _measureElements.Elements))
            {
                var count = _measureElements.Count;

                for (var i = 0; i < count; ++i)
                {
                    var e = _measureElements.Elements[i]!;
                    var previous = LayoutInformation.GetPreviousMeasureConstraint(e)!.Value;

                    if (HasInfinity(previous))
                    {
                        var index = _measureElements.FirstIndex + i;
                        var constraint = GetFinalConstraint(e, index, availableSize);
                        e.Measure(constraint);
                        viewport.measuredV = Math.Max(
                            viewport.measuredV,
                            orientation == Orientation.Horizontal ? e.DesiredSize.Height : e.DesiredSize.Width);
                    }
                }
            }

            // 交换 _measureElements 与 _realizedElements。
            (_measureElements, _realizedElements) = (_realizedElements, _measureElements);
            _measureElements.ResetForReuse();
            TrimUnrealizedChildren();

            // 实例化范围外的焦点元素也要测量。
            _focusedElement?.Measure(availableSize);

            return CalculateDesiredSize(orientation, items.Count, viewport);
        }
        finally
        {
            _isInLayout = false;
        }
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (_realizedElements is null)
            return finalSize;

        _isInLayout = true;

        try
        {
            var orientation = Orientation;
            var u = _realizedElements.StartU;

            // 实例化范围之前的集合变化让 StartU 暂时不可靠（等下一次测量）；这时用与创建元素时相同的估算位置。
            if (double.IsNaN(u))
                u = GetOrEstimateElementU(_realizedElements.FirstIndex);

            for (var i = 0; i < _realizedElements.Count; ++i)
            {
                var e = _realizedElements.Elements[i];

                if (e is not null)
                {
                    var sizeU = _realizedElements.SizeU[i];
                    var rect = orientation == Orientation.Horizontal ?
                        new Rect(u, 0, sizeU, finalSize.Height) :
                        new Rect(0, u, finalSize.Width, sizeU);
                    rect = ArrangeElement(i + _realizedElements.FirstIndex, e, rect);

                    if (e.IsVisible && Viewport.Intersects(rect))
                    {
                        try
                        {
                            _scrollAnchorProvider?.RegisterAnchorCandidate(e);
                        }
                        catch (InvalidOperationException)
                        {
                            // 元素在虚拟化中被移走 / 换了父级，不是 ScrollAnchorProvider 的后代：忽略。
                        }
                    }

                    u += orientation == Orientation.Horizontal ? rect.Width : rect.Height;
                }
            }

            // 焦点元素在实例化范围外：按估算位置排列，且不压住范围内的元素。
            if (_focusedElement is not null && _focusedIndex >= 0)
            {
                var realizedEndU = u;
                var sizeU = orientation == Orientation.Horizontal ?
                    _focusedElement.DesiredSize.Width :
                    _focusedElement.DesiredSize.Height;

                u = GetOrEstimateElementU(_focusedIndex);

                if (_realizedElements.Count > 0 && !double.IsNaN(_realizedElements.StartU))
                {
                    if (_focusedIndex < _realizedElements.FirstIndex)
                        u = Math.Min(u, _realizedElements.StartU - sizeU);
                    else if (_focusedIndex > _realizedElements.LastIndex)
                        u = Math.Max(u, realizedEndU);
                }

                var rect = orientation == Orientation.Horizontal ?
                    new Rect(u, 0, sizeU, finalSize.Height) :
                    new Rect(0, u, finalSize.Width, sizeU);
                ArrangeElement(_focusedIndex, _focusedElement, rect);
            }

            return finalSize;
        }
        finally
        {
            _isInLayout = false;
        }
    }

    protected virtual (int index, double position) GetOrEstimateAnchorElementForViewport(
        double viewportStartU,
        double viewportEndU,
        int itemCount)
    {
        // 没有项，或视口在起点。
        if (itemCount <= 0 || MathUtilities.IsZero(viewportStartU))
            return (0, 0);

        var horizontal = Orientation == Orientation.Horizontal;

        // 视口已到本元素末端（滚到底）而上次没有实例化到最后一项：以最后一项为锚点，从末尾往回填。
        if (!_hasReachedEnd && MathUtilities.GreaterThanOrClose(viewportEndU, horizontal ? Bounds.Width : Bounds.Height))
            return (itemCount - 1, viewportEndU - EstimateElementSizeU());

        // 有已实例化的元素且 StartU 可靠：从中找视口起点处的元素。
        if (_realizedElements?.StartU is { } u && !double.IsNaN(u))
        {
            for (var i = 0; i < _realizedElements.Elements.Count; ++i)
            {
                if (_realizedElements.Elements[i] is not { } element)
                    continue;

                var sizeU = horizontal ? element.DesiredSize.Width : element.DesiredSize.Height;
                var endU = u + sizeU;

                if (endU > viewportStartU && u < viewportEndU)
                    return (_realizedElements.FirstIndex + i, u);

                u = endU;
            }
        }

        // 只能按估算的尺寸推算。
        var estimatedSize = EstimateElementSizeU();
        var startIndex = Math.Min((int)(viewportStartU / estimatedSize), itemCount - 1);
        return (startIndex, startIndex * estimatedSize);
    }

    protected virtual double GetOrEstimateElementU(int index)
    {
        var u = _realizedElements?.GetElementU(index) ?? double.NaN;

        if (!double.IsNaN(u))
            return u;

        var estimatedSize = EstimateElementSizeU();

        if (_realizedElements is { } realized && realized.Count > 0 && !double.IsNaN(realized.StartU))
        {
            var first = realized.FirstIndex;
            var last = realized.LastIndex;

            if (index < first)
            {
                // 在起点与第一个已实例化项之间插值（按平均尺寸往前推可能推到起点之前）。
                return realized.StartU * index / first;
            }

            if (index > last)
            {
                var sizes = realized.SizeU;
                var realizedSpan = 0.0;

                for (var i = 0; i < sizes.Count; ++i)
                {
                    var sizeU = sizes[i];
                    realizedSpan += double.IsNaN(sizeU) ? estimatedSize : sizeU;
                }

                return realized.StartU + realizedSpan + (index - last - 1) * estimatedSize;
            }
        }

        return index * estimatedSize;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _scrollAnchorProvider = this.FindAncestorOfType<IScrollAnchorProvider>();
        _owner = this.FindAncestorOfType<TreeDataGrid>();

        // 订阅这个事件会让布局管理器引用本元素，离开可视树时必须取消。
        EffectiveViewportChanged += OnEffectiveViewportChanged;
        SubscribeToItemChanges();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _scrollAnchorProvider = null;
        _owner = null;
        EffectiveViewportChanged -= OnEffectiveViewportChanged;
        UnsubscribeFromItemChanges();
    }

    protected override void OnDetachedFromLogicalTree(LogicalTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromLogicalTree(e);
        RecycleAllElements();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == ItemContainerThemeProperty)
        {
            var theme = change.GetNewValue<ControlTheme?>();

            foreach (var element in GetRealizedElements())
                element.Theme = theme;
        }
    }

    protected virtual void OnEffectiveViewportChanged(object? sender, EffectiveViewportChangedEventArgs e)
    {
        var vertical = Orientation == Orientation.Vertical;
        var oldViewportStart = vertical ? Viewport.Top : Viewport.Left;
        var oldViewportEnd = vertical ? Viewport.Bottom : Viewport.Right;

        // 父元素还没排列时可能收到 0×0 的视口：改为在测量时估算视口。
        Viewport = e.EffectiveViewport.Size == default ?
            s_invalidViewport :
            Intersect(e.EffectiveViewport, new Rect(Bounds.Size));

        _isWaitingForViewportUpdate = false;

        var newViewportStart = vertical ? Viewport.Top : Viewport.Left;
        var newViewportEnd = vertical ? Viewport.Bottom : Viewport.Right;

        if (!MathUtilities.AreClose(oldViewportStart, newViewportStart) ||
            !MathUtilities.AreClose(oldViewportEnd, newViewportEnd))
        {
            InvalidateMeasure();
        }
    }

    private void SubscribeToItemChanges()
    {
        if (_subscribedItems is null && _layoutItems is INotifyCollectionChanged incc)
        {
            incc.CollectionChanged += OnItemsCollectionChanged;
            _subscribedItems = incc;
        }
    }

    private void UnsubscribeFromItemChanges()
    {
        if (_subscribedItems is not null)
        {
            _subscribedItems.CollectionChanged -= OnItemsCollectionChanged;
            _subscribedItems = null;
        }
    }

    private void RealizeElements(IReadOnlyList<TItem> items, Size availableSize, ref MeasureViewport viewport)
    {
        Debug.Assert(_measureElements is not null);
        Debug.Assert(_realizedElements is not null);
        Debug.Assert(items.Count > 0);

        var index = viewport.anchorIndex;
        var horizontal = Orientation == Orientation.Horizontal;
        var u = viewport.anchorU;
        var anchorAtEnd = !_hasReachedEnd && index == items.Count - 1 &&
            !MathUtilities.IsZero(viewport.viewportUStart) &&
            MathUtilities.GreaterThanOrClose(viewport.viewportUEnd, horizontal ? Bounds.Width : Bounds.Height);

        _hasReachedEnd = false;

        // 锚点在视口起点或之前：它之前的元素都可以回收。
        if (u <= viewport.viewportUStart)
            _realizedElements.RecycleElementsBefore(viewport.anchorIndex, _recycleElement);

        // 从锚点往后实例化。
        do
        {
            var e = GetOrCreateElement(items, index);
            var constraint = GetInitialConstraint(e, index, availableSize);
            var slot = MeasureElement(index, e, constraint);
            var sizeU = horizontal ? slot.Width : slot.Height;
            var sizeV = horizontal ? slot.Height : slot.Width;

            // 以最后一项为锚点时，让它贴住视口末端。
            if (anchorAtEnd && index == viewport.anchorIndex)
            {
                u = viewport.viewportUEnd - sizeU;
                viewport.anchorU = u;
            }

            _measureElements.Add(index, e, u, sizeU);
            viewport.measuredV = Math.Max(viewport.measuredV, sizeV);
            u += sizeU;
            ++index;
        } while ((u < viewport.viewportUEnd || ShouldRealizeBeyondViewport(index)) && index < items.Count);

        _hasReachedEnd = index >= items.Count;

        // 记下最后一项与结束位置，算期望尺寸用。
        viewport.lastIndex = index - 1;
        viewport.realizedEndU = u;

        // 最后一项之后的元素可以回收。
        _realizedElements.RecycleElementsAfter(viewport.lastIndex, _recycleElement);

        // 从锚点往前实例化。
        index = viewport.anchorIndex - 1;
        u = viewport.anchorU;

        while (u > viewport.viewportUStart && index >= 0)
        {
            var e = GetOrCreateElement(items, index);
            var constraint = GetInitialConstraint(e, index, availableSize);
            var slot = MeasureElement(index, e, constraint);
            var sizeU = horizontal ? slot.Width : slot.Height;
            var sizeV = horizontal ? slot.Height : slot.Width;
            u -= sizeU;

            _measureElements.Add(index, e, u, sizeU);
            viewport.measuredV = Math.Max(viewport.measuredV, sizeV);
            --index;
        }

        // 第一项之前的元素可以回收。
        _realizedElements.RecycleElementsBefore(index + 1, _recycleElement);
    }

    private Size CalculateDesiredSize(Orientation orientation, int itemCount, in MeasureViewport viewport)
    {
        var sizeU = 0.0;
        var sizeV = viewport.measuredV;

        if (viewport.lastIndex >= 0)
            sizeU = CalculateTotalSizeU(itemCount, viewport.lastIndex, viewport.realizedEndU);

        return orientation == Orientation.Horizontal ? new Size(sizeU, sizeV) : new Size(sizeV, sizeU);
    }

    private Size EstimateDesiredSize(Orientation orientation, int itemCount)
    {
        if (_scrollToIndex >= 0 && _scrollToElement is not null)
        {
            // 有要滚入视图的元素：按它的位置加上其余项估算。
            var remaining = itemCount - _scrollToIndex - 1;
            var u = orientation == Orientation.Horizontal ?
                _scrollToElement.Bounds.Right :
                _scrollToElement.Bounds.Bottom;
            var sizeU = u + remaining * _lastEstimatedElementSizeU;
            return orientation == Orientation.Horizontal ?
                new Size(sizeU, DesiredSize.Height) :
                new Size(DesiredSize.Width, sizeU);
        }

        return DesiredSize;
    }

    private MeasureViewport CalculateMeasureViewport(IReadOnlyList<TItem> items, Size availableSize)
    {
        Debug.Assert(_realizedElements is not null);

        // 还没有布局过时没有有效视口：从祖先推算。
        var viewport = Viewport != s_invalidViewport ? Viewport : EstimateViewport(availableSize);
        var viewportStart = Orientation == Orientation.Horizontal ? viewport.X : viewport.Y;
        var viewportEnd = Orientation == Orientation.Horizontal ? viewport.Right : viewport.Bottom;
        int anchorIndex;
        double anchorU;

        if (_scrollToIndex >= 0 && _scrollToElement is not null)
        {
            anchorIndex = _scrollToIndex;
            anchorU = Orientation == Orientation.Horizontal ? _scrollToElement.Bounds.Left : _scrollToElement.Bounds.Top;
        }
        else
        {
            (anchorIndex, anchorU) = GetOrEstimateAnchorElementForViewport(viewportStart, viewportEnd, items.Count);
        }

        var disjunct = anchorIndex < _realizedElements.FirstIndex || anchorIndex > _realizedElements.LastIndex;

        return new MeasureViewport
        {
            anchorIndex = anchorIndex,
            anchorU = anchorU,
            viewportUStart = viewportStart,
            viewportUEnd = viewportEnd,
            viewportIsDisjunct = disjunct,
        };
    }

    private Control GetOrCreateElement(IReadOnlyList<TItem> items, int index)
    {
        return GetRealizedElement(index) ??
            GetRealizedElement(index, ref _focusedIndex, ref _focusedElement) ??
            GetRealizedElement(index, ref _scrollToIndex, ref _scrollToElement) ??
            GetRecycledOrCreateElement(items, index);
    }

    private Control? GetRealizedElement(int index) => _realizedElements?.GetElement(index);

    private Control? GetRealizedElement(int index, ref int specialIndex, ref Control? specialElement)
    {
        if (specialIndex == index)
        {
            Debug.Assert(specialElement is not null);
            var result = specialElement;

            if (ReferenceEquals(result, _focusedElement))
                _focusedElement!.LostFocus -= OnUnrealizedFocusedElementLostFocus;

            specialIndex = -1;
            specialElement = null;
            return result;
        }

        return null;
    }

    private Control GetRecycledOrCreateElement(IReadOnlyList<TItem> items, int index)
    {
        var item = items[index];
        var e = GetElementFromFactory(item, index);

        if (!ReferenceEquals(e.Theme, ItemContainerTheme))
            e.Theme = ItemContainerTheme;

        e.IsVisible = true;
        RealizeElement(e, item, index);

        if (e.GetVisualParent() is null)
        {
            ((ISetLogicalParent)e).SetParent(this);
            VisualChildren.Add(e);
        }

        return e;
    }

    private double EstimateElementSizeU()
    {
        if (_realizedElements is null)
            return _lastEstimatedElementSizeU;

        var horizontal = Orientation == Orientation.Horizontal;
        var total = 0.0;
        var divisor = 0.0;

        // 只用测量有效的已实例化元素求平均。
        foreach (var element in _realizedElements.Elements)
        {
            if (element is null || !element.IsMeasureValid)
                continue;

            total += horizontal ? element.DesiredSize.Width : element.DesiredSize.Height;
            ++divisor;
        }

        if (divisor == 0 || total == 0)
            return _lastEstimatedElementSizeU;

        return _lastEstimatedElementSizeU = total / divisor;
    }

    private Rect EstimateViewport(Size availableSize)
    {
        var c = this.GetVisualParent();

        if (c is null)
            return default;

        while (c is not null)
        {
            if (!c.Bounds.Equals(default) && c.TransformToVisual(this) is { } transform)
            {
                var r = new Rect(0, 0, c.Bounds.Width, c.Bounds.Height).TransformToAABB(transform);
                return LimitToOwnerSize(Intersect(r, new Rect(0, 0, double.PositiveInfinity, double.PositiveInfinity)));
            }

            c = c.GetVisualParent();
        }

        return new Rect(
            0,
            0,
            double.IsFinite(availableSize.Width) ? availableSize.Width : 0,
            double.IsFinite(availableSize.Height) ? availableSize.Height : 0);
    }

    private Rect LimitToOwnerSize(Rect estimate)
    {
        if (_owner?.MeasureConstraint is not { } limit)
            return estimate;

        if (double.IsFinite(limit.Width) && estimate.Width > limit.Width)
            estimate = estimate.WithWidth(limit.Width);

        if (double.IsFinite(limit.Height) && estimate.Height > limit.Height)
            estimate = estimate.WithHeight(limit.Height);

        return estimate;
    }

    private void RecycleElement(Control element, int index)
    {
        if (element.IsKeyboardFocusWithin)
        {
            // 焦点在其中的元素先不回收（保持焦点），失去焦点时再回收。
            _focusedElement = element;
            _focusedIndex = index;
            _focusedElement.LostFocus += OnUnrealizedFocusedElementLostFocus;
        }
        else
        {
            UnrealizeElement(element);
            element.IsVisible = false;
            ElementFactory!.RecycleElement(element);
            _scrollAnchorProvider?.UnregisterAnchorCandidate(element);
        }
    }

    private void RecycleElementOnItemRemoved(Control element)
    {
        if (element == _focusedElement)
        {
            _focusedElement.LostFocus -= OnUnrealizedFocusedElementLostFocus;
            _focusedElement = null;
            _focusedIndex = -1;
        }

        UnrealizeElementOnItemRemoved(element);
        element.IsVisible = false;
        ElementFactory!.RecycleElement(element);
        _scrollAnchorProvider?.UnregisterAnchorCandidate(element);
    }

    private void TrimUnrealizedChildren()
    {
        var count = LayoutItems?.Count ?? 0;
        var children = VisualChildren;

        if (children.Count > count)
        {
            for (var i = children.Count - 1; i >= 0; --i)
            {
                var child = children[i];

                if (!child.IsVisible)
                {
                    ((ISetLogicalParent)child).SetParent(null);
                    children.RemoveAt(i);
                }
            }
        }
    }

    private void OnItemsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        InvalidateMeasure();

        // 实例化范围之外的焦点元素、滚入视图的元素也要跟着调整（Avalonia 12.1.5 VirtualizingStackPanel.OnItemsChanged）。
        UpdateSpecialElementsOnItemsChanged(e);

        if (_realizedElements is null)
            return;

        switch (e.Action)
        {
            case NotifyCollectionChangedAction.Add:
                _realizedElements.ItemsInserted(e.NewStartingIndex, e.NewItems!.Count, _updateElementIndex);
                break;
            case NotifyCollectionChangedAction.Remove:
                _realizedElements.ItemsRemoved(e.OldStartingIndex, e.OldItems!.Count, _updateElementIndex, _recycleElementOnItemRemoved);
                break;
            case NotifyCollectionChangedAction.Replace:
                _realizedElements.ItemsReplaced(e.OldStartingIndex, e.OldItems!.Count, _recycleElementOnItemRemoved);
                break;
            case NotifyCollectionChangedAction.Move:
                if (e.OldStartingIndex < 0)
                    goto case NotifyCollectionChangedAction.Reset;

                _realizedElements.ItemsRemoved(e.OldStartingIndex, e.OldItems!.Count, _updateElementIndex, _recycleElementOnItemRemoved);
                var insertIndex = e.NewStartingIndex;

                if (e.NewStartingIndex > e.OldStartingIndex)
                    insertIndex -= e.OldItems.Count - 1;

                _realizedElements.ItemsInserted(insertIndex, e.NewItems!.Count, _updateElementIndex);
                break;
            case NotifyCollectionChangedAction.Reset:
                _realizedElements.ItemsReset(_recycleElementOnItemRemoved);
                break;
        }
    }

    private void UpdateSpecialElementsOnItemsChanged(NotifyCollectionChangedEventArgs e)
    {
        switch (e.Action)
        {
            case NotifyCollectionChangedAction.Add:
                if (_focusedElement is not null && e.NewStartingIndex <= _focusedIndex)
                {
                    var oldIndex = _focusedIndex;
                    _focusedIndex += e.NewItems!.Count;
                    _updateElementIndex(_focusedElement, oldIndex, _focusedIndex);
                }

                if (_scrollToElement is not null && e.NewStartingIndex <= _scrollToIndex)
                    _scrollToIndex += e.NewItems!.Count;
                break;
            case NotifyCollectionChangedAction.Remove:
                if (_focusedElement is not null)
                {
                    if (e.OldStartingIndex <= _focusedIndex && _focusedIndex < e.OldStartingIndex + e.OldItems!.Count)
                    {
                        RecycleFocusedElement();
                    }
                    else if (e.OldStartingIndex < _focusedIndex)
                    {
                        var oldIndex = _focusedIndex;
                        _focusedIndex -= e.OldItems!.Count;
                        _updateElementIndex(_focusedElement, oldIndex, _focusedIndex);
                    }
                }

                if (_scrollToElement is not null)
                {
                    if (e.OldStartingIndex <= _scrollToIndex && _scrollToIndex < e.OldStartingIndex + e.OldItems!.Count)
                        RecycleScrollToElement();
                    else if (e.OldStartingIndex < _scrollToIndex)
                        _scrollToIndex -= e.OldItems!.Count;
                }
                break;
            case NotifyCollectionChangedAction.Replace:
                if (_focusedElement is not null && e.OldStartingIndex <= _focusedIndex && _focusedIndex < e.OldStartingIndex + e.OldItems!.Count)
                    RecycleFocusedElement();

                if (_scrollToElement is not null && e.OldStartingIndex <= _scrollToIndex && _scrollToIndex < e.OldStartingIndex + e.OldItems!.Count)
                    RecycleScrollToElement();
                break;
            case NotifyCollectionChangedAction.Move:
                if (e.OldStartingIndex < 0)
                    goto case NotifyCollectionChangedAction.Reset;

                if (_focusedElement is not null)
                {
                    if (e.OldStartingIndex <= _focusedIndex && _focusedIndex < e.OldStartingIndex + e.OldItems!.Count)
                    {
                        var oldIndex = _focusedIndex;
                        _focusedIndex = e.NewStartingIndex + (_focusedIndex - e.OldStartingIndex);
                        _updateElementIndex(_focusedElement, oldIndex, _focusedIndex);
                    }
                    else
                    {
                        var newFocusedIndex = _focusedIndex;

                        if (e.OldStartingIndex < _focusedIndex)
                            newFocusedIndex -= e.OldItems!.Count;

                        if (e.NewStartingIndex <= newFocusedIndex)
                            newFocusedIndex += e.NewItems!.Count;

                        if (newFocusedIndex != _focusedIndex)
                        {
                            var oldIndex = _focusedIndex;
                            _focusedIndex = newFocusedIndex;
                            _updateElementIndex(_focusedElement, oldIndex, _focusedIndex);
                        }
                    }
                }

                if (_scrollToElement is not null)
                {
                    if (e.OldStartingIndex <= _scrollToIndex && _scrollToIndex < e.OldStartingIndex + e.OldItems!.Count)
                    {
                        _scrollToIndex = e.NewStartingIndex + (_scrollToIndex - e.OldStartingIndex);
                    }
                    else
                    {
                        var newScrollToIndex = _scrollToIndex;

                        if (e.OldStartingIndex < _scrollToIndex)
                            newScrollToIndex -= e.OldItems!.Count;

                        if (e.NewStartingIndex <= newScrollToIndex)
                            newScrollToIndex += e.NewItems!.Count;

                        _scrollToIndex = newScrollToIndex;
                    }
                }
                break;
            case NotifyCollectionChangedAction.Reset:
                if (_focusedElement is not null)
                    RecycleFocusedElement();
                if (_scrollToElement is not null)
                    RecycleScrollToElement();
                break;
        }
    }

    private void RecycleFocusedElement()
    {
        if (_focusedElement is not null)
            RecycleElementOnItemRemoved(_focusedElement);

        _focusedElement = null;
        _focusedIndex = -1;
    }

    private void RecycleScrollToElement()
    {
        if (_scrollToElement is not null)
            RecycleElementOnItemRemoved(_scrollToElement);

        _scrollToElement = null;
        _scrollToIndex = -1;
    }

    private void OnUnrealizedFocusedElementLostFocus(object? sender, RoutedEventArgs e)
    {
        if (_focusedElement is null || sender != _focusedElement)
            return;

        // 不立刻回收，等这一轮焦点变化结束（Input 优先级）再看焦点是否还在元素内。
        // LostFocus 会从元素内部冒泡上来：焦点在元素内部移动（单元格 → 编辑框），或暂时落到表格本身（点击滚动条，
        // TreeDataGrid 随后以更高的优先级把焦点放回原处）时，立刻回收会把滚出视口的编辑中的行收掉、编辑被放弃。
        if (!_unrealizedFocusCheckPending)
        {
            _unrealizedFocusCheckPending = true;
            Dispatcher.UIThread.Post(RecycleUnrealizedFocusedElementIfFocusLeft, DispatcherPriority.Input);
        }
    }

    private void RecycleUnrealizedFocusedElementIfFocusLeft()
    {
        _unrealizedFocusCheckPending = false;

        if (_focusedElement is null || _focusedElement.IsKeyboardFocusWithin)
            return;

        _focusedElement.LostFocus -= OnUnrealizedFocusedElementLostFocus;
        var element = _focusedElement;
        var index = _focusedIndex;
        _focusedElement = null;
        _focusedIndex = -1;
        RecycleElement(element, index);
    }

    private static bool HasInfinity(Size s) => double.IsInfinity(s.Width) || double.IsInfinity(s.Height);

    // 修正 Avalonia#15075 的相交计算。
    private static Rect Intersect(Rect a, Rect b)
    {
        var newLeft = a.X > b.X ? a.X : b.X;
        var newTop = a.Y > b.Y ? a.Y : b.Y;
        var newRight = a.Right < b.Right ? a.Right : b.Right;
        var newBottom = a.Bottom < b.Bottom ? a.Bottom : b.Bottom;

        if (newRight >= newLeft && newBottom >= newTop)
            return new Rect(newLeft, newTop, newRight - newLeft, newBottom - newTop);

        return default;
    }

    private struct MeasureViewport
    {
        public int anchorIndex;
        public double anchorU;
        public double viewportUStart;
        public double viewportUEnd;
        public double measuredV;
        public double realizedEndU;
        public int lastIndex;
        public bool viewportIsDisjunct;
    }
}
