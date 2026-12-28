using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;

namespace Noqaro.Workbench.Shell.Docking;

internal sealed class JewelDockLayout : Panel
{
    private const double DividerThickness = 1;
    private const double SplitterHitThickness = 6;
    internal const double KeyboardStep = 10;

    private static readonly DockLocation[] AllLocations =
    [
        DockLocation.Left,
        DockLocation.Right,
        DockLocation.Bottom
    ];

    private readonly Dictionary<JewelDockPane, JewelDockStripeButton> _parts = [];
    private readonly JewelDockSplitter[] _splitters = new JewelDockSplitter[3];
    private JewelDockStripe? _leftStripe;
    private JewelDockStripe? _rightStripe;
    private JewelDockStripe? _bottomStripe;
    private JewelDock? _owner;
    private LayoutSnapshot _last;
    private JewelDockPane? _dragPane;
    private double _dragStart;
    private double _dragSize;
    private bool _dragMoved;

    internal ContentPresenter? ContentHost { get; private set; }

    public void Attach(JewelDock owner)
    {
        _owner = owner;
        ContentHost = Children.OfType<ContentPresenter>().FirstOrDefault();

        _leftStripe = new JewelDockStripe(JewelDockStripeSide.Left, owner.NotifyLocationReordered);
        _rightStripe = new JewelDockStripe(JewelDockStripeSide.Right, owner.NotifyLocationReordered);
        _bottomStripe = new JewelDockStripe(JewelDockStripeSide.Bottom, owner.NotifyLocationReordered);
        Children.Add(_leftStripe);
        Children.Add(_rightStripe);
        Children.Add(_bottomStripe);

        foreach (var loc in AllLocations)
            Children.Add(_splitters[(int)loc] = new JewelDockSplitter(this, loc));

        foreach (var pane in owner.Panes)
            AddPane(pane);

        Refresh();
    }

    public void Detach()
    {
        foreach (var splitter in _splitters)
            splitter.CancelDrag();

        ResetPanes();

        if (_leftStripe is not null)
        {
            Children.Remove(_leftStripe);
            _leftStripe = null;
        }

        if (_rightStripe is not null)
        {
            Children.Remove(_rightStripe);
            _rightStripe = null;
        }

        if (_bottomStripe is not null)
        {
            Children.Remove(_bottomStripe);
            _bottomStripe = null;
        }

        foreach (var loc in AllLocations)
        {
            var idx = (int)loc;
            if (_splitters[idx] is { } splitter)
            {
                Children.Remove(splitter);
                _splitters[idx] = null!;
            }
        }

        _owner = null;
    }

    public void AddPane(JewelDockPane pane)
    {
        if (_parts.ContainsKey(pane) || _leftStripe is null || _owner is null)
            return;

        if (pane.Parent is Panel previousParent && !ReferenceEquals(previousParent, this))
            previousParent.Children.Remove(pane);

        var button = new JewelDockStripeButton(pane);
        button.Update(_owner.ShowStripeLabels, isHorizontal: _owner.ShowStripeLabels && pane.Location == DockLocation.Bottom);

        if (!Children.Contains(pane))
            Children.Insert(Children.IndexOf(_leftStripe), pane);
        _parts[pane] = button;
    }

    public void RemovePane(JewelDockPane pane)
    {
        if (!_parts.Remove(pane, out var button))
            return;

        if (ReferenceEquals(_dragPane, pane))
            _splitters[(int)pane.Location].CancelDrag();

        Children.Remove(pane);
        (button.Parent as Panel)?.Children.Remove(button);
    }

    public void ResetPanes()
    {
        foreach (var pane in _parts.Keys.ToArray())
            RemovePane(pane);
    }

    public void UpdateButton(JewelDockPane pane)
    {
        if (_owner is not null && _parts.TryGetValue(pane, out var button))
            button.Update(_owner.ShowStripeLabels, isHorizontal: _owner.ShowStripeLabels && pane.Location == DockLocation.Bottom);
    }

    public void BringButtonIntoView(JewelDockPane pane)
    {
        if (_parts.TryGetValue(pane, out var button) && button.IsEffectivelyVisible)
            button.BringIntoView();
    }

    public JewelDockStripeButton? GetVisibleButton(JewelDockPane pane) =>
        _parts.TryGetValue(pane, out var button) && button.IsEffectivelyVisible ? button : null;

