using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Metadata;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Noqaro.Jewel.Controls;

/// <summary>
/// Content-free advanced tab strip supporting a sticky leading pinned container, overflow scrolling,
/// single-strip partition-constrained horizontal drag/keyboard reordering, and optional leading/trailing content.
/// </summary>
[TemplatePart("PART_LeftContentPresenter", typeof(ContentPresenter))]
[TemplatePart("PART_TabScrollViewer", typeof(TabScrollViewer))]
[TemplatePart("PART_ItemsPresenter", typeof(ItemsPresenter))]
[TemplatePart("PART_PinnedDivider", typeof(Border))]
[TemplatePart("PART_PinnedScrollThumb", typeof(Border))]
[TemplatePart("PART_RightContentPresenter", typeof(ContentPresenter))]
[PseudoClasses(":editor", ":dragging", ":has-pinned", ":pinned-overflow")]
public class AdvancedTabStrip : TabStrip
{
    private const double DragThreshold = 4.0;

    public static readonly StyledProperty<TabVariant> VariantProperty =
        AvaloniaProperty.Register<AdvancedTabStrip, TabVariant>(nameof(Variant), TabVariant.Default);

    public static readonly StyledProperty<bool> ShowDividerProperty =
        AvaloniaProperty.Register<AdvancedTabStrip, bool>(nameof(ShowDivider), defaultValue: true);

    public static readonly StyledProperty<bool> IsActiveProperty =
        AvaloniaProperty.Register<AdvancedTabStrip, bool>(nameof(IsActive), defaultValue: true);

    public static readonly StyledProperty<bool> CanReorderTabsProperty =
        AvaloniaProperty.Register<AdvancedTabStrip, bool>(nameof(CanReorderTabs), defaultValue: true);

    public static readonly StyledProperty<double> MaxPinnedWidthRatioProperty =
        AvaloniaProperty.Register<AdvancedTabStrip, double>(
            nameof(MaxPinnedWidthRatio),
            defaultValue: 0.5,
            coerce: static (_, v) => Math.Clamp(v, 0.2, 0.8));

    public static readonly StyledProperty<object?> LeftContentProperty =
        AvaloniaProperty.Register<AdvancedTabStrip, object?>(nameof(LeftContent));

    public static readonly StyledProperty<object?> RightContentProperty =
        AvaloniaProperty.Register<AdvancedTabStrip, object?>(nameof(RightContent));

    public static readonly RoutedEvent<TabClosingEventArgs> TabClosingEvent =
        RoutedEvent.Register<AdvancedTabStrip, TabClosingEventArgs>(nameof(TabClosing), RoutingStrategies.Bubble);

    public static readonly RoutedEvent<TabClosedEventArgs> TabClosedEvent =
        RoutedEvent.Register<AdvancedTabStrip, TabClosedEventArgs>(nameof(TabClosed), RoutingStrategies.Bubble);

    public static readonly RoutedEvent<TabReorderedEventArgs> TabReorderedEvent =
        RoutedEvent.Register<AdvancedTabStrip, TabReorderedEventArgs>(nameof(TabReordered), RoutingStrategies.Bubble);

    private AdvancedTabStripPanel? _panel;
    private Border? _pinnedDivider;
    private Border? _pinnedScrollThumb;
    private IPointer? _pressPointer;
    private AdvancedTabStripItem? _pressItem;
    private Point _pressPointInStrip;
    private bool _isDragging;
    private bool _isMutatingItems;
    private TopLevel? _topLevel;
    private DispatcherTimer? _dragFrameTimer;
    private long _lastFrameTicks;

    static AdvancedTabStrip()
    {
        VariantProperty.Changed.AddClassHandler<AdvancedTabStrip>((x, _) => x.SyncContainers());
        IsActiveProperty.Changed.AddClassHandler<AdvancedTabStrip>((x, _) => x.SyncContainers());
        CanReorderTabsProperty.Changed.AddClassHandler<AdvancedTabStrip>((x, _) =>
        {
            if (!x.CanReorderTabs && x._isDragging)
                x.FinishDrag(commit: false);
        });
        MaxPinnedWidthRatioProperty.Changed.AddClassHandler<AdvancedTabStrip>((x, _) =>
        {
            if (x._panel is not null)
                x._panel.MaxPinnedWidthRatio = x.MaxPinnedWidthRatio;
        });
    }

