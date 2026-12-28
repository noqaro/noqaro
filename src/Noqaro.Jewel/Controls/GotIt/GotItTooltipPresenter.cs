using System.Windows.Input;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Metadata;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Media;
using Noqaro.Jewel.Icons;
using Noqaro.Jewel.Primitives;

namespace Noqaro.Jewel.Controls;

[TemplatePart("PART_Balloon", typeof(BalloonBorder))]
[TemplatePart("PART_BodyText", typeof(GotItRichTextBlock))]
[TemplatePart("PART_GotItButton", typeof(Button))]
[TemplatePart("PART_SecondaryButton", typeof(Button))]
[TemplatePart("PART_LinkButton", typeof(HyperlinkButton))]
[PseudoClasses(":tour")]
public class GotItTooltipPresenter : TemplatedControl
{
    public static readonly StyledProperty<GotItVariant> VariantProperty =
        AvaloniaProperty.Register<GotItTooltipPresenter, GotItVariant>(nameof(Variant), GotItVariant.Default);
    public static readonly StyledProperty<string?> StepTextProperty =
        AvaloniaProperty.Register<GotItTooltipPresenter, string?>(nameof(StepText));
    public static readonly StyledProperty<IconKey?> IconKeyProperty =
        AvaloniaProperty.Register<GotItTooltipPresenter, IconKey?>(nameof(IconKey));
    public static readonly StyledProperty<string?> HeaderProperty =
        AvaloniaProperty.Register<GotItTooltipPresenter, string?>(nameof(Header));
    public static readonly StyledProperty<string?> TextProperty =
        AvaloniaProperty.Register<GotItTooltipPresenter, string?>(nameof(Text));
    public static readonly StyledProperty<object?> BodyContentProperty =
        AvaloniaProperty.Register<GotItTooltipPresenter, object?>(nameof(BodyContent));
    public static readonly StyledProperty<object?> ImageContentProperty =
        AvaloniaProperty.Register<GotItTooltipPresenter, object?>(nameof(ImageContent));
    public static readonly StyledProperty<string?> LinkTextProperty =
        AvaloniaProperty.Register<GotItTooltipPresenter, string?>(nameof(LinkText));
    public static readonly StyledProperty<Uri?> LinkUriProperty =
        AvaloniaProperty.Register<GotItTooltipPresenter, Uri?>(nameof(LinkUri));
    public static readonly StyledProperty<bool> IsExternalLinkProperty =
        AvaloniaProperty.Register<GotItTooltipPresenter, bool>(nameof(IsExternalLink));
    public static readonly StyledProperty<string> ButtonTextProperty =
        AvaloniaProperty.Register<GotItTooltipPresenter, string>(nameof(ButtonText), "Got It");
    public static readonly StyledProperty<string?> SecondaryButtonTextProperty =
        AvaloniaProperty.Register<GotItTooltipPresenter, string?>(nameof(SecondaryButtonText));
    public static readonly StyledProperty<ICommand?> GotItCommandProperty =
        AvaloniaProperty.Register<GotItTooltipPresenter, ICommand?>(nameof(GotItCommand));
    public static readonly StyledProperty<ICommand?> SecondaryCommandProperty =
        AvaloniaProperty.Register<GotItTooltipPresenter, ICommand?>(nameof(SecondaryCommand));
    public static readonly StyledProperty<bool> HasTimeoutProperty =
        AvaloniaProperty.Register<GotItTooltipPresenter, bool>(nameof(HasTimeout));
    public static readonly StyledProperty<IBrush?> StepForegroundProperty =
        AvaloniaProperty.Register<GotItTooltipPresenter, IBrush?>(nameof(StepForeground));
    public static readonly StyledProperty<IBrush?> LinkForegroundProperty =
        AvaloniaProperty.Register<GotItTooltipPresenter, IBrush?>(nameof(LinkForeground));
    public static readonly StyledProperty<IBrush?> ActionButtonBackgroundProperty =
        AvaloniaProperty.Register<GotItTooltipPresenter, IBrush?>(nameof(ActionButtonBackground));
    public static readonly StyledProperty<IBrush?> ActionButtonBorderBrushProperty =
        AvaloniaProperty.Register<GotItTooltipPresenter, IBrush?>(nameof(ActionButtonBorderBrush));
    public static readonly StyledProperty<BalloonDirection> ArrowDirectionProperty =
        BalloonBorder.ArrowDirectionProperty.AddOwner<GotItTooltipPresenter>();
    public static readonly StyledProperty<double> ArrowAlignmentRatioProperty =
        BalloonBorder.ArrowAlignmentRatioProperty.AddOwner<GotItTooltipPresenter>(new StyledPropertyMetadata<double>(0.5));
    public static readonly StyledProperty<double> ArrowOffsetProperty =
        BalloonBorder.ArrowOffsetProperty.AddOwner<GotItTooltipPresenter>();