    public void Refresh()
    {
        if (_owner is null || _leftStripe is null || _rightStripe is null || _bottomStripe is null)
            return;

        var leftButtons = new List<JewelDockStripeButton>();
        var bottomButtons = new List<JewelDockStripeButton>();
        var rightContextualButtons = new List<JewelDockStripeButton>();
        var rightButtons = new List<JewelDockStripeButton>();

        var activeLeft = _owner.GetActivePane(DockLocation.Left);
        var activeRight = _owner.GetActivePane(DockLocation.Right);
        var activeBottom = _owner.GetActivePane(DockLocation.Bottom);
        var showLabels = _owner.ShowStripeLabels;

        foreach (var pane in _owner.Panes)
        {
            if (!_parts.TryGetValue(pane, out var button))
                continue;

            var isActive = ReferenceEquals(pane, activeLeft) ||
                           ReferenceEquals(pane, activeRight) ||
                           ReferenceEquals(pane, activeBottom);
            pane.IsVisible = isActive;

            if (!pane.IsAvailable)
                continue;

            button.Update(showLabels, isHorizontal: showLabels && pane.Location == DockLocation.Bottom);
            switch (pane.Location)
            {
                case DockLocation.Left:
                    leftButtons.Add(button);
                    break;
                case DockLocation.Bottom:
                    bottomButtons.Add(button);
                    break;
                case DockLocation.Right:
                    if (pane.IsContextual)
                        rightContextualButtons.Add(button);
                    else
                        rightButtons.Add(button);
                    break;
            }
        }

        if (showLabels)
        {
            _leftStripe.SyncButtons(leftButtons, []);
            _bottomStripe.SyncButtons(bottomButtons, []);
        }
        else
        {
            _bottomStripe.SyncButtons([], []);
            _leftStripe.SyncButtons(leftButtons, bottomButtons);
        }

        _rightStripe.SyncButtons(rightContextualButtons, rightButtons);
        _rightStripe.SetPaneOpen(activeRight is not null);

        _splitters[(int)DockLocation.Left].IsVisible = activeLeft is not null;
        _splitters[(int)DockLocation.Right].IsVisible = activeRight is not null;
        _splitters[(int)DockLocation.Bottom].IsVisible = activeBottom is not null;

        InvalidateMeasure();
    }

    public bool BeginDrag(DockLocation location)
    {
        if (_owner?.GetActivePane(location) is not { } pane)
            return false;

        _dragPane = pane;
        _dragStart = _dragSize = ActualSize(location);
        _dragMoved = false;
        return true;
    }

    public void DragTo(DockLocation location, Vector delta)
    {
        if (_dragPane is null)
            return;

        var offset = location switch
        {
            DockLocation.Left => delta.X,
            DockLocation.Right => -delta.X,
            _ => -delta.Y
        };
        _dragSize = Clamp(location, _dragPane, _dragStart + offset);
        _dragMoved = true;
        InvalidateMeasure();
    }

    public void EndDrag(bool commit)
    {
        if (_dragPane is not { } pane)
            return;

        var size = _dragSize;
        var moved = _dragMoved;
        _dragPane = null;

        if (commit && moved)
            pane.SetCurrentValue(JewelDockPane.SizeProperty, size);

        InvalidateMeasure();
    }

    public void ResizeBy(DockLocation location, double delta)
    {
        if (_owner?.GetActivePane(location) is { } pane)
            pane.SetCurrentValue(JewelDockPane.SizeProperty, Clamp(location, pane, ActualSize(location) + delta));
    }

    private double ActualSize(DockLocation location) => location switch
    {
        DockLocation.Left => _last.Left,
        DockLocation.Right => _last.Right,
        _ => _last.Bottom
    };

    private double Clamp(DockLocation location, JewelDockPane pane, double value)
    {
        var a = _last;
        var max = location switch
        {
            DockLocation.Left => a.InnerWidth - a.Right - a.DividerLeft - a.DividerRight - a.ContentMinWidth,
            DockLocation.Right => a.InnerWidth - a.Left - a.DividerLeft - a.DividerRight - a.ContentMinWidth,
            _ => a.InnerHeight - a.DividerBottom - a.ContentMinHeight
        };
        var result = Math.Round(value);
        if (double.IsFinite(max))
            result = Math.Min(result, Math.Floor(max));

        return Math.Max(result, pane.ValidMinSize);
    }