    public AdvancedTabStrip()
    {
        AddHandler(AdvancedTabStripItem.ClosingEvent, OnItemClosing);
        AddHandler(AdvancedTabStripItem.ClosedEvent, OnItemClosed);
        AddHandler(PointerPressedEvent, OnStripPointerPressed, RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(PointerMovedEvent, OnStripPointerMoved, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerReleasedEvent, OnStripPointerReleased, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerCaptureLostEvent, OnStripPointerCaptureLost, RoutingStrategies.Tunnel, handledEventsToo: true);
        SyncContainers();
    }

    protected override Type StyleKeyOverride => typeof(AdvancedTabStrip);

    public event EventHandler<TabClosingEventArgs>? TabClosing
    {
        add => AddHandler(TabClosingEvent, value);
        remove => RemoveHandler(TabClosingEvent, value);
    }

    public event EventHandler<TabClosedEventArgs>? TabClosed
    {
        add => AddHandler(TabClosedEvent, value);
        remove => RemoveHandler(TabClosedEvent, value);
    }

    public event EventHandler<TabReorderedEventArgs>? TabReordered
    {
        add => AddHandler(TabReorderedEvent, value);
        remove => RemoveHandler(TabReorderedEvent, value);
    }

    public TabVariant Variant
    {
        get => GetValue(VariantProperty);
        set => SetValue(VariantProperty, value);
    }

    public bool ShowDivider
    {
        get => GetValue(ShowDividerProperty);
        set => SetValue(ShowDividerProperty, value);
    }

    public bool IsActive
    {
        get => GetValue(IsActiveProperty);
        set => SetValue(IsActiveProperty, value);
    }

    public bool CanReorderTabs
    {
        get => GetValue(CanReorderTabsProperty);
        set => SetValue(CanReorderTabsProperty, value);
    }

    public double MaxPinnedWidthRatio
    {
        get => GetValue(MaxPinnedWidthRatioProperty);
        set => SetValue(MaxPinnedWidthRatioProperty, value);
    }

    public object? LeftContent
    {
        get => GetValue(LeftContentProperty);
        set => SetValue(LeftContentProperty, value);
    }

    public object? RightContent
    {
        get => GetValue(RightContentProperty);
        set => SetValue(RightContentProperty, value);
    }

    internal bool IsDragging => _isDragging;

    internal void AttachPanel(AdvancedTabStripPanel panel)
    {
        if (_panel is not null)
            _panel.MetricsChanged -= SyncPinnedOverlayChrome;

        _panel = panel;
        _panel.MaxPinnedWidthRatio = MaxPinnedWidthRatio;
        _panel.MetricsChanged += SyncPinnedOverlayChrome;
        SyncPinnedOverlayChrome();
    }

    internal void DetachPanel(AdvancedTabStripPanel panel)
    {
        if (ReferenceEquals(_panel, panel))
        {
            if (_isDragging)
                FinishDrag(commit: false);
            _panel.MetricsChanged -= SyncPinnedOverlayChrome;
            _panel = null;
            SyncPinnedOverlayChrome();
        }
    }

    private void SyncPinnedOverlayChrome()
    {
        var panel = _panel;
        if (_pinnedDivider is not null)
        {
            var showDivider = panel is { PinnedViewportWidth: > 0.5 };
            _pinnedDivider.IsVisible = showDivider;
            if (showDivider)
                _pinnedDivider.Margin = new Thickness(Math.Floor(panel!.PinnedViewportWidth), 0, 0, 0);
        }

        if (_pinnedScrollThumb is not null)
        {
            var maxPin = panel is null ? 0.0 : panel.PinnedExtentWidth - panel.PinnedViewportWidth;
            var showThumb = panel is { PinnedViewportWidth: > 1.0 } && maxPin > 0.5;
            _pinnedScrollThumb.IsVisible = showThumb;
            if (showThumb)
            {
                var pinViewW = panel!.PinnedViewportWidth;
                var ratio = pinViewW / panel.PinnedExtentWidth;
                var thumbW = Math.Clamp(pinViewW * ratio, Math.Min(24.0, pinViewW), pinViewW);
                var thumbX = (panel.PinnedOffsetX / maxPin) * Math.Max(0, pinViewW - thumbW);
                _pinnedScrollThumb.Width = thumbW;
                _pinnedScrollThumb.Margin = new Thickness(thumbX, 1, 0, 0);
            }
        }
    }

    internal void SyncPinnedPseudoClasses(bool hasPinned, bool pinnedOverflow)
    {
        PseudoClasses.Set(":has-pinned", hasPinned);
        PseudoClasses.Set(":pinned-overflow", pinnedOverflow);
    }

    internal void NotifyItemPinnedChanged(AdvancedTabStripItem item)
    {
        if (_isMutatingItems)
            return;

        if (_isDragging)
            FinishDrag(commit: false);

        if (ItemsSource is null && Items.Contains(item))
        {
            var oldIndex = Items.IndexOf(item);
            if (oldIndex >= 0)
            {
                var targetIndex = ComputePinnedBoundaryTargetIndex(item);
                if (targetIndex != oldIndex)
                {
                    MoveUnboundItem(item, oldIndex, targetIndex);
                    RaiseEvent(new TabReorderedEventArgs(TabReorderedEvent, this, item.DataContext ?? item, oldIndex, targetIndex));
                }
            }
        }

        _panel?.InvalidateMeasure();
        if (ReferenceEquals(ContainerFromIndex(SelectedIndex), item))
            Dispatcher.UIThread.Post(() => _panel?.EnsureContainerVisible(item), DispatcherPriority.Loaded);
    }

    protected override Control CreateContainerForItemOverride(object? item, int index, object? recycleKey) =>
        new AdvancedTabStripItem();

    protected override bool NeedsContainerOverride(object? item, int index, out object? recycleKey) =>
        NeedsContainer<AdvancedTabStripItem>(item, out recycleKey);

    protected override void PrepareContainerForItemOverride(Control element, object? item, int index)
    {
        base.PrepareContainerForItemOverride(element, item, index);
        if (element is AdvancedTabStripItem tabItem)
        {
            tabItem.OwnerStrip = this;
            tabItem.Variant = Variant;
            tabItem.IsActive = IsActive;
        }
    }

    protected override void ClearContainerForItemOverride(Control element)
    {
        if (element is AdvancedTabStripItem tabItem && ReferenceEquals(tabItem.OwnerStrip, this))
        {
            tabItem.SetDragging(false);
            tabItem.OwnerStrip = null;
        }

        base.ClearContainerForItemOverride(element);
    }

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        base.OnApplyTemplate(e);
        _pinnedDivider = e.NameScope.Find<Border>("PART_PinnedDivider");
        _pinnedScrollThumb = e.NameScope.Find<Border>("PART_PinnedScrollThumb");
        SyncContainers();
        SyncPinnedOverlayChrome();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (_isDragging)
            FinishDrag(commit: false);
        else
            ResetPressState(releaseCapture: true);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (HandleStripKeyDown(e))
            return;

        base.OnKeyDown(e);
    }

