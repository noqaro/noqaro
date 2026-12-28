using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Metadata;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using Noqaro.Jewel.Controls;
using Noqaro.Jewel.Icons;

namespace Noqaro.Workbench.Shell.Docking;

internal enum JewelDockStripeSide
{
    Left,
    Right,
    Bottom
}

[PseudoClasses(":left", ":right", ":bottom", ":pane-open")]
internal sealed class JewelDockStripe : Border
{
    private readonly JewelDockStripeGroup _primaryGroup;
    private readonly JewelDockStripeGroup? _secondaryGroup;
    private readonly DualVerticalStripePanel? _dualPanel;

    public JewelDockStripe(
        JewelDockStripeSide side,
        Action<DockLocation, IReadOnlyList<JewelDockPane>> onReordered)
    {
        Side = side;
        var orientation = side == JewelDockStripeSide.Bottom ? Orientation.Horizontal : Orientation.Vertical;
        var primaryLocation = side switch
        {
            JewelDockStripeSide.Left => DockLocation.Left,
            JewelDockStripeSide.Right => DockLocation.Right,
            _ => DockLocation.Bottom
        };

        _primaryGroup = new JewelDockStripeGroup(primaryLocation, orientation, onReordered);
        if (side is JewelDockStripeSide.Left or JewelDockStripeSide.Right)
        {
            var secondaryLocation = side == JewelDockStripeSide.Left ? DockLocation.Bottom : DockLocation.Right;
            _secondaryGroup = new JewelDockStripeGroup(secondaryLocation, Orientation.Vertical, onReordered);
            _dualPanel = new DualVerticalStripePanel(_primaryGroup, _secondaryGroup);
            Child = _dualPanel;
        }
        else
        {
            Child = _primaryGroup;
        }

        PseudoClasses.Set(side switch
        {
            JewelDockStripeSide.Left => ":left",
            JewelDockStripeSide.Right => ":right",
            _ => ":bottom"
        }, true);
    }

    public JewelDockStripeSide Side { get; }

    public void SetPaneOpen(bool isOpen) => PseudoClasses.Set(":pane-open", isOpen);

    public IReadOnlyList<JewelDockStripeButton> GetButtons(bool secondary = false) =>
        secondary ? (_secondaryGroup?.Buttons ?? []) : _primaryGroup.Buttons;

    public void ClearButtons()
    {
        _primaryGroup.Clear();
        _secondaryGroup?.Clear();
        _dualPanel?.InvalidateMeasure();
        IsVisible = false;
    }

    public void SyncButtons(
        IReadOnlyList<JewelDockStripeButton> primaryButtons,
        IReadOnlyList<JewelDockStripeButton> secondaryButtons)
    {
        _primaryGroup.SyncButtons(primaryButtons);
        _secondaryGroup?.SyncButtons(secondaryButtons);
        _dualPanel?.InvalidateMeasure();
        IsVisible = primaryButtons.Count > 0 || secondaryButtons.Count > 0;
    }
}

internal sealed class DualVerticalStripePanel : Panel
{
    private const double GroupGap = 8;

    private readonly JewelDockStripeGroup _topGroup;
    private readonly JewelDockStripeGroup _bottomGroup;