    private readonly record struct LayoutSnapshot(
        double StripeLeft,
        double StripeRight,
        double StripeBottom,
        double Left,
        double Right,
        double Bottom,
        double DividerLeft,
        double DividerRight,
        double DividerBottom,
        double InnerWidth,
        double InnerHeight,
        double UpperHeight,
        double ContentMinWidth,
        double ContentMinHeight);

    private double PaneSize(JewelDockPane pane) => ReferenceEquals(pane, _dragPane) ? _dragSize : pane.PreferredSize;

    private LayoutSnapshot Compute(Size size)
    {
        var owner = _owner!;
        var stripeLeft = _leftStripe is { IsVisible: true } ? _leftStripe.DesiredSize.Width : 0;
        var stripeRight = _rightStripe is { IsVisible: true } ? _rightStripe.DesiredSize.Width : 0;
        var stripeBottom = _bottomStripe is { IsVisible: true } ? _bottomStripe.DesiredSize.Height : 0;

        var leftPane = owner.GetActivePane(DockLocation.Left);
        var rightPane = owner.GetActivePane(DockLocation.Right);
        var bottomPane = owner.GetActivePane(DockLocation.Bottom);

        var left = leftPane is null ? 0 : PaneSize(leftPane);
        var right = rightPane is null ? 0 : PaneSize(rightPane);
        var bottom = bottomPane is null ? 0 : PaneSize(bottomPane);
        var dividerLeft = leftPane is null ? 0 : DividerThickness;
        var dividerRight = rightPane is null ? 0 : DividerThickness;
        var dividerBottom = bottomPane is null ? 0 : DividerThickness;

        var (minWidth, minHeight) = ContentMinSize();
        var innerWidth = Math.Max(0, size.Width - stripeLeft - stripeRight);
        var innerHeight = Math.Max(0, size.Height - stripeBottom);

        if (double.IsFinite(innerWidth))
        {
            var excess = left + right - (innerWidth - dividerLeft - dividerRight - minWidth);
            if (excess > 0)
            {
                var reducibleLeft = leftPane is null ? 0 : Math.Max(0, left - leftPane.ValidMinSize);
                var reducibleRight = rightPane is null ? 0 : Math.Max(0, right - rightPane.ValidMinSize);
                var total = reducibleLeft + reducibleRight;
                if (total > 0)
                {
                    var cut = Math.Min(excess, total);
                    left = Math.Round(left - cut * reducibleLeft / total);
                    right = Math.Round(right - cut * reducibleRight / total);
                }
            }
        }

        if (double.IsFinite(innerHeight) && bottomPane is not null)
        {
            var available = innerHeight - dividerBottom - minHeight;
            if (bottom > available)
                bottom = Math.Max(bottomPane.ValidMinSize, Math.Floor(available));
        }

        var upperHeight = double.IsFinite(innerHeight)
            ? Math.Max(0, innerHeight - bottom - dividerBottom)
            : double.PositiveInfinity;

        return new LayoutSnapshot(
            stripeLeft, stripeRight, stripeBottom, left, right, bottom,
            dividerLeft, dividerRight, dividerBottom,
            innerWidth, innerHeight, upperHeight,
            minWidth, minHeight);
    }

