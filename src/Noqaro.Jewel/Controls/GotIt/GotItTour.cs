using Avalonia.Controls;
using Avalonia.Input;
using Noqaro.Jewel.Icons;

namespace Noqaro.Jewel.Controls;

public enum GotItTourStatus
{
    Completed,
    Skipped,
    Cancelled,
}

public readonly record struct GotItTourResult(GotItTourStatus Status, int LastStepIndex, int TotalSteps)
{
    public bool IsCompleted => Status == GotItTourStatus.Completed;
}

public sealed record GotItStep
{
    public Control? Target { get; init; }
    public Func<Control?>? TargetResolver { get; init; }
    public string? Header { get; init; }
    public string? Text { get; init; }
    public Func<Control?>? BodyFactory { get; init; }
    public Func<Control?>? ImageFactory { get; init; }
    public IconKey? IconKey { get; init; }
    public string? LinkText { get; init; }
    public Uri? LinkUri { get; init; }
    public bool IsExternalLink { get; init; }
    public GotItPlacement Placement { get; init; } = GotItPlacement.Auto;
    public GotItHighlightMode? HighlightMode { get; init; }

    public Control? ResolveTarget() => Target ?? TargetResolver?.Invoke();
}

public sealed class GotItTour
{
    public GotItTour(IReadOnlyList<GotItStep> steps)
    {
        ArgumentNullException.ThrowIfNull(steps);
        Steps = steps;
    }

    public IReadOnlyList<GotItStep> Steps { get; }
    public GotItVariant Variant { get; init; } = GotItVariant.Tour;
    public GotItHighlightMode HighlightMode { get; init; } = GotItHighlightMode.Spotlight;
    public double ScrimOpacity { get; init; } = 0.32;
    public string NextButtonText { get; init; } = "Next";
    public string DoneButtonText { get; init; } = "Got It";
    public string? SkipAllButtonText { get; init; } = "Skip All";
    public bool AdvanceOnTargetClick { get; init; } = true;
    public bool FocusButtonOnStepChange { get; init; } = true;

    public async Task<GotItTourResult> RunAsync(CancellationToken cancellationToken = default)
    {
        if (Steps.Count == 0)
        {
            return new GotItTourResult(GotItTourStatus.Completed, -1, 0);
        }

        var sharedOverlay = new GotItSpotlightOverlay();
        var flyout = new GotItFlyout { CloseOnOutsideClick = false };
        var index = 0;
        var hasShownAny = false;

        try
        {
            while (index >= 0 && index < Steps.Count)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    return new GotItTourResult(GotItTourStatus.Cancelled, index, Steps.Count);
                }

                var step = Steps[index];
                var target = step.ResolveTarget();
                if (target is null || !target.IsEffectivelyVisible)
                {
                    index++;
                    continue;
                }

                target.BringIntoView();
                TopLevel.GetTopLevel(target)?.UpdateLayout();

                var isLast = index == Steps.Count - 1;
                var navigateBackward = false;

                flyout.Variant = Variant;
                flyout.StepText = Steps.Count > 1 ? $"{index + 1}/{Steps.Count}" : "01";
                flyout.IconKey = step.IconKey;
                flyout.Header = step.Header;
                flyout.Text = step.Text;
                flyout.BodyContent = step.BodyFactory?.Invoke();
                flyout.ImageContent = step.ImageFactory?.Invoke();
                flyout.LinkText = step.LinkText;
                flyout.LinkUri = step.LinkUri;
                flyout.IsExternalLink = step.IsExternalLink;
                flyout.BalloonPlacement = step.Placement;
                flyout.HighlightMode = step.HighlightMode ?? HighlightMode;
                flyout.ScrimOpacity = ScrimOpacity;
                flyout.ButtonText = isLast ? DoneButtonText : NextButtonText;
                flyout.SecondaryButtonText = isLast ? null : SkipAllButtonText;
                flyout.CloseOnTargetClick = AdvanceOnTargetClick;

                var reason = await flyout.ShowSessionAsync(
                    target,
                    sharedOverlay,
                    animateMorph: hasShownAny,
                    focusPrimary: FocusButtonOnStepChange && hasShownAny,
                    previewKeyHandler: e =>
                    {
                        if (e.KeyModifiers != KeyModifiers.None)
                        {
                            return false;
                        }

                        if (e.Key == Key.Right)
                        {
                            flyout.CloseWithReason(GotItCloseReason.Acknowledged);
                            e.Handled = true;
                            return true;
                        }

                        if (e.Key == Key.Left && index > 0)
                        {
                            navigateBackward = true;
                            flyout.CloseWithReason(GotItCloseReason.Acknowledged);
                            e.Handled = true;
                            return true;
                        }

                        return false;
                    },
                    cancellationToken);

                hasShownAny = true;

                if (navigateBackward)
                {
                    index--;
                    continue;
                }

                switch (reason)
                {
                    case GotItCloseReason.Acknowledged:
                    case GotItCloseReason.TargetClicked:
                        if (isLast)
                        {
                            return new GotItTourResult(GotItTourStatus.Completed, index, Steps.Count);
                        }

                        index++;
                        break;

                    case GotItCloseReason.SecondaryAction:
                        return new GotItTourResult(GotItTourStatus.Skipped, index, Steps.Count);

                    default:
                        return new GotItTourResult(GotItTourStatus.Cancelled, index, Steps.Count);
                }
            }

            return new GotItTourResult(GotItTourStatus.Completed, Math.Max(0, Steps.Count - 1), Steps.Count);
        }
        finally
        {
            flyout.ImageContent = null;
            flyout.BodyContent = null;
            sharedOverlay.Detach();
        }
    }
}