    public DualVerticalStripePanel(JewelDockStripeGroup topGroup, JewelDockStripeGroup bottomGroup)
    {
        _topGroup = topGroup;
        _bottomGroup = bottomGroup;

        Children.Add(_topGroup);
        Children.Add(_bottomGroup);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var hasTop = _topGroup.IsVisible;
        var hasBottom = _bottomGroup.IsVisible;
        var hasBoth = hasTop && hasBottom;

        if (!hasTop && !hasBottom)
            return default;

        if (!double.IsFinite(availableSize.Height))
        {
            var width = 0d;
            var height = hasBoth ? GroupGap : 0d;
            if (hasTop)
            {
                _topGroup.Measure(availableSize);
                width = Math.Max(width, _topGroup.DesiredSize.Width);
                height += _topGroup.DesiredSize.Height;
            }
            if (hasBottom)
            {
                _bottomGroup.Measure(availableSize);
                width = Math.Max(width, _bottomGroup.DesiredSize.Width);
                height += _bottomGroup.DesiredSize.Height;
            }
            return new Size(width, height);
        }

        var reserved = hasBoth ? GroupGap : 0d;
        var avail = Math.Max(0, availableSize.Height - reserved);
        var naturalSize = new Size(availableSize.Width, double.PositiveInfinity);

        var topNat = 0d;
        var botNat = 0d;
        if (hasTop)
        {
            _topGroup.Measure(naturalSize);
            topNat = _topGroup.DesiredSize.Height;
        }
        if (hasBottom)
        {
            _bottomGroup.Measure(naturalSize);
            botNat = _bottomGroup.DesiredSize.Height;
        }

        double topH = 0, botH = 0;
        if (hasBoth)
        {
            if (topNat + botNat <= avail)
            {
                topH = topNat;
                botH = botNat;
            }
            else
            {
                var half = avail * 0.5;
                if (topNat < half)
                {
                    topH = topNat;
                    botH = Math.Max(0, avail - topH);
                }
                else if (botNat < half)
                {
                    botH = botNat;
                    topH = Math.Max(0, avail - botH);
                }
                else
                {
                    topH = Math.Floor(half);
                    botH = Math.Max(0, avail - topH);
                }
            }
        }
        else if (hasTop)
        {
            topH = Math.Min(topNat, avail);
        }
        else
        {
            botH = Math.Min(botNat, avail);
        }

        var maxWidth = 0d;
        if (hasTop)
        {
            _topGroup.Measure(new Size(availableSize.Width, topH));
            maxWidth = Math.Max(maxWidth, _topGroup.DesiredSize.Width);
        }
        if (hasBottom)
        {
            _bottomGroup.Measure(new Size(availableSize.Width, botH));
            maxWidth = Math.Max(maxWidth, _bottomGroup.DesiredSize.Width);
        }

        return new Size(maxWidth, availableSize.Height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var hasTop = _topGroup.IsVisible;
        var hasBottom = _bottomGroup.IsVisible;
        var hasBoth = hasTop && hasBottom;

        if (!hasTop && !hasBottom)
            return finalSize;

        var topH = hasTop ? Math.Min(_topGroup.DesiredSize.Height, finalSize.Height) : 0d;
        var botH = hasBottom ? Math.Min(_bottomGroup.DesiredSize.Height, Math.Max(0, finalSize.Height - topH - (hasBoth ? GroupGap : 0))) : 0d;

        if (hasTop)
            _topGroup.Arrange(new Rect(0, 0, finalSize.Width, topH));
        if (hasBottom)
            _bottomGroup.Arrange(new Rect(0, Math.Max(0, finalSize.Height - botH), finalSize.Width, botH));

        return finalSize;
    }
}

internal sealed class JewelDockStripeGroup : Border
{
    private const double WheelStep = 40;
    private const double DragThreshold = 4;
    private const double EdgeScrollMargin = 16;

    private readonly Orientation _orientation;
    private readonly Action<DockLocation, IReadOnlyList<JewelDockPane>> _onReordered;
    private readonly ScrollViewer _scrollViewer;
    private readonly StackPanel _stackPanel;

    private IPointer? _pointer;
    private JewelDockStripeButton? _pressButton;
    private Point _pressPoint;
    private bool _isDragging;
    private JewelDockStripeButton[]? _initialOrder;
    private TopLevel? _topLevel;