    private bool HandleStripKeyDown(KeyEventArgs e)
    {
        if (e.Handled || ItemCount == 0 || e.Source is not Control source)
            return false;

        var container = source.FindAncestorOfType<AdvancedTabStripItem>(includeSelf: true);
        if (container is null || IndexFromContainer(container) < 0)
            return false;

        if ((e.KeyModifiers & KeyModifiers.Alt) != 0 && CanReorderTabs && e.Key is Key.Left or Key.Right)
        {
            TryKeyboardReorder(container, direction: e.Key == Key.Left ? -1 : 1);
            e.Handled = true;
            return true;
        }

        if (e.KeyModifiers != KeyModifiers.None)
            return false;

        if (e.Key == Key.Delete)
        {
            container.RequestClose();
            e.Handled = true;
            return true;
        }

        var visualList = _panel?.GetVisualOrderedChildren();
        if (visualList is { Count: > 0 })
        {
            var visualIdx = -1;
            for (var i = 0; i < visualList.Count; i++)
            {
                if (ReferenceEquals(visualList[i], container))
                {
                    visualIdx = i;
                    break;
                }
            }

            if (visualIdx >= 0)
            {
                var count = visualList.Count;
                int? nextVisualIdx = e.Key switch
                {
                    Key.Left => (visualIdx - 1 + count) % count,
                    Key.Right => (visualIdx + 1) % count,
                    Key.Home => 0,
                    Key.End => count - 1,
                    _ => null
                };

                if (nextVisualIdx is { } targetVisual)
                {
                    var targetContainer = visualList[targetVisual];
                    var nextIndex = IndexFromContainer(targetContainer);
                    if (nextIndex >= 0)
                    {
                        SelectedIndex = nextIndex;
                        targetContainer.Focus();
                        _panel?.EnsureContainerVisible(targetContainer);
                        e.Handled = true;
                        return true;
                    }
                }
            }
        }

        return ClosableTabBehavior.HandleKeyDown<AdvancedTabStripItem>(this, e, static item => item.RequestClose());
    }

