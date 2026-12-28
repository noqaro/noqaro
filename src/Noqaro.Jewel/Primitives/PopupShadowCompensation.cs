using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Primitives.PopupPositioning;

namespace Noqaro.Jewel.Primitives;

/// <summary>
/// Compensates native <see cref="PopupRoot"/> placement offsets for transparent shadow padding
/// (including automatic flip detection) and makes transparent shadow margins click-through on Windows.
/// </summary>
internal static class PopupShadowCompensation
{
    private const uint WmNcHitTest = 0x0084;
    private static readonly nint HtTransparent = -1;

    private static readonly ConditionalWeakTable<Popup, CompensationSession> ActiveSessions = new();
    private static readonly ConditionalWeakTable<PopupRoot, HitTestHookState> ActiveHitTestHooks = new();
    private static bool _registered;

    public static void Register()
    {
        if (_registered)
        {
            return;
        }

        _registered = true;
        Popup.IsOpenProperty.Changed.AddClassHandler<Popup>(OnPopupIsOpenChanged);
    }

    internal static Vector ComputeOffset(
        PlacementMode placement,
        PopupGravity gravity,
        Thickness shadowPadding,
        Vector baseOffset = default,
        bool flippedX = false,
        bool flippedY = false)
    {
        if (shadowPadding == default)
        {
            return default;
        }

        var left = shadowPadding.Left;
        var top = shadowPadding.Top;
        var right = shadowPadding.Right;
        var bottom = shadowPadding.Bottom;
        var centerX = (right - left) * 0.5;
        var centerY = (bottom - top) * 0.5;

        var effectivePlacement = ApplyFlip(placement, flippedX, flippedY);
        var effectiveGravity = ApplyGravityFlip(gravity, flippedX, flippedY);

        var shadowDelta = effectivePlacement switch
        {
            PlacementMode.Pointer => new Vector(-left, -top),

            PlacementMode.Bottom => new Vector(centerX, -top),
            PlacementMode.BottomEdgeAlignedLeft => new Vector(-left, -top),
            PlacementMode.BottomEdgeAlignedRight => new Vector(right, -top),

            PlacementMode.Top => new Vector(centerX, bottom),
            PlacementMode.TopEdgeAlignedLeft => new Vector(-left, bottom),
            PlacementMode.TopEdgeAlignedRight => new Vector(right, bottom),

            PlacementMode.Right => new Vector(-left, centerY),
            PlacementMode.RightEdgeAlignedTop => new Vector(-left, -top),
            PlacementMode.RightEdgeAlignedBottom => new Vector(-left, bottom),

            PlacementMode.Left => new Vector(right, centerY),
            PlacementMode.LeftEdgeAlignedTop => new Vector(right, -top),
            PlacementMode.LeftEdgeAlignedBottom => new Vector(right, bottom),

            PlacementMode.Center => new Vector(centerX, centerY),

            PlacementMode.AnchorAndGravity => ComputeAnchorAndGravityOffset(effectiveGravity, left, top, right, bottom, centerX, centerY),

            _ => default,
        };

        // When a popup flips across its primary axis, mirror the caller's base gap along that axis
        // (e.g. +2px gap below becomes -2px gap above).
        var dx = shadowDelta.X + (flippedX && IsHorizontalPrimary(placement, gravity) ? -2 * baseOffset.X : 0);
        var dy = shadowDelta.Y + (flippedY && IsVerticalPrimary(placement, gravity) ? -2 * baseOffset.Y : 0);
        return new Vector(dx, dy);
    }

    internal static bool IsPointInShadowMargin(Point clientPoint, Size rootSize, Thickness shadowPadding)
    {
        var cardWidth = Math.Max(0, rootSize.Width - shadowPadding.Left - shadowPadding.Right);
        var cardHeight = Math.Max(0, rootSize.Height - shadowPadding.Top - shadowPadding.Bottom);
        var cardRect = new Rect(shadowPadding.Left, shadowPadding.Top, cardWidth, cardHeight);
        return !cardRect.Contains(clientPoint);
    }