    public JewelDockStripeGroup(
        DockLocation location,
        Orientation orientation,
        Action<DockLocation, IReadOnlyList<JewelDockPane>> onReordered)
    {
        Location = location;
        _orientation = orientation;
        _onReordered = onReordered;

        _stackPanel = new StackPanel
        {
            Orientation = orientation
        };
        _stackPanel[!StackPanel.SpacingProperty] = _stackPanel.GetResourceObservable("JewelStripeItemSpacing").ToBinding();

        _scrollViewer = new ScrollViewer
        {
            Content = _stackPanel,
            HorizontalScrollBarVisibility = orientation == Orientation.Horizontal ? ScrollBarVisibility.Hidden : ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = orientation == Orientation.Vertical ? ScrollBarVisibility.Hidden : ScrollBarVisibility.Disabled
        };

        Child = _scrollViewer;
        IsVisible = false;

        _scrollViewer.ScrollChanged += (_, _) => UpdateOverflowFade();
        _scrollViewer.SizeChanged += (_, _) => UpdateOverflowFade();

        AddHandler(PointerWheelChangedEvent, OnGroupPointerWheelChanged, RoutingStrategies.Bubble);
        AddHandler(PointerPressedEvent, OnGroupPointerPressed, RoutingStrategies.Tunnel);
        AddHandler(PointerMovedEvent, OnGroupPointerMoved, RoutingStrategies.Tunnel);
        AddHandler(PointerReleasedEvent, OnGroupPointerReleased, RoutingStrategies.Tunnel);
        AddHandler(PointerCaptureLostEvent, OnGroupPointerCaptureLost, RoutingStrategies.Tunnel);
    }

    public DockLocation Location { get; }

    public IReadOnlyList<JewelDockStripeButton> Buttons =>
        _stackPanel.Children.OfType<JewelDockStripeButton>().ToArray();

    public void Clear()
    {
        CancelDrag();
        _stackPanel.Children.Clear();
        IsVisible = false;
        OpacityMask = null;
    }

    public void SyncButtons(IReadOnlyList<JewelDockStripeButton> buttons)
    {
        if (!_stackPanel.Children.SequenceEqual(buttons))
        {
            CancelDrag();
            var desired = new HashSet<Control>(buttons, ReferenceEqualityComparer.Instance);
            for (var i = _stackPanel.Children.Count - 1; i >= 0; i--)
            {
                if (!desired.Contains(_stackPanel.Children[i]))
                    _stackPanel.Children.RemoveAt(i);
            }

            for (var i = 0; i < buttons.Count; i++)
            {
                var btn = buttons[i];
                var existingIndex = _stackPanel.Children.IndexOf(btn);
                if (existingIndex == i)
                    continue;
                if (existingIndex >= 0)
                {
                    _stackPanel.Children.Move(existingIndex, i);
                }
                else
                {
                    (btn.Parent as Panel)?.Children.Remove(btn);
                    _stackPanel.Children.Insert(i, btn);
                }
            }
        }

        IsVisible = buttons.Count > 0;
        UpdateOverflowFade();
    }

    private void OnGroupPointerWheelChanged(object? sender, PointerWheelEventArgs e)
    {
        if (Math.Abs(e.Delta.Y) <= double.Epsilon && Math.Abs(e.Delta.X) <= double.Epsilon)
            return;

        if (_orientation == Orientation.Horizontal)
        {
            var delta = Math.Abs(e.Delta.X) > Math.Abs(e.Delta.Y) ? -e.Delta.X : -e.Delta.Y;
            var maxOffset = Math.Max(0, _scrollViewer.Extent.Width - _scrollViewer.Viewport.Width);
            if (maxOffset > 0.5)
            {
                var nextX = Math.Clamp(_scrollViewer.Offset.X + delta * WheelStep, 0, maxOffset);
                _scrollViewer.Offset = new Vector(nextX, _scrollViewer.Offset.Y);
                e.Handled = true;
            }
        }
        else
        {
            var maxOffset = Math.Max(0, _scrollViewer.Extent.Height - _scrollViewer.Viewport.Height);
            if (maxOffset > 0.5)
            {
                var nextY = Math.Clamp(_scrollViewer.Offset.Y - e.Delta.Y * WheelStep, 0, maxOffset);
                _scrollViewer.Offset = new Vector(_scrollViewer.Offset.X, nextY);
                e.Handled = true;
            }
        }
    }

