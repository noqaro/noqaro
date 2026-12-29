using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using Noqaro.Jewel.Themes;

namespace Noqaro.Jewel.Controls;

/// <summary>
/// Dual-zone tab strip panel providing a sticky/frozen leading pinned container (with elastic width cap and independent scroll)
/// and a hard-clipped horizontally scrollable unpinned container, plus zero-churn live drag displacement.
/// </summary>
public sealed class AdvancedTabStripPanel : Panel, ILogicalScrollable
{
    private const double PinnedDividerThickness = 1.0;
    private const double EdgeAutoScrollMargin = 24.0;
    private const double MaxAutoScrollSpeed = 360.0;
    private const double ScrollEpsilon = 0.5;

    private static readonly RectangleGeometry EmptyClip = new(new Rect(0, 0, 0, 0));

    private readonly Dictionary<Control, double> _visualSlotX = [];
    private AdvancedTabStrip? _ownerStrip;
    private Size _extent;
    private Size _viewport;
    private Vector _offset;
    private double _pinnedOffsetX;
    private double _maxPinnedWidthRatio = 0.5;

    private Control? _dragContainer;
    private bool _dragIsPinned;
    private int _dragSourceSlot = -1;
    private int _dragTargetSlot = -1;
    private double _dragGrabOffset;
    private double _dragStartPanelX;
    private double _dragPointerPanelX;

    public AdvancedTabStripPanel()
    {
        Background = Brushes.Transparent;
        ClipToBounds = true;
    }

    public event EventHandler? ScrollInvalidated;

    internal event Action? MetricsChanged;

    public double PinnedViewportWidth { get; private set; }

    public double PinnedExtentWidth { get; private set; }

    public double UnpinnedViewportLeft { get; private set; }

    public double PinnedOffsetX
    {
        get => _pinnedOffsetX;
        set
        {
            var max = Math.Max(0, PinnedExtentWidth - PinnedViewportWidth);
            var clamped = Math.Clamp(value, 0, max);
            if (Math.Abs(clamped - _pinnedOffsetX) <= 0.01)
                return;

            _pinnedOffsetX = clamped;
            InvalidateArrange();
            MetricsChanged?.Invoke();
        }
    }

    internal double MaxPinnedWidthRatio
    {
        get => _maxPinnedWidthRatio;
        set
        {
            var clamped = Math.Clamp(value, 0.2, 0.8);
            if (Math.Abs(clamped - _maxPinnedWidthRatio) <= 0.001)
                return;

            _maxPinnedWidthRatio = clamped;
            InvalidateMeasure();
        }
    }

    public bool CanHorizontallyScroll { get; set; } = true;

    public bool CanVerticallyScroll { get; set; }

    public bool IsLogicalScrollEnabled => true;

    public Size ScrollSize => new(36, 0);

    public Size PageScrollSize => new(Math.Max(36, _viewport.Width - UnpinnedViewportLeft), 0);

    public Size Extent => _extent;

    public Size Viewport => _viewport;

    public Vector Offset
    {
        get => _offset;
        set
        {
            var maxX = Math.Max(0, _extent.Width - _viewport.Width);
            var clampedX = Math.Clamp(value.X, 0, maxX);
            if (Math.Abs(clampedX - _offset.X) <= 0.01)
                return;

            _offset = new Vector(clampedX, 0);
            InvalidateArrange();
            RaiseScrollInvalidated(EventArgs.Empty);
        }
    }

    public bool BringIntoView(Control target, Rect targetRect)
    {
        var container = FindDirectChild(target);
        return container is not null && EnsureContainerVisible(container, edgePadding: 0);
    }

    public Control? GetControlInDirection(NavigationDirection direction, Control? from) => null;