    public static readonly RoutedEvent<RoutedEventArgs> GotItClickedEvent =
        RoutedEvent.Register<GotItTooltipPresenter, RoutedEventArgs>(nameof(GotItClicked), RoutingStrategies.Bubble);
    public static readonly RoutedEvent<RoutedEventArgs> SecondaryClickedEvent =
        RoutedEvent.Register<GotItTooltipPresenter, RoutedEventArgs>(nameof(SecondaryClicked), RoutingStrategies.Bubble);
    public static readonly RoutedEvent<RoutedEventArgs> LinkClickedEvent =
        RoutedEvent.Register<GotItTooltipPresenter, RoutedEventArgs>(nameof(LinkClicked), RoutingStrategies.Bubble);

    private Button? _gotItButton;
    private Button? _secondaryButton;
    private HyperlinkButton? _linkButton;

    static GotItTooltipPresenter()
    {
        VariantProperty.Changed.AddClassHandler<GotItTooltipPresenter>((p, _) => p.PseudoClasses.Set(":tour", p.Variant == GotItVariant.Tour));
        HeaderProperty.Changed.AddClassHandler<GotItTooltipPresenter>((p, _) => p.SyncAccessibleName());
        IsExternalLinkProperty.Changed.AddClassHandler<GotItTooltipPresenter>((p, _) => p.SyncExternalLinkClass());
        LinkUriProperty.Changed.AddClassHandler<GotItTooltipPresenter>((p, _) => p.SyncExternalLinkClass());
    }

    public event EventHandler<RoutedEventArgs>? GotItClicked { add => AddHandler(GotItClickedEvent, value); remove => RemoveHandler(GotItClickedEvent, value); }
    public event EventHandler<RoutedEventArgs>? SecondaryClicked { add => AddHandler(SecondaryClickedEvent, value); remove => RemoveHandler(SecondaryClickedEvent, value); }
    public event EventHandler<RoutedEventArgs>? LinkClicked { add => AddHandler(LinkClickedEvent, value); remove => RemoveHandler(LinkClickedEvent, value); }