    private static PlacementMode ApplyFlip(PlacementMode placement, bool flippedX, bool flippedY)
    {
        if (flippedY)
        {
            placement = placement switch
            {
                PlacementMode.Bottom => PlacementMode.Top,
                PlacementMode.BottomEdgeAlignedLeft => PlacementMode.TopEdgeAlignedLeft,
                PlacementMode.BottomEdgeAlignedRight => PlacementMode.TopEdgeAlignedRight,
                PlacementMode.Top => PlacementMode.Bottom,
                PlacementMode.TopEdgeAlignedLeft => PlacementMode.BottomEdgeAlignedLeft,
                PlacementMode.TopEdgeAlignedRight => PlacementMode.BottomEdgeAlignedRight,
                _ => placement,
            };
        }

        if (flippedX)
        {
            placement = placement switch
            {
                PlacementMode.Right => PlacementMode.Left,
                PlacementMode.RightEdgeAlignedTop => PlacementMode.LeftEdgeAlignedTop,
                PlacementMode.RightEdgeAlignedBottom => PlacementMode.LeftEdgeAlignedBottom,
                PlacementMode.Left => PlacementMode.Right,
                PlacementMode.LeftEdgeAlignedTop => PlacementMode.RightEdgeAlignedTop,
                PlacementMode.LeftEdgeAlignedBottom => PlacementMode.RightEdgeAlignedBottom,
                _ => placement,
            };
        }

        return placement;
    }

    private static PopupGravity ApplyGravityFlip(PopupGravity gravity, bool flippedX, bool flippedY)
    {
        if (flippedX)
        {
            if (gravity.HasFlag(PopupGravity.Right))
            {
                gravity = (gravity & ~PopupGravity.Right) | PopupGravity.Left;
            }
            else if (gravity.HasFlag(PopupGravity.Left))
            {
                gravity = (gravity & ~PopupGravity.Left) | PopupGravity.Right;
            }
        }

        if (flippedY)
        {
            if (gravity.HasFlag(PopupGravity.Bottom))
            {
                gravity = (gravity & ~PopupGravity.Bottom) | PopupGravity.Top;
            }
            else if (gravity.HasFlag(PopupGravity.Top))
            {
                gravity = (gravity & ~PopupGravity.Top) | PopupGravity.Bottom;
            }
        }

        return gravity;
    }

    private static bool IsVerticalPrimary(PlacementMode placement, PopupGravity gravity) =>
        placement is PlacementMode.Bottom or PlacementMode.BottomEdgeAlignedLeft or PlacementMode.BottomEdgeAlignedRight
            or PlacementMode.Top or PlacementMode.TopEdgeAlignedLeft or PlacementMode.TopEdgeAlignedRight
        || (placement == PlacementMode.AnchorAndGravity && (gravity.HasFlag(PopupGravity.Bottom) || gravity.HasFlag(PopupGravity.Top)));

    private static bool IsHorizontalPrimary(PlacementMode placement, PopupGravity gravity) =>
        placement is PlacementMode.Right or PlacementMode.RightEdgeAlignedTop or PlacementMode.RightEdgeAlignedBottom
            or PlacementMode.Left or PlacementMode.LeftEdgeAlignedTop or PlacementMode.LeftEdgeAlignedBottom
        || (placement == PlacementMode.AnchorAndGravity && (gravity.HasFlag(PopupGravity.Right) || gravity.HasFlag(PopupGravity.Left)));

    private static Vector ComputeAnchorAndGravityOffset(
        PopupGravity gravity,
        double left,
        double top,
        double right,
        double bottom,
        double centerX,
        double centerY)
    {
        var dx = gravity.HasFlag(PopupGravity.Right)
            ? -left
            : gravity.HasFlag(PopupGravity.Left)
                ? right
                : centerX;

        var dy = gravity.HasFlag(PopupGravity.Bottom)
            ? -top
            : gravity.HasFlag(PopupGravity.Top)
                ? bottom
                : centerY;

        return new Vector(dx, dy);
    }