    private void UpdateOverflowFade()
    {
        var isHorizontal = _orientation == Orientation.Horizontal;
        var extent = isHorizontal ? _scrollViewer.Extent.Width : _scrollViewer.Extent.Height;
        var viewport = isHorizontal ? _scrollViewer.Viewport.Width : _scrollViewer.Viewport.Height;
        var offset = isHorizontal ? _scrollViewer.Offset.X : _scrollViewer.Offset.Y;

        if (viewport <= 1 || extent <= viewport + 0.5)
        {
            OpacityMask = null;
            return;
        }

        var fadeRatio = Math.Clamp(8.0 / viewport, 0.02, 0.2);
        var fadeStart = offset > 0.5;
        var fadeEnd = offset < extent - viewport - 0.5;

        if (!fadeStart && !fadeEnd)
        {
            OpacityMask = null;
            return;
        }

        var brush = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = isHorizontal ? new RelativePoint(1, 0, RelativeUnit.Relative) : new RelativePoint(0, 1, RelativeUnit.Relative)
        };
        brush.GradientStops.Add(new GradientStop(fadeStart ? Colors.Transparent : Colors.Black, 0));
        brush.GradientStops.Add(new GradientStop(Colors.Black, fadeStart ? fadeRatio : 0));
        brush.GradientStops.Add(new GradientStop(Colors.Black, fadeEnd ? 1 - fadeRatio : 1));
        brush.GradientStops.Add(new GradientStop(fadeEnd ? Colors.Transparent : Colors.Black, 1));
        OpacityMask = brush;
    }

    private void OnGroupPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_isDragging || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;

        if (_stackPanel.Children.Count <= 1 || e.Source is not Control source)
            return;

        var button = source as JewelDockStripeButton ?? FindParentButton(source);
        if (button is null || !ReferenceEquals(button.Parent, _stackPanel))
            return;

        _pointer = e.Pointer;
        _pressButton = button;
        _pressPoint = e.GetPosition(this);
    }

    private void OnGroupPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_pointer is null || _pressButton is null || !ReferenceEquals(e.Pointer, _pointer))
            return;

        var pos = e.GetPosition(this);
        var isHorizontal = _orientation == Orientation.Horizontal;

        if (!_isDragging)
        {
            var delta = isHorizontal ? Math.Abs(pos.X - _pressPoint.X) : Math.Abs(pos.Y - _pressPoint.Y);
            if (delta < DragThreshold)
                return;

            _isDragging = true;
            _initialOrder = Buttons.ToArray();
            _pressButton.Opacity = 0.7;
            e.Pointer.Capture(this);
            _topLevel = TopLevel.GetTopLevel(this);
            _topLevel?.AddHandler(KeyDownEvent, OnTopLevelKeyDown, RoutingStrategies.Tunnel);
        }

        AutoScrollDuringDrag(pos, isHorizontal);
        TryReorderAtPoint(e.GetPosition(_stackPanel), isHorizontal);
        e.Handled = true;
    }

    private void OnGroupPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!ReferenceEquals(e.Pointer, _pointer))
            return;

        if (_isDragging)
        {
            FinishDrag(commit: true);
            e.Handled = true;
        }
        else
        {
            ResetPressState();
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (_isDragging)
            FinishDrag(commit: false);
        else
            ResetPressState();
    }

    private void OnGroupPointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        if (_isDragging)
            FinishDrag(commit: false);
        else
            ResetPressState();
    }

    private void OnTopLevelKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && _isDragging)
        {
            FinishDrag(commit: false);
            e.Handled = true;
        }
    }

    private void AutoScrollDuringDrag(Point groupPoint, bool isHorizontal)
    {
        var viewportSize = isHorizontal ? _scrollViewer.Viewport.Width : _scrollViewer.Viewport.Height;
        var extentSize = isHorizontal ? _scrollViewer.Extent.Width : _scrollViewer.Extent.Height;
        if (extentSize <= viewportSize + 0.5)
            return;

        var coord = isHorizontal ? groupPoint.X : groupPoint.Y;
        var delta = 0d;
        if (coord < EdgeScrollMargin)
            delta = -10;
        else if (coord > viewportSize - EdgeScrollMargin)
            delta = 10;

        if (delta == 0)
            return;

        if (isHorizontal)
        {
            var nextX = Math.Clamp(_scrollViewer.Offset.X + delta, 0, Math.Max(0, extentSize - viewportSize));
            _scrollViewer.Offset = new Vector(nextX, _scrollViewer.Offset.Y);
        }
        else
        {
            var nextY = Math.Clamp(_scrollViewer.Offset.Y + delta, 0, Math.Max(0, extentSize - viewportSize));
            _scrollViewer.Offset = new Vector(_scrollViewer.Offset.X, nextY);
        }
    }

    private void TryReorderAtPoint(Point stackPoint, bool isHorizontal)
    {
        if (_pressButton is null)
            return;

        var currentIndex = _stackPanel.Children.IndexOf(_pressButton);
        if (currentIndex < 0)
            return;

        var pointerCoord = isHorizontal ? stackPoint.X : stackPoint.Y;
        var targetIndex = currentIndex;

        for (var i = 0; i < _stackPanel.Children.Count; i++)
        {
            var candidate = _stackPanel.Children[i];
            var bounds = candidate.Bounds;
            if (bounds.Width <= 0 || bounds.Height <= 0)
                continue;

            var mid = isHorizontal ? bounds.X + bounds.Width * 0.5 : bounds.Y + bounds.Height * 0.5;
            if (i < currentIndex && pointerCoord < mid)
            {
                targetIndex = i;
                break;
            }

            if (i > currentIndex && pointerCoord > mid)
                targetIndex = i;
        }

        if (targetIndex != currentIndex)
            _stackPanel.Children.Move(currentIndex, targetIndex);
    }

    private void CancelDrag()
    {
        if (_isDragging)
            FinishDrag(commit: false);
        else
            ResetPressState();
    }

    private void FinishDrag(bool commit)
    {
        var dragged = _pressButton;
        var initial = _initialOrder;
        var pointer = _pointer;

        _isDragging = false;
        _initialOrder = null;
        ResetPressState();

        if (dragged is not null)
            dragged.Opacity = 1;

        if (pointer is not null && ReferenceEquals(pointer.Captured, this))
            pointer.Capture(null);

        if (_topLevel is not null)
        {
            _topLevel.RemoveHandler(KeyDownEvent, OnTopLevelKeyDown);
            _topLevel = null;
        }

        if (!commit && initial is not null)
        {
            SyncButtons(initial);
            return;
        }

        if (commit && initial is not null)
        {
            var current = Buttons;
            if (!current.SequenceEqual(initial))
                _onReordered(Location, current.Select(static b => b.Pane).ToArray());
        }
    }

    private void ResetPressState()
    {
        _pointer = null;
        _pressButton = null;
    }

    private static JewelDockStripeButton? FindParentButton(Control control)
    {
        var current = control.Parent as Control;
        while (current is not null)
        {
            if (current is JewelDockStripeButton btn)
                return btn;
            current = current.Parent as Control;
        }

        return null;
    }
}

