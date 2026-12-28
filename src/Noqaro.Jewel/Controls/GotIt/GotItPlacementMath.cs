using Avalonia;
using Avalonia.Controls;
using Noqaro.Jewel.Primitives;

namespace Noqaro.Jewel.Controls;

internal readonly record struct GotItResolvedPlacement(
    PlacementMode Mode,
    BalloonDirection Arrow,
    bool IsVertical,
    double HorizontalOffset,
    double VerticalOffset);

internal readonly record struct GotItArrowUpdate(
    BalloonDirection Arrow,
    double AlignmentRatio);

internal static class GotItPlacementMath
{
    internal const double HighlightedGap = 10.0;
    internal const double PlainGap = 5.0;

    public static GotItResolvedPlacement Resolve(
        GotItPlacement requested,
        Rect? targetInHost,
        Size hostSize,
        bool autoTrackArrow,
        bool hasHighlight)
    {
        var gap = hasHighlight ? HighlightedGap : PlainGap;

        if (requested == GotItPlacement.Left)
        {
            return new GotItResolvedPlacement(PlacementMode.Left, BalloonDirection.Right, false, -gap, 0);
        }

        if (requested == GotItPlacement.Right)
        {
            return new GotItResolvedPlacement(PlacementMode.Right, BalloonDirection.Left, false, gap, 0);
        }

        var preferTop = requested == GotItPlacement.Top;
        var alignRight = false;

        if (targetInHost is { } rect && hostSize.Width > 0 && hostSize.Height > 0)
        {
            var spaceBelow = hostSize.Height - rect.Bottom;
            var spaceAbove = rect.Top;

            preferTop = requested switch
            {
                GotItPlacement.Auto => spaceBelow < 185 && spaceAbove > spaceBelow,
                GotItPlacement.Bottom => spaceBelow < 120 && spaceAbove > spaceBelow + 40,
                GotItPlacement.Top => !(spaceAbove < 120 && spaceBelow > spaceAbove + 40),
                _ => preferTop,
            };

            if (autoTrackArrow)
            {
                alignRight = rect.Center.X > hostSize.Width * 0.62;
            }
        }

        var arrow = preferTop ? BalloonDirection.Bottom : BalloonDirection.Top;
        var verticalOffset = preferTop ? -gap : gap;

        var mode = (autoTrackArrow, preferTop, alignRight) switch
        {
            (false, true, _) => PlacementMode.Top,
            (false, false, _) => PlacementMode.Bottom,
            (true, true, true) => PlacementMode.TopEdgeAlignedRight,
            (true, true, false) => PlacementMode.TopEdgeAlignedLeft,
            (true, false, true) => PlacementMode.BottomEdgeAlignedRight,
            (true, false, false) => PlacementMode.BottomEdgeAlignedLeft,
        };

        return new GotItResolvedPlacement(mode, arrow, true, 0, verticalOffset);
    }

    public static GotItArrowUpdate ComputeArrow(Point targetCenterInPresenter, Size presenterSize, bool isVertical)
    {
        if (isVertical)
        {
            var arrow = targetCenterInPresenter.Y > presenterSize.Height * 0.5
                ? BalloonDirection.Bottom
                : BalloonDirection.Top;
            var ratio = Math.Clamp(targetCenterInPresenter.X / Math.Max(1.0, presenterSize.Width), 0.0, 1.0);
            return new GotItArrowUpdate(arrow, ratio);
        }

        var hArrow = targetCenterInPresenter.X > presenterSize.Width * 0.5
            ? BalloonDirection.Right
            : BalloonDirection.Left;
        var hRatio = Math.Clamp(targetCenterInPresenter.Y / Math.Max(1.0, presenterSize.Height), 0.0, 1.0);
        return new GotItArrowUpdate(hArrow, hRatio);
    }
}
