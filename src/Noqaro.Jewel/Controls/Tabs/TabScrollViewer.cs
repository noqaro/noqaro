using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Metadata;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Noqaro.Jewel.Controls;

[TemplatePart("PART_ContentPresenter", typeof(ScrollContentPresenter))]
[TemplatePart("PART_HorizontalScrollBar", typeof(ScrollBar))]
public class TabScrollViewer : ScrollViewer
{
    private const double WheelScrollStep = 36;
    private const double EdgeFadePixels = 16;
    private const double ScrollEpsilon = 0.5;

    private ScrollContentPresenter? _contentPresenter;
    private ScrollBar? _horizontalScrollBar;
    private SelectingItemsControl? _ownerSelector;
    private AdvancedTabStripPanel? _advancedPanel;
    private bool _hasLeftFade;
    private bool _hasRightFade;
    private double _lastFadeWidth;
    private double _lastUnpinnedLeft = -1;

    public TabScrollViewer()
    {
        HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
        VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
        AllowAutoHide = false;
    }

    protected override Type StyleKeyOverride => typeof(TabScrollViewer);

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        base.OnApplyTemplate(e);
        _contentPresenter = e.NameScope.Find<ScrollContentPresenter>("PART_ContentPresenter");
        _horizontalScrollBar = e.NameScope.Find<ScrollBar>("PART_HorizontalScrollBar");
        _lastFadeWidth = 0;
        _lastUnpinnedLeft = -1;
        SyncAdvancedPanelSubscription();
        UpdateEdgeFade();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        AttachOwnerSelector();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        DetachAdvancedPanel();
        DetachOwnerSelector();
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnScrollChanged(ScrollChangedEventArgs e)
    {
        base.OnScrollChanged(e);
        SyncAdvancedPanelSubscription();
        UpdateEdgeFade();
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        SyncAdvancedPanelSubscription();

        var delta = Math.Abs(e.Delta.X) > Math.Abs(e.Delta.Y) ? e.Delta.X : -e.Delta.Y;
        if (_advancedPanel is { PinnedViewportWidth: > ScrollEpsilon } advPanel)
        {
            var pos = e.GetPosition(advPanel);
            if (pos.X < advPanel.UnpinnedViewportLeft)
            {
                var maxPinOffset = Math.Max(0, advPanel.PinnedExtentWidth - advPanel.PinnedViewportWidth);
                if (maxPinOffset > ScrollEpsilon && Math.Abs(delta) > 0.001)
                {
                    advPanel.PinnedOffsetX = Math.Clamp(advPanel.PinnedOffsetX + (delta * WheelScrollStep), 0, maxPinOffset);
                }

                e.Handled = true;
                return;
            }
        }

        var maxOffset = Math.Max(0, Extent.Width - Viewport.Width);
        if (maxOffset <= ScrollEpsilon)
        {
            base.OnPointerWheelChanged(e);
            return;
        }

        if (Math.Abs(delta) > 0.001)
        {
            var nextX = Math.Clamp(Offset.X + (delta * WheelScrollStep), 0, maxOffset);
            if (Math.Abs(nextX - Offset.X) > 0.01)
            {
                Offset = new Vector(nextX, Offset.Y);
            }

            e.Handled = true;
            return;
        }

        base.OnPointerWheelChanged(e);
    }

    private void AttachOwnerSelector()
    {
        DetachOwnerSelector();
        _ownerSelector = this.FindAncestorOfType<SelectingItemsControl>();
        if (_ownerSelector is not null)
        {
            _ownerSelector.SelectionChanged += OnOwnerSelectionChanged;
            ScheduleEnsureSelectedVisible();
        }
    }

    private void DetachOwnerSelector()
    {
        if (_ownerSelector is not null)
        {
            _ownerSelector.SelectionChanged -= OnOwnerSelectionChanged;
            _ownerSelector = null;
        }
    }

    private void SyncAdvancedPanelSubscription()
    {
        var resolved = (_contentPresenter?.Child as ItemsPresenter)?.Panel as AdvancedTabStripPanel
                       ?? _contentPresenter?.Child as AdvancedTabStripPanel;
        if (ReferenceEquals(resolved, _advancedPanel))
            return;

        DetachAdvancedPanel();
        _advancedPanel = resolved;
        if (_advancedPanel is not null)
            _advancedPanel.MetricsChanged += OnAdvancedPanelMetricsChanged;
    }

    private void DetachAdvancedPanel()
    {
        if (_advancedPanel is not null)
        {
            _advancedPanel.MetricsChanged -= OnAdvancedPanelMetricsChanged;
            _advancedPanel = null;
        }
    }