[PseudoClasses(":icon-only", ":labeled", ":horizontal")]
internal sealed class JewelDockStripeButton : ToggleButton
{
    public static readonly StyledProperty<double> IconSizeProperty =
        AvaloniaProperty.Register<JewelDockStripeButton, double>(nameof(IconSize), 20);

    private static readonly RotateTransform VerticalTextTransform = new(90);

    private readonly StackPanel _layout;
    private readonly Icon _icon;
    private readonly TextBlock _text;
    private readonly LayoutTransformControl _textHost;

    public JewelDockStripeButton(JewelDockPane pane)
    {
        Pane = pane;
        Classes.Add("action");

        _icon = new Icon
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        _icon[!Icon.IconSizeProperty] = this[!IconSizeProperty];
        _text = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
        _textHost = new LayoutTransformControl
        {
            Child = _text,
            LayoutTransform = VerticalTextTransform,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        _layout = new StackPanel
        {
            Orientation = Orientation.Vertical,
            Spacing = 6,
            Children = { _icon, _textHost }
        };
        Content = _layout;
    }

    public JewelDockPane Pane { get; }

    public double IconSize
    {
        get => GetValue(IconSizeProperty);
        set => SetValue(IconSizeProperty, value);
    }

    public void Update(bool showLabel, bool isHorizontal)
    {
        SetCurrentValue(IsCheckedProperty, Pane.IsExpanded);
        SyncFocusClasses();
        _text.Text = Pane.Title;
        _icon.Key = Pane.Icon ?? AllIconsKeys.General.Layout;
        _icon.IsVisible = true;
        AutomationProperties.SetName(this, Pane.Title ?? string.Empty);

        var hasText = !string.IsNullOrWhiteSpace(Pane.Title);
        var renderLabel = showLabel && hasText;
        _textHost.IsVisible = renderLabel;

        PseudoClasses.Set(":horizontal", isHorizontal);
        PseudoClasses.Set(":labeled", !isHorizontal && renderLabel);
        PseudoClasses.Set(":icon-only", !isHorizontal && !renderLabel);

        if (isHorizontal)
        {
            _layout.Orientation = Orientation.Horizontal;
            _layout.Spacing = 8;
            _textHost.LayoutTransform = null;
            ToolTip.SetTip(this, null);
        }
        else if (renderLabel)
        {
            _layout.Orientation = Orientation.Vertical;
            _layout.Spacing = 6;
            _textHost.LayoutTransform = VerticalTextTransform;
            ToolTip.SetTip(this, null);
        }
        else
        {
            _layout.Orientation = Orientation.Vertical;
            _layout.Spacing = 6;
            _textHost.LayoutTransform = VerticalTextTransform;
            ToolTip.SetTip(this, Pane.Title);
            ToolTip.SetPlacement(this, Pane.Location == DockLocation.Right ? PlacementMode.Left : PlacementMode.Right);
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Pane.Classes.CollectionChanged += OnPaneClassesChanged;
        SyncFocusClasses();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        Pane.Classes.CollectionChanged -= OnPaneClassesChanged;
        base.OnDetachedFromVisualTree(e);
    }

    private void OnPaneClassesChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e) =>
        SyncFocusClasses();

    private void SyncFocusClasses()
    {
        Classes.Set("pane-focused", Pane.Classes.Contains("pane-focused"));
        Classes.Set("window-inactive", Pane.Classes.Contains("window-inactive"));
    }

    protected override void Toggle() => Pane.RequestToggle();
}

[PseudoClasses(":vertical", ":horizontal", ":pressed")]
internal sealed class JewelDockSplitter : TemplatedControl
{
    private readonly JewelDockLayout _layout;
    private readonly DockPointerDragSession _drag;
    private Point _startPoint;