    private void TryKeyboardReorder(AdvancedTabStripItem container, int direction)
    {
        if (_panel is null)
            return;

        var partition = _panel.GetPartitionChildren(container.IsPinned);
        var slot = -1;
        for (var i = 0; i < partition.Count; i++)
        {
            if (ReferenceEquals(partition[i], container))
            {
                slot = i;
                break;
            }
        }

        var targetSlot = slot + direction;
        if (slot < 0 || targetSlot < 0 || targetSlot >= partition.Count)
            return;

        var oldGlobal = IndexFromContainer(container);
        var newGlobal = IndexFromContainer(partition[targetSlot]);
        if (oldGlobal < 0 || newGlobal < 0 || oldGlobal == newGlobal)
            return;

        CommitReorder(container, oldGlobal, newGlobal);
        container.Focus();
        _panel.EnsureContainerVisible(container);
    }

    private void OnStripPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!CanReorderTabs || _isDragging || ItemCount <= 1 || _panel is null)
            return;

        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || e.Source is not Control source)
            return;

        if (source.FindAncestorOfType<Button>(includeSelf: true) is not null)
            return;

        var item = source.FindAncestorOfType<AdvancedTabStripItem>(includeSelf: true);
        if (item is null || IndexFromContainer(item) < 0)
            return;

        if (_panel.GetPartitionChildren(item.IsPinned).Count <= 1)
            return;

        _pressPointer = e.Pointer;
        _pressItem = item;
        _pressPointInStrip = e.GetPosition(this);
        e.Pointer.Capture(this);
    }

    private void OnStripPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_pressPointer is null || _pressItem is null || _panel is null || !ReferenceEquals(e.Pointer, _pressPointer))
            return;

        if (!CanReorderTabs)
        {
            FinishDrag(commit: false);
            return;
        }

        var stripPos = e.GetPosition(this);
        var currentPanelX = e.GetPosition(_panel).X;
        if (!_isDragging)
        {
            var dx = stripPos.X - _pressPointInStrip.X;
            if (Math.Abs(dx) < DragThreshold)
                return;

            var pressPanelX = _pressPointInStrip.X - (_panel.TranslatePoint(default, this)?.X ?? 0);
            var thresholdPanelX = pressPanelX + (Math.Sign(dx) * DragThreshold);
            if (!_panel.BeginDrag(_pressItem, thresholdPanelX))
            {
                ResetPressState(releaseCapture: true);
                return;
            }

            _isDragging = true;
            PseudoClasses.Set(":dragging", true);
            _pressItem.SetDragging(true);
            _topLevel = TopLevel.GetTopLevel(this);
            _topLevel?.AddHandler(KeyDownEvent, OnTopLevelKeyDown, RoutingStrategies.Tunnel);
            StartDragFrameTimer();
        }

        _panel.UpdateDrag(currentPanelX);
        e.Handled = true;
    }

    private void OnStripPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_pressPointer is null || !ReferenceEquals(e.Pointer, _pressPointer))
            return;

        if (_isDragging)
        {
            FinishDrag(commit: true);
            e.Handled = true;
        }
        else
        {
            ResetPressState(releaseCapture: true);
        }
    }

    private void OnStripPointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        if (_isDragging)
            FinishDrag(commit: false);
        else
            ResetPressState(releaseCapture: false);
    }

    private void OnTopLevelKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && _isDragging)
        {
            FinishDrag(commit: false);
            e.Handled = true;
        }
    }

    private void StartDragFrameTimer()
    {
        _lastFrameTicks = Stopwatch.GetTimestamp();
        _dragFrameTimer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(16), DispatcherPriority.Render, OnDragFrameTick);
        _dragFrameTimer.Start();
    }

    private void StopDragFrameTimer() => _dragFrameTimer?.Stop();

    private void OnDragFrameTick(object? sender, EventArgs e)
    {
        if (!_isDragging || _panel is null)
        {
            StopDragFrameTimer();
            return;
        }

        var now = Stopwatch.GetTimestamp();
        var dt = Stopwatch.GetElapsedTime(_lastFrameTicks, now).TotalSeconds;
        _lastFrameTicks = now;
        _panel.StepDragFrame(dt);
    }

    private void FinishDrag(bool commit)
    {
        StopDragFrameTimer();
        var draggedItem = _pressItem;
        var panel = _panel;

        PseudoClasses.Set(":dragging", false);
        draggedItem?.SetDragging(false);

        if (_topLevel is not null)
        {
            _topLevel.RemoveHandler(KeyDownEvent, OnTopLevelKeyDown);
            _topLevel = null;
        }

        _isDragging = false;
        ResetPressState(releaseCapture: true);

        if (panel is null || draggedItem is null)
            return;

        var (reordered, oldGlobal, newGlobal) = panel.EndDrag(commit, this);
        if (commit && reordered)
        {
            CommitReorder(draggedItem, oldGlobal, newGlobal);
            panel.EnsureContainerVisible(draggedItem);
        }
    }

    private void CommitReorder(AdvancedTabStripItem container, int oldIndex, int newIndex)
    {
        var dataItem = ItemFromContainer(container) ?? container.DataContext ?? container;
        if (ItemsSource is null &&
            oldIndex >= 0 && oldIndex < Items.Count &&
            newIndex >= 0 && newIndex < Items.Count &&
            ReferenceEquals(Items[oldIndex], container))
        {
            MoveUnboundItem(container, oldIndex, newIndex);
        }

        RaiseEvent(new TabReorderedEventArgs(TabReorderedEvent, this, dataItem, oldIndex, newIndex));
    }

    private void MoveUnboundItem(AdvancedTabStripItem item, int oldIndex, int newIndex)
    {
        var wasSelected = ReferenceEquals(SelectedItem, item);
        _isMutatingItems = true;
        try
        {
            Items.RemoveAt(oldIndex);
            Items.Insert(newIndex, item);
            if (wasSelected)
                SelectedItem = item;
        }
        finally
        {
            _isMutatingItems = false;
        }
    }

    private int ComputePinnedBoundaryTargetIndex(AdvancedTabStripItem changedItem)
    {
        var pinnedBefore = 0;
        for (var i = 0; i < Items.Count; i++)
        {
            if (ReferenceEquals(Items[i], changedItem))
                continue;
            if (Items[i] is AdvancedTabStripItem { IsPinned: true })
                pinnedBefore++;
        }

        return pinnedBefore;
    }

    private void ResetPressState(bool releaseCapture)
    {
        var pointer = _pressPointer;
        _pressPointer = null;
        _pressItem = null;

        if (releaseCapture && pointer is not null && ReferenceEquals(pointer.Captured, this))
            pointer.Capture(null);
    }

    private void OnItemClosing(object? sender, TabClosingEventArgs e)
    {
        var closingItem = e.Source is AdvancedTabStripItem item ? item.DataContext ?? item : e.Item;
        var args = new TabClosingEventArgs(TabClosingEvent, this, closingItem);
        RaiseEvent(args);
        if (args.Cancel)
            e.Cancel = true;
    }

    private void OnItemClosed(object? sender, RoutedEventArgs e)
    {
        object? closedItem = e.Source;
        if (e.Source is AdvancedTabStripItem item)
        {
            closedItem = item.DataContext ?? item;
            if (ItemsSource is null && Items.Contains(item))
                Items.Remove(item);
        }

        RaiseEvent(new TabClosedEventArgs(TabClosedEvent, this, closedItem));
    }

    private void SyncContainers()
    {
        PseudoClasses.Set(":editor", Variant == TabVariant.Editor);
        foreach (var container in GetRealizedContainers())
        {
            if (container is AdvancedTabStripItem tabItem)
            {
                tabItem.OwnerStrip = this;
                tabItem.Variant = Variant;
                tabItem.IsActive = IsActive;
            }
        }
    }
}