    private static void OnPopupIsOpenChanged(Popup popup, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.GetNewValue<bool>())
        {
            AttachSession(popup);
        }
        else
        {
            DetachSession(popup);
        }
    }

    private static void AttachSession(Popup popup)
    {
        DetachSession(popup);

        if (popup.Child is null || TopLevel.GetTopLevel(popup.Child) is not PopupRoot popupRoot)
        {
            return;
        }

        popupRoot.ApplyStyling();
        EnsureWin32HitTestHook(popupRoot, popup);

        var shadowPadding = popupRoot.Padding;
        if (shadowPadding == default)
        {
            return;
        }

        var baseOffset = new Vector(popup.HorizontalOffset, popup.VerticalOffset);
        var session = new CompensationSession(popup, popupRoot, baseOffset, shadowPadding);
        ActiveSessions.AddOrUpdate(popup, session);

        session.ApplyDelta(ComputeOffset(popup.Placement, popup.PlacementGravity, shadowPadding, baseOffset));
        session.SyncFlipFromPosition();
        popupRoot.PositionChanged += session.OnPositionChanged;
    }

    private static void DetachSession(Popup popup)
    {
        if (!ActiveSessions.TryGetValue(popup, out var session))
        {
            return;
        }

        ActiveSessions.Remove(popup);
        session.Dispose();
    }

    private static void EnsureWin32HitTestHook(PopupRoot popupRoot, Popup popup)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var passThroughEntireWindow = popup.Child is ToolTip or { IsHitTestVisible: false };
        if (ActiveHitTestHooks.TryGetValue(popupRoot, out var existing))
        {
            existing.PassThroughEntireWindow = passThroughEntireWindow;
            return;
        }

        var state = new HitTestHookState(popupRoot, passThroughEntireWindow);
        ActiveHitTestHooks.Add(popupRoot, state);
        Win32Properties.AddWndProcHookCallback(popupRoot, state.WndProc);
    }

    private sealed class HitTestHookState(PopupRoot popupRoot, bool passThroughEntireWindow)
    {
        public bool PassThroughEntireWindow { get; set; } = passThroughEntireWindow;

        public nint WndProc(nint hWnd, uint msg, nint wParam, nint lParam, ref bool handled)
        {
            if (msg != WmNcHitTest)
            {
                return nint.Zero;
            }

            if (PassThroughEntireWindow)
            {
                handled = true;
                return HtTransparent;
            }

            var padding = popupRoot.Padding;
            if (padding == default)
            {
                return nint.Zero;
            }

            var packed = lParam.ToInt64();
            var screenX = unchecked((short)(packed & 0xFFFF));
            var screenY = unchecked((short)((packed >> 16) & 0xFFFF));
            var clientPoint = popupRoot.PointToClient(new PixelPoint(screenX, screenY));

            if (IsPointInShadowMargin(clientPoint, popupRoot.Bounds.Size, padding))
            {
                handled = true;
                return HtTransparent;
            }

            return nint.Zero;
        }
    }

    private sealed class CompensationSession(Popup popup, PopupRoot popupRoot, Vector baseOffset, Thickness shadowPadding)
    {
        private Vector _appliedDelta;
        private bool _isUpdating;
        private bool _flippedX;
        private bool _flippedY;

        public void ApplyDelta(Vector nextDelta)
        {
            if (_appliedDelta == nextDelta)
            {
                return;
            }

            _isUpdating = true;
            try
            {
                var diffX = nextDelta.X - _appliedDelta.X;
                var diffY = nextDelta.Y - _appliedDelta.Y;
                _appliedDelta = nextDelta;

                if (diffX != 0)
                {
                    popup.SetCurrentValue(Popup.HorizontalOffsetProperty, popup.HorizontalOffset + diffX);
                }

                if (diffY != 0)
                {
                    popup.SetCurrentValue(Popup.VerticalOffsetProperty, popup.VerticalOffset + diffY);
                }
            }
            finally
            {
                _isUpdating = false;
            }
        }

        public void OnPositionChanged(object? sender, PixelPointEventArgs e) => SyncFlipFromPosition();

        public void SyncFlipFromPosition()
        {
            if (_isUpdating || !popup.IsOpen)
            {
                return;
            }

            var target = popup.PlacementTarget ?? popup.TemplatedParent as Visual;
            if (target is null || target.Bounds.Width <= 0 || target.Bounds.Height <= 0)
            {
                return;
            }

            PixelPoint targetTopLeft;
            PixelPoint targetBottomRight;
            PixelPoint popupCenter;
            try
            {
                targetTopLeft = target.PointToScreen(default);
                targetBottomRight = target.PointToScreen(new Point(target.Bounds.Width, target.Bounds.Height));

                var popupWidth = popupRoot.Bounds.Width > 0 ? popupRoot.Bounds.Width : popupRoot.DesiredSize.Width;
                var popupHeight = popupRoot.Bounds.Height > 0 ? popupRoot.Bounds.Height : popupRoot.DesiredSize.Height;
                if (popupWidth <= 0 || popupHeight <= 0)
                {
                    return;
                }

                popupCenter = popupRoot.PointToScreen(new Point(popupWidth * 0.5, popupHeight * 0.5));
            }
            catch (InvalidOperationException)
            {
                // Ignore when screen coordinates are unavailable (e.g. uninitialized or detached surface).
                return;
            }

            var targetCenterX = (targetTopLeft.X + targetBottomRight.X) * 0.5;
            var targetCenterY = (targetTopLeft.Y + targetBottomRight.Y) * 0.5;
            var popupCenterX = (double)popupCenter.X;
            var popupCenterY = (double)popupCenter.Y;

            var adjustment = popup.PlacementConstraintAdjustment;
            var nextFlippedY = adjustment.HasFlag(PopupPositionerConstraintAdjustment.FlipY) &&
                               DetectVerticalFlip(popup.Placement, popup.PlacementGravity, popupCenterY, targetCenterY);
            var nextFlippedX = adjustment.HasFlag(PopupPositionerConstraintAdjustment.FlipX) &&
                               DetectHorizontalFlip(popup.Placement, popup.PlacementGravity, popupCenterX, targetCenterX);

            if (nextFlippedX == _flippedX && nextFlippedY == _flippedY)
            {
                return;
            }

            _flippedX = nextFlippedX;
            _flippedY = nextFlippedY;

            var updatedDelta = ComputeOffset(
                popup.Placement,
                popup.PlacementGravity,
                shadowPadding,
                baseOffset,
                flippedX: _flippedX,
                flippedY: _flippedY);

            ApplyDelta(updatedDelta);
        }

        public void Dispose()
        {
            popupRoot.PositionChanged -= OnPositionChanged;
            ApplyDelta(default);
        }

        private static bool DetectVerticalFlip(PlacementMode placement, PopupGravity gravity, double popupCenterY, double targetCenterY)
        {
            var prefersBelow = placement is PlacementMode.Bottom or PlacementMode.BottomEdgeAlignedLeft or PlacementMode.BottomEdgeAlignedRight
                || (placement == PlacementMode.AnchorAndGravity && gravity.HasFlag(PopupGravity.Bottom));
            var prefersAbove = placement is PlacementMode.Top or PlacementMode.TopEdgeAlignedLeft or PlacementMode.TopEdgeAlignedRight
                || (placement == PlacementMode.AnchorAndGravity && gravity.HasFlag(PopupGravity.Top));

            if (prefersBelow)
            {
                return popupCenterY < targetCenterY;
            }

            if (prefersAbove)
            {
                return popupCenterY > targetCenterY;
            }

            return false;
        }

        private static bool DetectHorizontalFlip(PlacementMode placement, PopupGravity gravity, double popupCenterX, double targetCenterX)
        {
            var prefersRight = placement is PlacementMode.Right or PlacementMode.RightEdgeAlignedTop or PlacementMode.RightEdgeAlignedBottom
                || (placement == PlacementMode.AnchorAndGravity && gravity.HasFlag(PopupGravity.Right));
            var prefersLeft = placement is PlacementMode.Left or PlacementMode.LeftEdgeAlignedTop or PlacementMode.LeftEdgeAlignedBottom
                || (placement == PlacementMode.AnchorAndGravity && gravity.HasFlag(PopupGravity.Left));

            if (prefersRight)
            {
                return popupCenterX < targetCenterX;
            }

            if (prefersLeft)
            {
                return popupCenterX > targetCenterX;
            }

            return false;
        }
    }
}