    public void RaiseScrollInvalidated(EventArgs e) => ScrollInvalidated?.Invoke(this, e);

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _ownerStrip = this.FindAncestorOfType<AdvancedTabStrip>();
        _ownerStrip?.AttachPanel(this);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _ownerStrip?.DetachPanel(this);
        _ownerStrip = null;
        _dragContainer = null;
        _visualSlotX.Clear();
        base.OnDetachedFromVisualTree(e);
    }

    internal IReadOnlyList<Control> GetVisualOrderedChildren()
    {
        var (pinned, unpinned) = PartitionChildren();
        var list = new List<Control>(pinned.Count + unpinned.Count);
        list.AddRange(pinned);
        list.AddRange(unpinned);
        return list;
    }

    internal IReadOnlyList<Control> GetPartitionChildren(bool isPinned)
    {
        var (pinned, unpinned) = PartitionChildren();
        return isPinned ? pinned : unpinned;
    }

    internal bool EnsureContainerVisible(Control container, double edgePadding = 16)
    {
        var (pinned, unpinned) = PartitionChildren();
        var isPinned = (container as AdvancedTabStripItem)?.IsPinned == true;
        var list = isPinned ? pinned : unpinned;

        var cursor = 0.0;
        var found = false;
        var itemLeft = 0.0;
        var itemWidth = 0.0;

        foreach (var child in list)
        {
            var w = child.DesiredSize.Width;
            if (ReferenceEquals(child, container))
            {
                itemLeft = cursor;
                itemWidth = w;
                found = true;
                break;
            }
            cursor += w;
        }

        if (!found)
            return false;

        var itemRight = itemLeft + itemWidth;

        if (isPinned)
        {
            var maxPin = Math.Max(0, PinnedExtentWidth - PinnedViewportWidth);
            if (maxPin <= ScrollEpsilon)
                return false;

            var nextPin = _pinnedOffsetX;
            if (itemLeft < _pinnedOffsetX)
                nextPin = itemLeft;
            else if (itemRight > _pinnedOffsetX + PinnedViewportWidth)
                nextPin = itemRight - PinnedViewportWidth;

            nextPin = Math.Clamp(nextPin, 0, maxPin);
            if (Math.Abs(nextPin - _pinnedOffsetX) <= 0.01)
                return false;

            PinnedOffsetX = nextPin;
            return true;
        }
        else
        {
            var unpinnedViewW = Math.Max(0, _viewport.Width - UnpinnedViewportLeft);
            var maxUnpin = Math.Max(0, _extent.Width - _viewport.Width);
            if (maxUnpin <= ScrollEpsilon || unpinnedViewW <= 1)
                return false;

            if (itemLeft >= _offset.X - 0.5 && itemRight <= _offset.X + unpinnedViewW + 0.5)
                return false;

            var leftMargin = PinnedViewportWidth > ScrollEpsilon ? 0.0 : edgePadding;
            var rightMargin = Math.Min(edgePadding, unpinnedViewW * 0.25);

            var nextX = _offset.X;
            if (itemLeft < _offset.X + leftMargin)
                nextX = itemLeft - leftMargin;
            else if (itemRight > _offset.X + unpinnedViewW - rightMargin)
                nextX = itemRight - unpinnedViewW + rightMargin;

            nextX = Math.Clamp(nextX, 0, maxUnpin);
            if (Math.Abs(nextX - _offset.X) <= 0.01)
                return false;

            Offset = new Vector(nextX, 0);
            return true;
        }
    }

    internal bool BeginDrag(Control container, double pointerPanelX)
    {
        var (pinned, unpinned) = PartitionChildren();
        var isPinned = (container as AdvancedTabStripItem)?.IsPinned == true;
        var partition = isPinned ? pinned : unpinned;
        var slot = partition.IndexOf(container);
        if (slot < 0 || partition.Count <= 1)
            return false;

        _dragContainer = container;
        _dragIsPinned = isPinned;
        _dragSourceSlot = slot;
        _dragTargetSlot = slot;
        _dragStartPanelX = pointerPanelX;
        _dragPointerPanelX = pointerPanelX;

        _visualSlotX.Clear();
        var cursor = 0.0;
        for (var i = 0; i < partition.Count; i++)
        {
            var c = partition[i];
            if (i == slot)
            {
                var contentPointerX = ToPartitionContentX(pointerPanelX, isPinned);
                _dragGrabOffset = contentPointerX - cursor;
            }
            else
            {
                _visualSlotX[c] = cursor;
            }
            cursor += c.DesiredSize.Width;
        }

        InvalidateArrange();
        return true;
    }

    internal void UpdateDrag(double pointerPanelX)
    {
        if (_dragContainer is null)
            return;

        _dragPointerPanelX = pointerPanelX;
        var partition = GetPartitionChildren(_dragIsPinned);
        var currentSourceIdx = -1;
        for (var i = 0; i < partition.Count; i++)
        {
            if (ReferenceEquals(partition[i], _dragContainer))
            {
                currentSourceIdx = i;
                break;
            }
        }

        if (currentSourceIdx < 0)
            return;

        _dragSourceSlot = currentSourceIdx;
        _dragTargetSlot = Math.Clamp(_dragTargetSlot, 0, partition.Count - 1);

        var preview = new List<Control>(partition);
        MoveInList(preview, _dragSourceSlot, _dragTargetSlot);

        var posX = new double[preview.Count];
        var partitionExtent = RecomputePositions(preview, posX);

        var dragW = _dragContainer.DesiredSize.Width;
        var contentPointerX = ToPartitionContentX(pointerPanelX, _dragIsPinned);
        var clampedDragLeft = Math.Clamp(contentPointerX - _dragGrabOffset, 0, Math.Max(0, partitionExtent - dragW));

        while (true)
        {
            if (_dragTargetSlot > 0)
            {
                var leftNeighbor = preview[_dragTargetSlot - 1];
                var leftMid = posX[_dragTargetSlot - 1] + (leftNeighbor.DesiredSize.Width * 0.5);
                if (clampedDragLeft < leftMid)
                {
                    MoveInList(preview, _dragTargetSlot, _dragTargetSlot - 1);
                    _dragTargetSlot--;
                    RecomputePositions(preview, posX);
                    continue;
                }
            }

            if (_dragTargetSlot < preview.Count - 1)
            {
                var rightNeighbor = preview[_dragTargetSlot + 1];
                var rightMid = posX[_dragTargetSlot + 1] + (rightNeighbor.DesiredSize.Width * 0.5);
                if (clampedDragLeft + dragW > rightMid)
                {
                    MoveInList(preview, _dragTargetSlot, _dragTargetSlot + 1);
                    _dragTargetSlot++;
                    RecomputePositions(preview, posX);
                    continue;
                }
            }

            break;
        }

        InvalidateArrange();
    }

    internal void StepDragFrame(double dtSeconds)
    {
        if (_dragContainer is null)
            return;

        var dt = Math.Clamp(dtSeconds, 0.001, 0.05);

        // 1. Edge auto-scroll inside the active partition's viewport
        var vpLeft = _dragIsPinned ? 0.0 : UnpinnedViewportLeft;
        var vpRight = _dragIsPinned ? PinnedViewportWidth : Bounds.Width;
        var vpWidth = Math.Max(0, vpRight - vpLeft);
        var maxOffset = _dragIsPinned
            ? Math.Max(0, PinnedExtentWidth - PinnedViewportWidth)
            : Math.Max(0, _extent.Width - _viewport.Width);

        if (maxOffset > ScrollEpsilon && vpWidth > 4)
        {
            var zone = Math.Min(EdgeAutoScrollMargin, vpWidth * 0.3);
            var currentOffset = _dragIsPinned ? _pinnedOffsetX : _offset.X;
            var distLeft = _dragPointerPanelX - vpLeft;
            var distRight = vpRight - _dragPointerPanelX;
            var speed = 0.0;

            if (distLeft < zone && currentOffset > 0 && _dragPointerPanelX < _dragStartPanelX - 1.0)
            {
                var ratio = Math.Clamp((zone - distLeft) / zone, 0, 1.5);
                speed = -MaxAutoScrollSpeed * ratio;
            }
            else if (distRight < zone && currentOffset < maxOffset && _dragPointerPanelX > _dragStartPanelX + 1.0)
            {
                var ratio = Math.Clamp((zone - distRight) / zone, 0, 1.5);
                speed = MaxAutoScrollSpeed * ratio;
            }

            if (Math.Abs(speed) > 0.1)
            {
                var next = Math.Clamp(currentOffset + (speed * dt), 0, maxOffset);
                if (Math.Abs(next - currentOffset) > 0.05)
                {
                    if (_dragIsPinned)
                        PinnedOffsetX = next;
                    else
                        Offset = new Vector(next, 0);

                    UpdateDrag(_dragPointerPanelX);
                }
            }
        }

        // 2. Smooth exponential glide for displaced sibling slots
        var partition = GetPartitionChildren(_dragIsPinned);
        if (_dragSourceSlot >= 0 && _dragSourceSlot < partition.Count)
        {
            var preview = new List<Control>(partition);
            MoveInList(preview, _dragSourceSlot, Math.Clamp(_dragTargetSlot, 0, preview.Count - 1));

            var cursor = 0.0;
            var anyMoving = false;
            var alpha = 1.0 - Math.Pow(0.001, dt * 8.0); // ~130ms smooth settle

            foreach (var item in preview)
            {
                var w = item.DesiredSize.Width;
                if (!ReferenceEquals(item, _dragContainer))
                {
                    if (!_visualSlotX.TryGetValue(item, out var curX))
                    {
                        _visualSlotX[item] = cursor;
                    }
                    else
                    {
                        var diff = cursor - curX;
                        if (Math.Abs(diff) > 0.4)
                        {
                            _visualSlotX[item] = curX + (diff * alpha);
                            anyMoving = true;
                        }
                        else if (Math.Abs(diff) > 0.001)
                        {
                            _visualSlotX[item] = cursor;
                            anyMoving = true;
                        }
                    }
                }
                cursor += w;
            }

            if (anyMoving)
                InvalidateArrange();
        }
    }

    internal (bool Reordered, int OldGlobalIndex, int NewGlobalIndex) EndDrag(bool commit, SelectingItemsControl owner)
    {
        if (_dragContainer is null)
            return (false, -1, -1);

        var partition = GetPartitionChildren(_dragIsPinned);
        var srcSlot = _dragSourceSlot;
        var dstSlot = Math.Clamp(_dragTargetSlot, 0, Math.Max(0, partition.Count - 1));

        _dragContainer = null;
        _dragSourceSlot = -1;
        _dragTargetSlot = -1;
        _visualSlotX.Clear();
        InvalidateArrange();

        if (!commit ||
            srcSlot < 0 ||
            srcSlot >= partition.Count ||
            dstSlot < 0 ||
            dstSlot >= partition.Count ||
            srcSlot == dstSlot)
        {
            return (false, -1, -1);
        }

        var oldGlobal = owner.IndexFromContainer(partition[srcSlot]);
        var newGlobal = owner.IndexFromContainer(partition[dstSlot]);
        if (oldGlobal < 0 || newGlobal < 0 || oldGlobal == newGlobal)
            return (false, -1, -1);

        return (true, oldGlobal, newGlobal);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var childConstraint = new Size(double.PositiveInfinity, availableSize.Height);
        var (pinned, unpinned) = PartitionChildren();

        var pinnedExtent = 0.0;
        var unpinnedExtent = 0.0;
        var maxHeight = 0.0;

        foreach (var child in pinned)
        {
            child.Measure(childConstraint);
            pinnedExtent += child.DesiredSize.Width;
            maxHeight = Math.Max(maxHeight, child.DesiredSize.Height);
        }

        foreach (var child in unpinned)
        {
            child.Measure(childConstraint);
            unpinnedExtent += child.DesiredSize.Width;
            maxHeight = Math.Max(maxHeight, child.DesiredSize.Height);
        }

        var hasPinned = pinned.Count > 0;
        var sepW = hasPinned ? PinnedDividerThickness : 0.0;

        if (!double.IsFinite(availableSize.Width))
        {
            UpdateMetrics(
                totalWidth: pinnedExtent + sepW + unpinnedExtent,
                height: double.IsFinite(availableSize.Height) ? availableSize.Height : maxHeight,
                pinnedExtent: pinnedExtent,
                unpinnedExtent: unpinnedExtent,
                hasPinned: hasPinned,
                hasUnpinned: unpinned.Count > 0);
            return new Size(pinnedExtent + sepW + unpinnedExtent, maxHeight);
        }

        var totalW = Math.Max(0, availableSize.Width);
        UpdateMetrics(
            totalWidth: totalW,
            height: double.IsFinite(availableSize.Height) ? availableSize.Height : maxHeight,
            pinnedExtent: pinnedExtent,
            unpinnedExtent: unpinnedExtent,
            hasPinned: hasPinned,
            hasUnpinned: unpinned.Count > 0);

        var naturalTotal = PinnedViewportWidth + sepW + unpinnedExtent;
        return new Size(Math.Min(totalW, naturalTotal), maxHeight);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var (pinned, unpinned) = PartitionChildren();
        var pinnedExtent = 0.0;
        foreach (var c in pinned)
            pinnedExtent += c.DesiredSize.Width;

        var unpinnedExtent = 0.0;
        foreach (var c in unpinned)
            unpinnedExtent += c.DesiredSize.Width;

        UpdateMetrics(
            totalWidth: finalSize.Width,
            height: finalSize.Height,
            pinnedExtent: pinnedExtent,
            unpinnedExtent: unpinnedExtent,
            hasPinned: pinned.Count > 0,
            hasUnpinned: unpinned.Count > 0);

        // Arrange Pinned Zone [0, PinnedViewportWidth)
        var clipPinnedZone = PinnedExtentWidth > PinnedViewportWidth + ScrollEpsilon || (_dragContainer is not null && _dragIsPinned);
        var pinnedClipRight = clipPinnedZone ? PinnedViewportWidth : double.PositiveInfinity;
        ArrangePartition(
            pinned,
            isPinnedPartition: true,
            zoneOriginX: 0,
            zoneViewportWidth: PinnedViewportWidth,
            scrollOffsetX: _pinnedOffsetX,
            partitionExtent: pinnedExtent,
            height: finalSize.Height,
            clipMinX: clipPinnedZone ? 0 : double.NegativeInfinity,
            clipMaxX: pinnedClipRight);

        // Arrange Unpinned Zone [UnpinnedViewportLeft, finalSize.Width)
        var clipUnpinnedLeft = UnpinnedViewportLeft > 0.05 ? UnpinnedViewportLeft : double.NegativeInfinity;
        ArrangePartition(
            unpinned,
            isPinnedPartition: false,
            zoneOriginX: UnpinnedViewportLeft,
            zoneViewportWidth: Math.Max(0, finalSize.Width - UnpinnedViewportLeft),
            scrollOffsetX: _offset.X,
            partitionExtent: unpinnedExtent,
            height: finalSize.Height,
            clipMinX: clipUnpinnedLeft,
            clipMaxX: double.PositiveInfinity);

        return finalSize;
    }

    private void ArrangePartition(
        List<Control> partition,
        bool isPinnedPartition,
        double zoneOriginX,
        double zoneViewportWidth,
        double scrollOffsetX,
        double partitionExtent,
        double height,
        double clipMinX,
        double clipMaxX)
    {
        if (partition.Count == 0)
            return;

        var isDraggingThisPartition = _dragContainer is not null &&
                                      _dragIsPinned == isPinnedPartition &&
                                      partition.Contains(_dragContainer);

        if (!isDraggingThisPartition)
        {
            var cursor = 0.0;
            foreach (var child in partition)
            {
                var w = child.DesiredSize.Width;
                var screenX = zoneOriginX + cursor - scrollOffsetX;
                child.Arrange(new Rect(screenX, 0, w, height));
                ApplyHorizontalClip(child, screenX, w, height, clipMinX, clipMaxX);
                cursor += w;
            }
            return;
        }

        var srcIdx = partition.IndexOf(_dragContainer!);
        var dstIdx = Math.Clamp(_dragTargetSlot, 0, partition.Count - 1);
        var preview = new List<Control>(partition);
        MoveInList(preview, srcIdx, dstIdx);

        var maxContentRight = isPinnedPartition
            ? partitionExtent
            : Math.Max(partitionExtent, zoneViewportWidth + scrollOffsetX);

        var targetCursor = 0.0;
        foreach (var child in preview)
        {
            var w = child.DesiredSize.Width;
            if (ReferenceEquals(child, _dragContainer))
            {
                var contentPointerX = ToPartitionContentX(_dragPointerPanelX, isPinnedPartition);
                var dragContentX = Math.Clamp(contentPointerX - _dragGrabOffset, 0, Math.Max(0, maxContentRight - w));
                var screenX = zoneOriginX + dragContentX - scrollOffsetX;
                child.Arrange(new Rect(screenX, 0, w, height));
                ApplyHorizontalClip(child, screenX, w, height, clipMinX, clipMaxX);
            }
            else
            {
                var contentX = _visualSlotX.TryGetValue(child, out var animatedX) ? animatedX : targetCursor;
                var screenX = zoneOriginX + contentX - scrollOffsetX;
                child.Arrange(new Rect(screenX, 0, w, height));
                ApplyHorizontalClip(child, screenX, w, height, clipMinX, clipMaxX);
            }
            targetCursor += w;
        }
    }

    private static void ApplyHorizontalClip(
        Control child,
        double screenX,
        double width,
        double height,
        double minVisibleX,
        double maxVisibleX)
    {
        var hasMin = double.IsFinite(minVisibleX);
        var hasMax = double.IsFinite(maxVisibleX);

        if (!hasMin && !hasMax)
        {
            if (child.Clip is not null)
                child.Clip = null;
            return;
        }

        if (width <= 0 ||
            height <= 0 ||
            (hasMin && screenX + width <= minVisibleX + 0.05) ||
            (hasMax && screenX >= maxVisibleX - 0.05))
        {
            child.Clip = EmptyClip;
            return;
        }

        var needsLeftCut = hasMin && screenX < minVisibleX - 0.05;
        var needsRightCut = hasMax && screenX + width > maxVisibleX + 0.05;
        if (needsLeftCut || needsRightCut)
        {
            var clipLeft = needsLeftCut ? Math.Max(0, minVisibleX - screenX) : 0.0;
            var clipRight = needsRightCut ? Math.Min(width, maxVisibleX - screenX) : width;
            child.Clip = new RectangleGeometry(new Rect(clipLeft, 0, Math.Max(0, clipRight - clipLeft), height));
            return;
        }

        if (child.Clip is not null)
            child.Clip = null;
    }

    private void UpdateMetrics(
        double totalWidth,
        double height,
        double pinnedExtent,
        double unpinnedExtent,
        bool hasPinned,
        bool hasUnpinned)
    {
        var prevPinnedView = PinnedViewportWidth;
        var prevPinnedExt = PinnedExtentWidth;
        var prevUnpinnedLeft = UnpinnedViewportLeft;
        var prevExtent = _extent;
        var prevViewport = _viewport;
        var prevOffset = _offset;

        double pinnedViewW;
        double sepW;

        if (!hasPinned)
        {
            pinnedViewW = 0;
            sepW = 0;
        }
        else
        {
            sepW = PinnedDividerThickness;
            var availForTabs = Math.Max(0, totalWidth - sepW);
            if (!hasUnpinned)
            {
                pinnedViewW = Math.Min(pinnedExtent, availForTabs);
            }
            else
            {
                var unpinnedReserve = Math.Min(unpinnedExtent, Math.Floor(availForTabs * (1.0 - _maxPinnedWidthRatio)));
                var elasticCap = Math.Max(0, availForTabs - unpinnedReserve);
                pinnedViewW = Math.Min(pinnedExtent, elasticCap);
            }
        }

        PinnedExtentWidth = pinnedExtent;
        PinnedViewportWidth = pinnedViewW;
        UnpinnedViewportLeft = hasPinned ? pinnedViewW + sepW : 0.0;

        var maxPinOffset = Math.Max(0, pinnedExtent - pinnedViewW);
        _pinnedOffsetX = Math.Clamp(_pinnedOffsetX, 0, maxPinOffset);

        _viewport = new Size(Math.Max(0, totalWidth), Math.Max(0, height));
        _extent = new Size(UnpinnedViewportLeft + unpinnedExtent, _viewport.Height);

        var maxUnpinOffset = Math.Max(0, _extent.Width - _viewport.Width);
        _offset = new Vector(Math.Clamp(_offset.X, 0, maxUnpinOffset), 0);

        var scrollChanged = _extent != prevExtent || _viewport != prevViewport || _offset != prevOffset;
        var pinMetricsChanged = Math.Abs(prevPinnedView - PinnedViewportWidth) > 0.05 ||
                                Math.Abs(prevPinnedExt - PinnedExtentWidth) > 0.05 ||
                                Math.Abs(prevUnpinnedLeft - UnpinnedViewportLeft) > 0.05;

        if (scrollChanged)
            RaiseScrollInvalidated(EventArgs.Empty);

        if (pinMetricsChanged || scrollChanged)
        {
            _ownerStrip?.SyncPinnedPseudoClasses(hasPinned, PinnedExtentWidth > PinnedViewportWidth + ScrollEpsilon);
            MetricsChanged?.Invoke();
            InvalidateVisual();
        }
    }

    private double ToPartitionContentX(double pointerPanelX, bool isPinned) =>
        isPinned
            ? pointerPanelX + _pinnedOffsetX
            : (pointerPanelX - UnpinnedViewportLeft) + _offset.X;

    private (List<Control> Pinned, List<Control> Unpinned) PartitionChildren()
    {
        var pinned = new List<Control>();
        var unpinned = new List<Control>();

        foreach (var child in Children)
        {
            if (!child.IsVisible)
                continue;

            if ((child as AdvancedTabStripItem)?.IsPinned == true)
                pinned.Add(child);
            else
                unpinned.Add(child);
        }

        return (pinned, unpinned);
    }

    private Control? FindDirectChild(Control descendant)
    {
        Control? current = descendant;
        while (current is not null)
        {
            if (ReferenceEquals(current.Parent, this))
                return current;
            current = current.GetVisualParent() as Control;
        }
        return null;
    }

    private static double RecomputePositions(List<Control> items, double[] posX)
    {
        var cursor = 0.0;
        for (var i = 0; i < items.Count; i++)
        {
            posX[i] = cursor;
            cursor += items[i].DesiredSize.Width;
        }
        return cursor;
    }

    private static void MoveInList<T>(List<T> list, int from, int to)
    {
        if (from == to)
            return;
        var item = list[from];
        list.RemoveAt(from);
        list.Insert(to, item);
    }
}
