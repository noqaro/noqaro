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
public class TabScrollViewer : ScrollViewer
{
    private const double WheelScrollStep = 36;
    private const double EdgeFadePixels = 16;
    private const double ScrollEpsilon = 0.5;

    private ScrollContentPresenter? _contentPresenter;
    private SelectingItemsControl? _ownerSelector;
    private bool _hasLeftFade;
    private bool _hasRightFade;
    private double _lastFadeWidth;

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
        _lastFadeWidth = 0;
        UpdateEdgeFade();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        AttachOwnerSelector();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        DetachOwnerSelector();
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnScrollChanged(ScrollChangedEventArgs e)
    {
        base.OnScrollChanged(e);
        UpdateEdgeFade();
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        var maxOffset = Math.Max(0, Extent.Width - Viewport.Width);
        if (maxOffset <= ScrollEpsilon)
        {
            base.OnPointerWheelChanged(e);
            return;
        }

        var delta = Math.Abs(e.Delta.X) > Math.Abs(e.Delta.Y) ? e.Delta.X : -e.Delta.Y;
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

    private void OnOwnerSelectionChanged(object? sender, SelectionChangedEventArgs e) =>
        ScheduleEnsureSelectedVisible();

    private void ScheduleEnsureSelectedVisible() =>
        Dispatcher.UIThread.Post(EnsureSelectedTabVisible, DispatcherPriority.Loaded);

    private void EnsureSelectedTabVisible()
    {
        if (_ownerSelector is null || _contentPresenter is null)
            return;

        var maxOffset = Math.Max(0, Extent.Width - Viewport.Width);
        if (maxOffset <= ScrollEpsilon)
            return;

        var selectedIndex = _ownerSelector.SelectedIndex;
        if (selectedIndex < 0)
            return;

        if (_ownerSelector.ContainerFromIndex(selectedIndex) is not Control container)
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

        var viewportWidth = Viewport.Width;
        var maxOffset = Extent.Width - viewportWidth;
        var canScrollLeft = maxOffset > ScrollEpsilon && Offset.X > ScrollEpsilon;
        var canScrollRight = maxOffset > ScrollEpsilon && Offset.X < maxOffset - ScrollEpsilon;

        if (canScrollLeft == _hasLeftFade &&
            canScrollRight == _hasRightFade &&
            Math.Abs(viewportWidth - _lastFadeWidth) < 1.0)
        {
            return;
        }

        _hasLeftFade = canScrollLeft;
        _hasRightFade = canScrollRight;
        _lastFadeWidth = viewportWidth;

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
