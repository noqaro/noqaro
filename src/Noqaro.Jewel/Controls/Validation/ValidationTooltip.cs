using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Primitives.PopupPositioning;
using Avalonia.Input;
using Avalonia.Media;
using Noqaro.Jewel.Primitives;

namespace Noqaro.Jewel.Controls;

internal sealed class ValidationTooltipController
{
    private readonly Control _target;
    private readonly Popup _popup;
    private readonly BalloonBorder _balloon;
    private readonly TextBlock _textBlock;
    private OutlineKind _kind;
    private string? _message;

    public ValidationTooltipController(Control target)
    {
        _target = target;
        _textBlock = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 340,
            FontSize = 12,
        };

        _balloon = new BalloonBorder
        {
            ArrowDirection = BalloonDirection.Bottom,
            ArrowDepth = 6,
            ArrowSpan = 12,
            ArrowAlignmentRatio = 0.15,
            CornerRadius = new CornerRadius(4),
            StrokeThickness = 1,
            Padding = new Thickness(10, 6),
            IsHitTestVisible = false,
            Child = _textBlock,
        };

        _popup = new Popup
        {
            PlacementTarget = _target,
            Placement = PlacementMode.TopEdgeAlignedLeft,
            PlacementConstraintAdjustment = PopupPositionerConstraintAdjustment.FlipY | PopupPositionerConstraintAdjustment.SlideX,
            HorizontalOffset = 0,
            VerticalOffset = -4,
            IsLightDismissEnabled = false,
            WindowManagerAddShadowHint = false,
            Focusable = false,
            Child = _balloon,
        };

        _popup.Opened += OnPopupOpened;
        _popup.Closed += OnPopupClosed;

