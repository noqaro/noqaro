using System.Windows.Input;
using Avalonia;
using Avalonia.Controls.Primitives;
using Noqaro.Jewel.Icons;

namespace Noqaro.Jewel.Controls;

public class NotificationBalloon : TemplatedControl
{
    public static readonly StyledProperty<BannerSeverity> SeverityProperty =
        AvaloniaProperty.Register<NotificationBalloon, BannerSeverity>(nameof(Severity), BannerSeverity.Information);

    public static readonly StyledProperty<bool> IsOngoingProperty =
        AvaloniaProperty.Register<NotificationBalloon, bool>(nameof(IsOngoing));

    public static readonly StyledProperty<double?> ProgressProperty =
        AvaloniaProperty.Register<NotificationBalloon, double?>(nameof(Progress));

    public static readonly StyledProperty<string?> ProgressTextProperty =
        AvaloniaProperty.Register<NotificationBalloon, string?>(nameof(ProgressText));

    public static readonly StyledProperty<string?> TitleProperty =
        AvaloniaProperty.Register<NotificationBalloon, string?>(nameof(Title));

    public static readonly StyledProperty<string?> MessageProperty =
        AvaloniaProperty.Register<NotificationBalloon, string?>(nameof(Message));

    public static readonly StyledProperty<string?> SourceTextProperty =
        AvaloniaProperty.Register<NotificationBalloon, string?>(nameof(SourceText));

    public static readonly StyledProperty<object?> ActionsContentProperty =
        AvaloniaProperty.Register<NotificationBalloon, object?>(nameof(ActionsContent));

    public static readonly StyledProperty<ICommand?> CancelCommandProperty =
        AvaloniaProperty.Register<NotificationBalloon, ICommand?>(nameof(CancelCommand));

    public static readonly StyledProperty<object?> CancelCommandParameterProperty =
        AvaloniaProperty.Register<NotificationBalloon, object?>(nameof(CancelCommandParameter));

    public static readonly StyledProperty<string?> CancelToolTipProperty =
        AvaloniaProperty.Register<NotificationBalloon, string?>(nameof(CancelToolTip));

    public static readonly StyledProperty<ICommand?> DismissCommandProperty =
        AvaloniaProperty.Register<NotificationBalloon, ICommand?>(nameof(DismissCommand));

    public static readonly StyledProperty<object?> DismissCommandParameterProperty =
        AvaloniaProperty.Register<NotificationBalloon, object?>(nameof(DismissCommandParameter));

    public static readonly DirectProperty<NotificationBalloon, IconKey> SeverityIconKeyProperty =
        AvaloniaProperty.RegisterDirect<NotificationBalloon, IconKey>(
            nameof(SeverityIconKey),
            o => o.SeverityIconKey);

    public static readonly DirectProperty<NotificationBalloon, bool> HasDeterminateProgressProperty =
        AvaloniaProperty.RegisterDirect<NotificationBalloon, bool>(
            nameof(HasDeterminateProgress),
            o => o.HasDeterminateProgress);

    public static readonly DirectProperty<NotificationBalloon, bool> ShowProgressRowProperty =
        AvaloniaProperty.RegisterDirect<NotificationBalloon, bool>(
            nameof(ShowProgressRow),
            o => o.ShowProgressRow);

    public static readonly DirectProperty<NotificationBalloon, double> ProgressValueProperty =
        AvaloniaProperty.RegisterDirect<NotificationBalloon, double>(
            nameof(ProgressValue),
            o => o.ProgressValue);

    private IconKey _severityIconKey = AllIconsKeys.Status.Info;
    private bool _hasDeterminateProgress;
    private bool _showProgressRow;
    private double _progressValue;

    static NotificationBalloon()
    {
        SeverityProperty.Changed.AddClassHandler<NotificationBalloon>((b, _) => b.UpdateSeverityIcon());
        IsOngoingProperty.Changed.AddClassHandler<NotificationBalloon>((b, _) => b.UpdateProgressFlags());
        ProgressProperty.Changed.AddClassHandler<NotificationBalloon>((b, _) => b.UpdateProgressFlags());
        CancelCommandProperty.Changed.AddClassHandler<NotificationBalloon>((b, _) => b.UpdateProgressFlags());
    }

    public NotificationBalloon()
    {
        UpdateSeverityIcon();
        UpdateProgressFlags();
    }

    protected override Type StyleKeyOverride => typeof(NotificationBalloon);

    public BannerSeverity Severity
    {
        get => GetValue(SeverityProperty);
        set => SetValue(SeverityProperty, value);
    }

    public bool IsOngoing
    {
        get => GetValue(IsOngoingProperty);
        set => SetValue(IsOngoingProperty, value);
    }

    public double? Progress
    {
        get => GetValue(ProgressProperty);
        set => SetValue(ProgressProperty, value);
    }

    public string? ProgressText
    {
        get => GetValue(ProgressTextProperty);
        set => SetValue(ProgressTextProperty, value);
    }

    public string? Title
    {
        get => GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public string? Message
    {
        get => GetValue(MessageProperty);
        set => SetValue(MessageProperty, value);
    }

    public string? SourceText
    {
        get => GetValue(SourceTextProperty);
        set => SetValue(SourceTextProperty, value);
    }

    public object? ActionsContent
    {
        get => GetValue(ActionsContentProperty);
        set => SetValue(ActionsContentProperty, value);
    }

    public ICommand? CancelCommand
    {
        get => GetValue(CancelCommandProperty);
        set => SetValue(CancelCommandProperty, value);
    }

    public object? CancelCommandParameter
    {
        get => GetValue(CancelCommandParameterProperty);
        set => SetValue(CancelCommandParameterProperty, value);
    }

    public string? CancelToolTip
    {
        get => GetValue(CancelToolTipProperty);
        set => SetValue(CancelToolTipProperty, value);
    }

    public ICommand? DismissCommand
    {
        get => GetValue(DismissCommandProperty);
        set => SetValue(DismissCommandProperty, value);
    }

    public object? DismissCommandParameter
    {
        get => GetValue(DismissCommandParameterProperty);
        set => SetValue(DismissCommandParameterProperty, value);
    }

    public IconKey SeverityIconKey => _severityIconKey;

    public bool HasDeterminateProgress => _hasDeterminateProgress;

    public bool ShowProgressRow => _showProgressRow;

    public double ProgressValue => _progressValue;

    private void UpdateSeverityIcon()
    {
        var next = Severity switch
        {
            BannerSeverity.Success => AllIconsKeys.Status.Success,
            BannerSeverity.Warning => AllIconsKeys.Status.Warning,
            BannerSeverity.Error => AllIconsKeys.Status.Error,
            _ => AllIconsKeys.Status.Info,
        };
        SetAndRaise(SeverityIconKeyProperty, ref _severityIconKey, next);
    }

    private void UpdateProgressFlags()
    {
        var ongoing = IsOngoing;
        var progress = Progress;
        var hasProgress = ongoing && progress is not null;
        var showRow = ongoing && (progress is not null || CancelCommand is not null);
        var value = progress ?? 0.0;

        SetAndRaise(HasDeterminateProgressProperty, ref _hasDeterminateProgress, hasProgress);
        SetAndRaise(ShowProgressRowProperty, ref _showProgressRow, showRow);
        SetAndRaise(ProgressValueProperty, ref _progressValue, value);
    }
}