    public GotItVariant Variant { get => GetValue(VariantProperty); set => SetValue(VariantProperty, value); }
    public string? StepText { get => GetValue(StepTextProperty); set => SetValue(StepTextProperty, value); }
    public IconKey? IconKey { get => GetValue(IconKeyProperty); set => SetValue(IconKeyProperty, value); }
    public string? Header { get => GetValue(HeaderProperty); set => SetValue(HeaderProperty, value); }
    public string? Text { get => GetValue(TextProperty); set => SetValue(TextProperty, value); }
    public object? BodyContent { get => GetValue(BodyContentProperty); set => SetValue(BodyContentProperty, value); }
    public object? ImageContent { get => GetValue(ImageContentProperty); set => SetValue(ImageContentProperty, value); }
    public string? LinkText { get => GetValue(LinkTextProperty); set => SetValue(LinkTextProperty, value); }
    public Uri? LinkUri { get => GetValue(LinkUriProperty); set => SetValue(LinkUriProperty, value); }
    public bool IsExternalLink { get => GetValue(IsExternalLinkProperty); set => SetValue(IsExternalLinkProperty, value); }
    public string ButtonText { get => GetValue(ButtonTextProperty); set => SetValue(ButtonTextProperty, value); }
    public string? SecondaryButtonText { get => GetValue(SecondaryButtonTextProperty); set => SetValue(SecondaryButtonTextProperty, value); }
    public ICommand? GotItCommand { get => GetValue(GotItCommandProperty); set => SetValue(GotItCommandProperty, value); }
    public ICommand? SecondaryCommand { get => GetValue(SecondaryCommandProperty); set => SetValue(SecondaryCommandProperty, value); }
    public bool HasTimeout { get => GetValue(HasTimeoutProperty); set => SetValue(HasTimeoutProperty, value); }
    public IBrush? StepForeground { get => GetValue(StepForegroundProperty); set => SetValue(StepForegroundProperty, value); }
    public IBrush? LinkForeground { get => GetValue(LinkForegroundProperty); set => SetValue(LinkForegroundProperty, value); }
    public IBrush? ActionButtonBackground { get => GetValue(ActionButtonBackgroundProperty); set => SetValue(ActionButtonBackgroundProperty, value); }
    public IBrush? ActionButtonBorderBrush { get => GetValue(ActionButtonBorderBrushProperty); set => SetValue(ActionButtonBorderBrushProperty, value); }
    public BalloonDirection ArrowDirection { get => GetValue(ArrowDirectionProperty); set => SetValue(ArrowDirectionProperty, value); }
    public double ArrowAlignmentRatio { get => GetValue(ArrowAlignmentRatioProperty); set => SetValue(ArrowAlignmentRatioProperty, value); }
    public double ArrowOffset { get => GetValue(ArrowOffsetProperty); set => SetValue(ArrowOffsetProperty, value); }

    public void FocusPrimaryButton() => _gotItButton?.Focus();

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        if (_gotItButton is not null) _gotItButton.Click -= OnGotItButtonClick;
        if (_secondaryButton is not null) _secondaryButton.Click -= OnSecondaryButtonClick;
        if (_linkButton is not null) _linkButton.Click -= OnLinkButtonClick;

        base.OnApplyTemplate(e);

        _gotItButton = e.NameScope.Find<Button>("PART_GotItButton");
        _secondaryButton = e.NameScope.Find<Button>("PART_SecondaryButton");
        _linkButton = e.NameScope.Find<HyperlinkButton>("PART_LinkButton");

        if (_gotItButton is not null) _gotItButton.Click += OnGotItButtonClick;
        if (_secondaryButton is not null) _secondaryButton.Click += OnSecondaryButtonClick;
        if (_linkButton is not null) _linkButton.Click += OnLinkButtonClick;

        PseudoClasses.Set(":tour", Variant == GotItVariant.Tour);
        SyncAccessibleName();
        SyncExternalLinkClass();
    }

    private void SyncAccessibleName()
    {
        if (!string.IsNullOrWhiteSpace(Header))
        {
            AutomationProperties.SetName(this, Header);
        }
    }

    private void SyncExternalLinkClass()
    {
        if (_linkButton is null)
        {
            return;
        }

        var showExternal = IsExternalLink
            || (LinkUri is { IsAbsoluteUri: true } uri
                && (uri.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase)
                    || uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase)));
        _linkButton.Classes.Set("external", showExternal);
    }

    private void OnGotItButtonClick(object? sender, RoutedEventArgs e)
    {
        if (GotItCommand is { } command && command.CanExecute(null))
        {
            command.Execute(null);
        }

        RaiseEvent(new RoutedEventArgs(GotItClickedEvent, this));
    }

    private void OnSecondaryButtonClick(object? sender, RoutedEventArgs e)
    {
        if (SecondaryCommand is { } command && command.CanExecute(null))
        {
            command.Execute(null);
        }

        RaiseEvent(new RoutedEventArgs(SecondaryClickedEvent, this));
    }

    private void OnLinkButtonClick(object? sender, RoutedEventArgs e) =>
        RaiseEvent(new RoutedEventArgs(LinkClickedEvent, this));
}
