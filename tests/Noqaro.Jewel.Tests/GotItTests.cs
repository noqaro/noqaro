using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Noqaro.Jewel.Controls;
using Noqaro.Jewel.Themes;
using Xunit;

namespace Noqaro.Jewel.Tests;

public sealed class GotItTests
{
    [Fact]
    public void RichTextFormatter_Tokenizes_Kbd_InlineCode_And_Bold()
    {
        var segments = GotItRichTextFormatter.Tokenize(
            "Press <kbd>Primary+Shift+P</kbd> and type `>` for **commands**.");

        Assert.Equal(7, segments.Count);
        Assert.Equal(new GotItTextSegment(GotItTextSegmentKind.Plain, "Press "), segments[0]);
        Assert.Equal(new GotItTextSegment(GotItTextSegmentKind.Kbd, "Primary+Shift+P"), segments[1]);
        Assert.Equal(new GotItTextSegment(GotItTextSegmentKind.Plain, " and type "), segments[2]);
        Assert.Equal(new GotItTextSegment(GotItTextSegmentKind.InlineCode, ">"), segments[3]);
        Assert.Equal(new GotItTextSegment(GotItTextSegmentKind.Plain, " for "), segments[4]);
        Assert.Equal(new GotItTextSegment(GotItTextSegmentKind.Bold, "commands"), segments[5]);
        Assert.Equal(new GotItTextSegment(GotItTextSegmentKind.Plain, "."), segments[6]);

        // Unclosed tokens degrade safely to literal plain text
        var unclosed = GotItRichTextFormatter.Tokenize("Literal `backtick and <kbd>unclosed");
        Assert.Single(unclosed);
        Assert.Equal(GotItTextSegmentKind.Plain, unclosed[0].Kind);
    }

    [Fact]
    public void PlacementMath_AutoFlips_Near_Bottom_And_Aligns_Right_Near_Right_Edge()
    {
        var host = new Size(1000, 600);

        // Top-left target -> BottomEdgeAlignedLeft with Top arrow and highlighted gap
        var topLeft = GotItPlacementMath.Resolve(GotItPlacement.Auto, new Rect(20, 40, 80, 28), host, autoTrackArrow: true, hasHighlight: true);
        Assert.Equal(PlacementMode.BottomEdgeAlignedLeft, topLeft.Mode);
        Assert.Equal(Noqaro.Jewel.Primitives.BalloonDirection.Top, topLeft.Arrow);
        Assert.Equal(GotItPlacementMath.HighlightedGap, topLeft.VerticalOffset);

        // Bottom-right target -> auto-flips to TopEdgeAlignedRight with Bottom arrow and negative gap
        var bottomRight = GotItPlacementMath.Resolve(GotItPlacement.Auto, new Rect(860, 540, 80, 28), host, autoTrackArrow: true, hasHighlight: false);
        Assert.Equal(PlacementMode.TopEdgeAlignedRight, bottomRight.Mode);
        Assert.Equal(Noqaro.Jewel.Primitives.BalloonDirection.Bottom, bottomRight.Arrow);
        Assert.Equal(-GotItPlacementMath.PlainGap, bottomRight.VerticalOffset);

        // Arrow projection computes exact ratio and flips side if OS flipped popup above target
        var arrowBelow = GotItPlacementMath.ComputeArrow(new Point(240, 180), new Size(300, 120), isVertical: true);
        Assert.Equal(Noqaro.Jewel.Primitives.BalloonDirection.Bottom, arrowBelow.Arrow);
        Assert.Equal(0.8, arrowBelow.AlignmentRatio, precision: 2);
    }

    [AvaloniaFact]
    public void GotItTokens_Separate_Charcoal_LightDark_From_Indigo_Tour_And_Render_Inline_Kbd()
    {
        var host = new Border();
        var lightCharcoal = Assert.IsAssignableFrom<ISolidColorBrush>(host.TryFindJewelBrush("JewelGotItBackgroundBrush", ThemeVariant.Light));
        var darkCharcoal = Assert.IsAssignableFrom<ISolidColorBrush>(host.TryFindJewelBrush("JewelGotItBackgroundBrush", ThemeVariant.Dark));
        var tourIndigo = Assert.IsAssignableFrom<ISolidColorBrush>(host.TryFindJewelBrush("JewelGotItTourBackgroundBrush", ThemeVariant.Dark));

        Assert.NotEqual(lightCharcoal.Color, darkCharcoal.Color);
        Assert.NotEqual(darkCharcoal.Color, tourIndigo.Color);

        var presenter = new GotItTooltipPresenter
        {
            Variant = GotItVariant.Tour,
            StepText = "1/3",
            Header = "Run Widget",
            Text = "Press <kbd>Shift+F10</kbd> or type `run`.",
            ImageContent = new Border { Width = 120, Height = 60 },
        };

        var win = new Window { Content = presenter, Width = 360, Height = 260 };
        win.Show();
        Dispatcher.UIThread.RunJobs();

        var resolvedBg = Assert.IsAssignableFrom<ISolidColorBrush>(presenter.Background);
        Assert.Equal(tourIndigo.Color, resolvedBg.Color);

        var richBody = presenter.GetVisualDescendants().OfType<GotItRichTextBlock>().Single();
        Assert.Equal(["Shift", "F10"], richBody.RenderedKeyCaps);
        Assert.True(richBody.Bounds.Height > 20);

        win.Close();
    }

