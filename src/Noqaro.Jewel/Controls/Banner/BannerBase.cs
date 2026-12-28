using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Metadata;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Noqaro.Jewel.Icons;

namespace Noqaro.Jewel.Controls;

[TemplatePart("PART_CloseButton", typeof(Button))]
[PseudoClasses(":info", ":success", ":warning", ":error")]
public abstract class BannerBase : ContentControl
{
    public static readonly StyledProperty<BannerSeverity> SeverityProperty =
        AvaloniaProperty.Register<BannerBase, BannerSeverity>(nameof(Severity), BannerSeverity.Information);

    public static readonly StyledProperty<string?> HeaderProperty =
        AvaloniaProperty.Register<BannerBase, string?>(nameof(Header));

    public static readonly StyledProperty<string?> TextProperty =
        AvaloniaProperty.Register<BannerBase, string?>(nameof(Text));

    public static readonly StyledProperty<object?> ActionsContentProperty =
        AvaloniaProperty.Register<BannerBase, object?>(nameof(ActionsContent));

    public static readonly StyledProperty<bool> IsClosableProperty =
        AvaloniaProperty.Register<BannerBase, bool>(nameof(IsClosable));

    public static readonly DirectProperty<BannerBase, IconKey> SeverityIconProperty =
        AvaloniaProperty.RegisterDirect<BannerBase, IconKey>(
            nameof(SeverityIcon),
            o => o.SeverityIcon);

    public static readonly RoutedEvent<RoutedEventArgs> ClosedEvent =
        RoutedEvent.Register<BannerBase, RoutedEventArgs>(nameof(Closed), RoutingStrategies.Bubble);

    private Button? _closeButton;
    private IconKey _severityIcon = AllIconsKeys.Status.Info;

    static BannerBase()
    {
        SeverityProperty.Changed.AddClassHandler<BannerBase>((b, _) => b.UpdateSeverityState());
    }

    protected BannerBase()
    {
        UpdateSeverityState();
    }

    public event EventHandler<RoutedEventArgs>? Closed
    {
        add => AddHandler(ClosedEvent, value);
        remove => RemoveHandler(ClosedEvent, value);
    }

    public BannerSeverity Severity
    {
        get => GetValue(SeverityProperty);
        set => SetValue(SeverityProperty, value);
    }

    public string? Header
    {
        get => GetValue(HeaderProperty);
        set => SetValue(HeaderProperty, value);
    }

    public string? Text
    {
        get => GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    public object? ActionsContent
    {
        get => GetValue(ActionsContentProperty);
        set => SetValue(ActionsContentProperty, value);
    }

    public bool IsClosable
    {
        get => GetValue(IsClosableProperty);
        set => SetValue(IsClosableProperty, value);
    }

    public IconKey SeverityIcon => _severityIcon;

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        if (_closeButton is not null)
        {
            _closeButton.Click -= OnCloseClick;
        }

        base.OnApplyTemplate(e);
        _closeButton = e.NameScope.Find<Button>("PART_CloseButton");
        if (_closeButton is not null)
        {
            _closeButton.Click += OnCloseClick;
        }

        UpdateSeverityState();
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e)
    {
        IsVisible = false;
        RaiseEvent(new RoutedEventArgs(ClosedEvent, this));
    }

    private void UpdateSeverityState()
    {
        var s = Severity;
        PseudoClasses.Set(":info", s == BannerSeverity.Information);
        PseudoClasses.Set(":success", s == BannerSeverity.Success);
        PseudoClasses.Set(":warning", s == BannerSeverity.Warning);
        PseudoClasses.Set(":error", s == BannerSeverity.Error);

        var nextIcon = s switch
        {
            BannerSeverity.Success => AllIconsKeys.Status.Success,
            BannerSeverity.Warning => AllIconsKeys.Status.Warning,
            BannerSeverity.Error => AllIconsKeys.Status.Error,
            _ => AllIconsKeys.Status.Info,
        };
        SetAndRaise(SeverityIconProperty, ref _severityIcon, nextIcon);
    }
}