    private (double Width, double Height) ContentMinSize()
    {
        double width = 0, height = 0;
        if (ContentHost is { } host)
        {
            width = host.MinWidth;
            height = host.MinHeight;
            if (host.Child is { } child)
            {
                width = Math.Max(width, child.MinWidth);
                height = Math.Max(height, child.MinHeight);
            }
        }

        return (double.IsFinite(width) ? width : 0, double.IsFinite(height) ? height : 0);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (_owner is null || _leftStripe is null || _rightStripe is null || _bottomStripe is null)
            return base.MeasureOverride(availableSize);

        _leftStripe.Measure(availableSize);
        _rightStripe.Measure(availableSize);
        _bottomStripe.Measure(availableSize);

        var a = Compute(availableSize);
        var contentWidth = double.IsFinite(a.InnerWidth)
            ? Math.Max(0, a.InnerWidth - a.Left - a.Right - a.DividerLeft - a.DividerRight)
            : double.PositiveInfinity;

        var bottomWidth = double.IsFinite(a.InnerWidth)
            ? Math.Max(0, a.InnerWidth - a.Right - a.DividerRight)
            : double.PositiveInfinity;

        if (_owner.GetActivePane(DockLocation.Left) is { } lp && _parts.ContainsKey(lp))
            lp.Measure(new Size(a.Left, a.UpperHeight));
        if (_owner.GetActivePane(DockLocation.Right) is { } rp && _parts.ContainsKey(rp))
            rp.Measure(new Size(a.Right, availableSize.Height));
        if (_owner.GetActivePane(DockLocation.Bottom) is { } bp && _parts.ContainsKey(bp))
            bp.Measure(new Size(bottomWidth, a.Bottom));

        ContentHost?.Measure(new Size(contentWidth, a.UpperHeight));

        _splitters[(int)DockLocation.Left].Measure(new Size(SplitterHitThickness, a.UpperHeight));
        _splitters[(int)DockLocation.Right].Measure(new Size(SplitterHitThickness, availableSize.Height));
        _splitters[(int)DockLocation.Bottom].Measure(new Size(bottomWidth, SplitterHitThickness));

        var desiredWidth = a.StripeLeft + a.StripeRight + a.Left + a.Right + a.DividerLeft + a.DividerRight +
                           (ContentHost?.DesiredSize.Width ?? 0);
        var desiredHeight = Math.Max(
            Math.Max(_leftStripe.DesiredSize.Height, _rightStripe.DesiredSize.Height),
            (ContentHost?.DesiredSize.Height ?? 0) + a.DividerBottom + a.Bottom + a.StripeBottom);

        return new Size(
            double.IsFinite(availableSize.Width) ? availableSize.Width : desiredWidth,
            double.IsFinite(availableSize.Height) ? availableSize.Height : desiredHeight);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (_owner is null || _leftStripe is null || _rightStripe is null || _bottomStripe is null)
            return base.ArrangeOverride(finalSize);

        var a = Compute(finalSize);
        _last = a;

        var bottomWidth = Math.Max(0, a.InnerWidth - a.Right - a.DividerRight);

        if (_leftStripe.IsVisible)
            _leftStripe.Arrange(new Rect(0, 0, a.StripeLeft, finalSize.Height));
        if (_rightStripe.IsVisible)
        {
            var rightStripeX = finalSize.Width - a.Right - a.StripeRight;
            _rightStripe.Arrange(new Rect(rightStripeX, 0, a.StripeRight, finalSize.Height));
        }
        if (_bottomStripe.IsVisible)
            _bottomStripe.Arrange(new Rect(a.StripeLeft, finalSize.Height - a.StripeBottom, bottomWidth, a.StripeBottom));

        var x = a.StripeLeft;
        var contentX = x + a.Left + a.DividerLeft;
        var contentWidth = Math.Max(0, a.InnerWidth - a.Left - a.Right - a.DividerLeft - a.DividerRight);

        if (_owner.GetActivePane(DockLocation.Left) is { } lp && _parts.ContainsKey(lp))
        {
            lp.Arrange(new Rect(x, 0, a.Left, a.UpperHeight));
            _splitters[(int)DockLocation.Left].Arrange(new Rect(x + a.Left, 0, SplitterHitThickness, a.UpperHeight));
        }

        ContentHost?.Arrange(new Rect(contentX, 0, contentWidth, a.UpperHeight));

        if (_owner.GetActivePane(DockLocation.Right) is { } rp && _parts.ContainsKey(rp))
        {
            var rightPaneX = finalSize.Width - a.Right;
            var rightSplitterX = rightPaneX - a.StripeRight - DividerThickness;
            rp.Arrange(new Rect(rightPaneX, 0, a.Right, finalSize.Height));
            _splitters[(int)DockLocation.Right].Arrange(new Rect(rightSplitterX, 0, SplitterHitThickness, finalSize.Height));
        }

        if (_owner.GetActivePane(DockLocation.Bottom) is { } bp && _parts.ContainsKey(bp))
        {
            var bottomY = a.UpperHeight + a.DividerBottom;
            bp.Arrange(new Rect(x, bottomY, bottomWidth, a.Bottom));
            _splitters[(int)DockLocation.Bottom].Arrange(new Rect(x, a.UpperHeight, bottomWidth, SplitterHitThickness));
        }

        return finalSize;
    }
}
