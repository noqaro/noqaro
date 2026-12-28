using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives.PopupPositioning;
using Noqaro.Jewel.Primitives;
using Xunit;

namespace Noqaro.Jewel.Tests;

public sealed class PopupShadowCompensationTests
{
    private static readonly Thickness ShadowPadding = new(12, 6, 12, 18);

    [Theory]
    [InlineData(PlacementMode.BottomEdgeAlignedLeft, -12, -6)]
    [InlineData(PlacementMode.BottomEdgeAlignedRight, 12, -6)]
    [InlineData(PlacementMode.Bottom, 0, -6)]
    [InlineData(PlacementMode.TopEdgeAlignedLeft, -12, 18)]
    [InlineData(PlacementMode.TopEdgeAlignedRight, 12, 18)]
    [InlineData(PlacementMode.Top, 0, 18)]
    [InlineData(PlacementMode.RightEdgeAlignedTop, -12, -6)]
    [InlineData(PlacementMode.RightEdgeAlignedBottom, -12, 18)]
    [InlineData(PlacementMode.Right, -12, 6)]
    [InlineData(PlacementMode.LeftEdgeAlignedTop, 12, -6)]
    [InlineData(PlacementMode.LeftEdgeAlignedBottom, 12, 18)]
    [InlineData(PlacementMode.Left, 12, 6)]
    [InlineData(PlacementMode.Pointer, -12, -6)]
    [InlineData(PlacementMode.Center, 0, 6)]
    public void ComputeOffset_MatchesCardEdgeAlignment(PlacementMode mode, double expectedX, double expectedY)
    {
        var delta = PopupShadowCompensation.ComputeOffset(mode, PopupGravity.None, ShadowPadding);

        Assert.Equal(expectedX, delta.X);
        Assert.Equal(expectedY, delta.Y);
    }

    [Fact]
    public void ComputeOffset_AnchorAndGravity_RespectsGravityDirections()
    {
        Assert.Equal(
            new Vector(-12, -6),
            PopupShadowCompensation.ComputeOffset(PlacementMode.AnchorAndGravity, PopupGravity.BottomRight, ShadowPadding));

        Assert.Equal(
            new Vector(12, 18),
            PopupShadowCompensation.ComputeOffset(PlacementMode.AnchorAndGravity, PopupGravity.TopLeft, ShadowPadding));
    }

    [Fact]
    public void ComputeOffset_ZeroPadding_ReturnsZero()
    {
        var delta = PopupShadowCompensation.ComputeOffset(PlacementMode.BottomEdgeAlignedLeft, PopupGravity.None, default);

        Assert.Equal(default, delta);
    }

    [Fact]
    public void ComputeOffset_WhenFlippedVertically_UsesOppositeShadowPaddingAndMirrorsBaseGap()
    {
        // Menu with Placement=BottomEdgeAlignedLeft and VerticalOffset=+2 flips above target:
        // Net offset should be (-2 + 18) = +16 => delta from +2 is +14.
        var flippedMenu = PopupShadowCompensation.ComputeOffset(
            PlacementMode.BottomEdgeAlignedLeft,
            PopupGravity.None,
            ShadowPadding,
            baseOffset: new Vector(0, 2),
            flippedY: true);

        Assert.Equal(new Vector(-12, 14), flippedMenu);

        // ValidationTooltip with Placement=TopEdgeAlignedLeft and VerticalOffset=-4 flips below target:
        // Net offset should be (+4 - 6) = -2 => delta from -4 is +2.
        var flippedTooltip = PopupShadowCompensation.ComputeOffset(
            PlacementMode.TopEdgeAlignedLeft,
            PopupGravity.None,
            ShadowPadding,
            baseOffset: new Vector(0, -4),
            flippedY: true);

        Assert.Equal(new Vector(-12, 2), flippedTooltip);
    }

    [Fact]
    public void ComputeOffset_WhenFlippedHorizontally_UsesOppositeShadowPaddingAndMirrorsBaseGap()
    {
        // Submenu with Placement=RightEdgeAlignedTop and HorizontalOffset=+4 flips left:
        // Net offset should be (-4 + 12) = +8 => delta from +4 is +4.
        var flippedSubmenu = PopupShadowCompensation.ComputeOffset(
            PlacementMode.RightEdgeAlignedTop,
            PopupGravity.None,
            ShadowPadding,
            baseOffset: new Vector(4, -7),
            flippedX: true);

        Assert.Equal(new Vector(4, -6), flippedSubmenu);
    }

    [Fact]
    public void IsPointInShadowMargin_DistinguishesTransparentShadowFromCardBody()
    {
        var rootSize = new Size(224, 124); // card is 200x100 at (12, 6)

        Assert.True(PopupShadowCompensation.IsPointInShadowMargin(new Point(5, 20), rootSize, ShadowPadding));
        Assert.True(PopupShadowCompensation.IsPointInShadowMargin(new Point(50, 3), rootSize, ShadowPadding));
        Assert.True(PopupShadowCompensation.IsPointInShadowMargin(new Point(50, 110), rootSize, ShadowPadding));
        Assert.True(PopupShadowCompensation.IsPointInShadowMargin(new Point(215, 50), rootSize, ShadowPadding));

        Assert.False(PopupShadowCompensation.IsPointInShadowMargin(new Point(12, 6), rootSize, ShadowPadding));
        Assert.False(PopupShadowCompensation.IsPointInShadowMargin(new Point(100, 50), rootSize, ShadowPadding));
    }
}