    public JewelDockSplitter(JewelDockLayout layout, DockLocation location)
    {
        _layout = layout;
        _drag = new DockPointerDragSession(this, () => FinishDrag(commit: false));
        Location = location;
        PseudoClasses.Set(location == DockLocation.Bottom ? ":horizontal" : ":vertical", true);
    }

    public DockLocation Location { get; }

    public bool IsDragging => _drag.IsActive;

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (IsDragging || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || !_layout.BeginDrag(Location))
            return;

        _startPoint = e.GetPosition(_layout);
        _drag.Begin(e.Pointer);
        PseudoClasses.Set(":pressed", true);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (!_drag.IsCapturing(e.Pointer))
            return;

        var current = e.GetPosition(_layout);
        _layout.DragTo(Location, current - _startPoint);
        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (!_drag.IsCapturing(e.Pointer))
            return;

        FinishDrag(commit: true);
        e.Handled = true;
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        if (IsDragging)
            FinishDrag(commit: false);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        var delta = Location switch
        {
            DockLocation.Left => e.Key switch
            {
                Key.Right => JewelDockLayout.KeyboardStep,
                Key.Left => -JewelDockLayout.KeyboardStep,
                _ => 0
            },
            DockLocation.Right => e.Key switch
            {
                Key.Left => JewelDockLayout.KeyboardStep,
                Key.Right => -JewelDockLayout.KeyboardStep,
                _ => 0
            },
            _ => e.Key switch
            {
                Key.Up => JewelDockLayout.KeyboardStep,
                Key.Down => -JewelDockLayout.KeyboardStep,
                _ => 0
            }
        };

        if (delta == 0)
            return;

        _layout.ResizeBy(Location, delta);
        e.Handled = true;
    }

    public void CancelDrag()
    {
        if (IsDragging)
            FinishDrag(commit: false);
    }

    private void FinishDrag(bool commit)
    {
        _drag.End();
        PseudoClasses.Set(":pressed", false);
        _layout.EndDrag(commit);
    }
}