        _target.GotFocus += OnTargetActiveChanged;
        _target.LostFocus += OnTargetInactiveChanged;
        _target.PointerEntered += OnTargetActiveChanged;
        _target.PointerExited += OnTargetInactiveChanged;
        _target.ActualThemeVariantChanged += OnTargetThemeChanged;
        _target.PropertyChanged += OnTargetPropertyChanged;
        _target.DetachedFromVisualTree += (_, _) => Hide();
    }

    private WindowBase? _trackedPopupWindow;

    public void Update(OutlineKind kind, string? message)
    {
        if (kind == OutlineKind.None || string.IsNullOrWhiteSpace(message))
        {
            Clear();
            return;
        }

        _kind = kind;
        _message = message;
        _textBlock.Text = message;
        RefreshAppearance();

        if (_target.IsEffectivelyEnabled && (_target.IsKeyboardFocusWithin || _target.IsPointerOver))
        {
            Show();
        }
    }

    public void Clear()
    {
        _kind = OutlineKind.None;
        _message = null;
        _textBlock.Text = null;
        Hide();
    }

    private void Show()
    {
        if (_kind == OutlineKind.None || string.IsNullOrWhiteSpace(_message) || !_target.IsEffectivelyEnabled)
        {
            Hide();
            return;
        }

        if (TopLevel.GetTopLevel(_target) is null)
        {
            return;
        }

        if (!_popup.IsOpen)
        {
            _balloon.ArrowDirection = BalloonDirection.Bottom;
            RefreshAppearance();
            ((ISetLogicalParent)_popup).SetParent(_target);
            _popup.IsOpen = true;
            UpdateArrowDirection();
        }
    }

    private void Hide()
    {
        if (_popup.IsOpen)
        {
            _popup.IsOpen = false;
        }
    }

    private void RefreshAppearance()
    {
        if (_kind == OutlineKind.None)
        {
            return;
        }

        var variant = _target.ActualThemeVariant;
        var bgKey = _kind == OutlineKind.Warning ? "JewelValidationWarningBackgroundBrush" : "JewelValidationErrorBackgroundBrush";
        var borderKey = _kind == OutlineKind.Warning ? "JewelValidationWarningBorderBrush" : "JewelValidationErrorBorderBrush";
        var fgKey = _kind == OutlineKind.Warning ? "JewelValidationWarningForegroundBrush" : "JewelValidationErrorForegroundBrush";

        if (_target.TryFindResource(bgKey, variant, out var bg) && bg is IBrush bgBrush)
        {
            _balloon.Background = bgBrush;
        }

        if (_target.TryFindResource(borderKey, variant, out var border) && border is IBrush borderBrush)
        {
            _balloon.BorderBrush = borderBrush;
        }

        if (_target.TryFindResource(fgKey, variant, out var fg) && fg is IBrush fgBrush)
        {
            _textBlock.Foreground = fgBrush;
        }

        if (_target.TryFindResource("JewelTooltipShadow", variant, out var shadow) && shadow is BoxShadows boxShadows)
        {
            _balloon.BoxShadow = boxShadows;
        }
        else
        {
            _balloon.BoxShadow = default;
        }
    }

    private void OnPopupOpened(object? sender, EventArgs e)
    {
        DetachPopupWindow();
        if (TopLevel.GetTopLevel(_balloon) is WindowBase popupWindow)
        {
            _trackedPopupWindow = popupWindow;
            popupWindow.PositionChanged += OnPopupPositionChanged;
        }

        UpdateArrowDirection();
    }

    private void OnPopupClosed(object? sender, EventArgs e) => DetachPopupWindow();

    private void DetachPopupWindow()
    {
        if (_trackedPopupWindow is not null)
        {
            _trackedPopupWindow.PositionChanged -= OnPopupPositionChanged;
            _trackedPopupWindow = null;
        }
    }

    private void OnPopupPositionChanged(object? sender, PixelPointEventArgs e) => UpdateArrowDirection();

    private void UpdateArrowDirection()
    {
        if (!_popup.IsOpen)
        {
            return;
        }

        var balloonRoot = TopLevel.GetTopLevel(_balloon);
        var targetRoot = TopLevel.GetTopLevel(_target);
        if (balloonRoot is not null && ReferenceEquals(balloonRoot, targetRoot))
        {
            var targetPt = _target.TranslatePoint(new Point(0, _target.Bounds.Height * 0.5), balloonRoot);
            var balloonPt = _balloon.TranslatePoint(new Point(0, _balloon.Bounds.Height * 0.5), balloonRoot);
            if (targetPt.HasValue && balloonPt.HasValue)
            {
                _balloon.ArrowDirection = balloonPt.Value.Y > targetPt.Value.Y
                    ? BalloonDirection.Top
                    : BalloonDirection.Bottom;
                return;
            }
        }

        try
        {
            if (balloonRoot is not null && targetRoot is not null)
            {
                var targetScreenY = _target.PointToScreen(new Point(0, _target.Bounds.Height * 0.5)).Y;
                var balloonScreenY = _balloon.PointToScreen(new Point(0, _balloon.Bounds.Height * 0.5)).Y;
                if (balloonScreenY != targetScreenY)
                {
                    _balloon.ArrowDirection = balloonScreenY > targetScreenY
                        ? BalloonDirection.Top
                        : BalloonDirection.Bottom;
                }
            }
        }
        catch (InvalidOperationException)
        {
            // Ignore when platform screen coordinates are unavailable (e.g., uninitialized headless surface).
        }
    }

    private void OnTargetThemeChanged(object? sender, EventArgs e) => RefreshAppearance();

    private void OnTargetPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == InputElement.IsEffectivelyEnabledProperty)
        {
            if (!_target.IsEffectivelyEnabled)
            {
                Hide();
            }
            else if (_target.IsKeyboardFocusWithin || _target.IsPointerOver)
            {
                Show();
            }
        }
    }

    private void OnTargetActiveChanged(object? sender, EventArgs e) => Show();

    private void OnTargetInactiveChanged(object? sender, EventArgs e)
    {
        if (!_target.IsKeyboardFocusWithin && !_target.IsPointerOver)
        {
            Hide();
        }
    }
}