    private void OnAdvancedPanelMetricsChanged() => UpdateEdgeFade();

    private void OnOwnerSelectionChanged(object? sender, SelectionChangedEventArgs e) =>
        ScheduleEnsureSelectedVisible();

    private void ScheduleEnsureSelectedVisible() =>
        Dispatcher.UIThread.Post(EnsureSelectedTabVisible, DispatcherPriority.Loaded);

    private void EnsureSelectedTabVisible()
    {
        if (_ownerSelector is null || _contentPresenter is null)
            return;

        if (_ownerSelector is AdvancedTabStrip { IsDragging: true })
            return;

        var selectedIndex = _ownerSelector.SelectedIndex;
        if (selectedIndex < 0)
            return;

        if (_ownerSelector.ContainerFromIndex(selectedIndex) is not Control container)
            return;

        SyncAdvancedPanelSubscription();
        if (_advancedPanel is not null)
        {
            _advancedPanel.EnsureContainerVisible(container, EdgeFadePixels);
            return;
        }

        var maxOffset = Math.Max(0, Extent.Width - Viewport.Width);
        if (maxOffset <= ScrollEpsilon)
            return;

        var origin = container.TranslatePoint(default, _contentPresenter);
        if (origin is null)
            return;

        var itemLeft = origin.Value.X + Offset.X;
        var itemRight = itemLeft + container.Bounds.Width;
        var viewLeft = Offset.X;
        var viewRight = viewLeft + Viewport.Width;

        if (itemLeft < viewLeft + EdgeFadePixels)
        {
            Offset = new Vector(Math.Clamp(itemLeft - EdgeFadePixels, 0, maxOffset), Offset.Y);
        }
        else if (itemRight > viewRight - EdgeFadePixels)
        {
            Offset = new Vector(Math.Clamp(itemRight - Viewport.Width + EdgeFadePixels, 0, maxOffset), Offset.Y);
        }
    }

    private void UpdateEdgeFade()
    {
        if (_contentPresenter is null)
            return;

        var unpinnedLeft = _advancedPanel?.UnpinnedViewportLeft ?? 0.0;
        if (_horizontalScrollBar is not null && Math.Abs(unpinnedLeft - _lastUnpinnedLeft) > 0.5)
        {
            _horizontalScrollBar.Margin = new Thickness(unpinnedLeft, 0, 0, 0);
        }

        var viewportWidth = Viewport.Width;
        var maxOffset = Extent.Width - viewportWidth;
        var hasStickyPinnedZone = unpinnedLeft > ScrollEpsilon;

        // When a sticky pinned container sits on the left, unpinned tabs clip sharply against its 1px divider;
        // suppress left alpha-fade so pinned tabs are never faded out.
        var canScrollLeft = !hasStickyPinnedZone && maxOffset > ScrollEpsilon && Offset.X > ScrollEpsilon;
        var canScrollRight = maxOffset > ScrollEpsilon && Offset.X < maxOffset - ScrollEpsilon;

        if (canScrollLeft == _hasLeftFade &&
            canScrollRight == _hasRightFade &&
            Math.Abs(viewportWidth - _lastFadeWidth) < 1.0 &&
            Math.Abs(unpinnedLeft - _lastUnpinnedLeft) < 0.5)
        {
            return;
        }

        _hasLeftFade = canScrollLeft;
        _hasRightFade = canScrollRight;
        _lastFadeWidth = viewportWidth;
        _lastUnpinnedLeft = unpinnedLeft;

        if ((!canScrollLeft && !canScrollRight) || viewportWidth <= 1)
        {
            _contentPresenter.OpacityMask = null;
            return;
        }

        var fade = Math.Clamp(EdgeFadePixels / viewportWidth, 0.02, 0.25);
        var stops = new GradientStops();
        if (canScrollLeft)
        {
            stops.Add(new GradientStop(Colors.Transparent, 0));
            stops.Add(new GradientStop(Colors.Black, fade));
        }
        else
        {
            stops.Add(new GradientStop(Colors.Black, 0));
        }

        if (canScrollRight)
        {
            stops.Add(new GradientStop(Colors.Black, 1 - fade));
            stops.Add(new GradientStop(Colors.Transparent, 1));
        }
        else
        {
            stops.Add(new GradientStop(Colors.Black, 1));
        }

        _contentPresenter.OpacityMask = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0.5, RelativeUnit.Relative),
            EndPoint = new RelativePoint(1, 0.5, RelativeUnit.Relative),
            GradientStops = stops
        };
    }
}