    [AvaloniaFact]
    public void SpotlightOverlay_Sniffs_Concentric_Capsule_Radius_And_Passes_HitTest_Inside_Hole()
    {
        var button = new Button { Content = "Standard", HorizontalAlignment = HorizontalAlignment.Left };
        var chip = new Chip { Content = "Capsule", HorizontalAlignment = HorizontalAlignment.Right };
        var panel = new Grid
        {
            Margin = new Thickness(24),
            Children = { button, chip },
        };

        var win = new Window { Content = panel, Width = 420, Height = 240 };
        win.Show();
        Dispatcher.UIThread.RunJobs();

        var overlay = new GotItSpotlightOverlay();
        Assert.True(overlay.AttachOrTransition(button, GotItHighlightMode.Spotlight, GotItVariant.Tour, 0.32, animateMorph: false));
        Dispatcher.UIThread.RunJobs();

        var btnHole = overlay.CurrentHoleRect;
        Assert.True(btnHole.Width > button.Bounds.Width);
        Assert.InRange(overlay.CurrentHoleRadius, 6.0, 9.0);

        // Inside hole -> HitTest is false (pass-through to target); outside hole -> HitTest is true (scrim)
        Assert.False(overlay.HitTest(btnHole.Center));
        Assert.True(overlay.HitTest(new Point(win.Width - 4, win.Height - 4)));

        // Transitioning to a 999px Chip resolves concentric capsule radius
        Assert.True(overlay.AttachOrTransition(chip, GotItHighlightMode.Spotlight, GotItVariant.Tour, 0.32, animateMorph: false));
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(999.0, overlay.CurrentHoleRadius);

        overlay.Detach();
        win.Close();
    }

    [AvaloniaFact]
    public async Task GotItTour_Steps_Through_Targets_And_Supports_SkipAll()
    {
        var btn1 = new Button { Content = "Step 1", HorizontalAlignment = HorizontalAlignment.Left };
        var btn2 = new Chip { Content = "Step 2", HorizontalAlignment = HorizontalAlignment.Center };
        var btn3 = new Button { Content = "Step 3", HorizontalAlignment = HorizontalAlignment.Right };

        var root = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 24,
            Margin = new Thickness(20),
            Children = { btn1, btn2, btn3 },
        };

        var win = new Window { Content = root, Width = 500, Height = 300 };
        win.Show();
        Dispatcher.UIThread.RunJobs();

        var factoryCalls = 0;
        var tour = new GotItTour(
        [
            new GotItStep
            {
                Target = btn1,
                Header = "First",
                Text = "Step one",
                ImageFactory = () =>
                {
                    factoryCalls++;
                    return new Border { Width = 140, Height = 64 };
                },
            },
            new GotItStep { Target = btn2, Header = "Second", Text = "Step two" },
            new GotItStep { Target = btn3, Header = "Third", Text = "Step three" },
        ]);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var tourTask = tour.RunAsync(cts.Token);
        Dispatcher.UIThread.RunJobs();

        // Advance Step 1 -> Step 2, then press Left back to Step 1 (re-mounting sharedIllustration Border!)
        win.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Right });
        Dispatcher.UIThread.RunJobs();
        Assert.False(tourTask.IsCompleted);

        win.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Left });
        Dispatcher.UIThread.RunJobs();
        Assert.False(tourTask.IsCompleted);

        // Advance Step 1 -> Step 2 -> Step 3 -> Complete
        win.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Right });
        Dispatcher.UIThread.RunJobs();
        win.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Right });
        Dispatcher.UIThread.RunJobs();
        Assert.False(tourTask.IsCompleted);

        // Complete Step 3
        win.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Right });
        Dispatcher.UIThread.RunJobs();

        var result = await tourTask;
        Assert.Equal(GotItTourStatus.Completed, result.Status);
        Assert.Equal(2, result.LastStepIndex);

        // Re-running the exact same tour instance invokes ImageFactory freshly without visual-parent conflicts
        var rerunTask = tour.RunAsync(cts.Token);
        Dispatcher.UIThread.RunJobs();
        win.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
        Dispatcher.UIThread.RunJobs();
        var rerunResult = await rerunTask;
        Assert.Equal(GotItTourStatus.Cancelled, rerunResult.Status);
        Assert.Equal(3, factoryCalls);

        // Verify Skip All status via SecondaryAction
        GotItFlyout? capturedFlyout = null;
        var singleFlyout = new GotItFlyout
        {
            Variant = GotItVariant.Tour,
            Header = "Skippable",
            SecondaryButtonText = "Skip All",
        };
        capturedFlyout = singleFlyout;
        var showTask = capturedFlyout.ShowAsync(btn1);
        Dispatcher.UIThread.RunJobs();
        capturedFlyout.CloseWithReason(GotItCloseReason.SecondaryAction);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(GotItCloseReason.SecondaryAction, await showTask);

        win.Close();
    }
}
