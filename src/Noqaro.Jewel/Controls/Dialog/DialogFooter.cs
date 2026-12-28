using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Metadata;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;

namespace Noqaro.Jewel.Controls;

[TemplatePart("PART_HelpButton", typeof(IconActionButton))]
[TemplatePart("PART_CancelButton", typeof(Button))]
[TemplatePart("PART_NoButton", typeof(Button))]
[TemplatePart("PART_YesButton", typeof(Button))]
[TemplatePart("PART_ApplyButton", typeof(Button))]
[TemplatePart("PART_OKButton", typeof(Button))]
public class DialogFooter : TemplatedControl
{
    public static readonly StyledProperty<DialogButton> ButtonsProperty =
        AvaloniaProperty.Register<DialogFooter, DialogButton>(nameof(Buttons), DialogButton.OKCancel);

    public static readonly StyledProperty<DialogMode> ModeProperty =
        AvaloniaProperty.Register<DialogFooter, DialogMode>(nameof(Mode), DialogMode.None);

    public static readonly StyledProperty<bool> IsPrimaryEnabledProperty =
        AvaloniaProperty.Register<DialogFooter, bool>(nameof(IsPrimaryEnabled), true);

    public static readonly StyledProperty<bool> IsApplyEnabledProperty =
        AvaloniaProperty.Register<DialogFooter, bool>(nameof(IsApplyEnabled), false);

    public static readonly StyledProperty<bool> ShowTopBorderProperty =
        AvaloniaProperty.Register<DialogFooter, bool>(nameof(ShowTopBorder), false);

    public static readonly StyledProperty<ICommand?> HelpCommandProperty =
        AvaloniaProperty.Register<DialogFooter, ICommand?>(nameof(HelpCommand));

    public static readonly StyledProperty<object?> LeftContentProperty =
        AvaloniaProperty.Register<DialogFooter, object?>(nameof(LeftContent));

    public static readonly StyledProperty<string> OkButtonTextProperty =
        AvaloniaProperty.Register<DialogFooter, string>(nameof(OkButtonText), "OK");

    public static readonly StyledProperty<string> CancelButtonTextProperty =
        AvaloniaProperty.Register<DialogFooter, string>(nameof(CancelButtonText), "Cancel");

    public static readonly StyledProperty<string> ApplyButtonTextProperty =
        AvaloniaProperty.Register<DialogFooter, string>(nameof(ApplyButtonText), "Apply");

    public static readonly StyledProperty<string> YesButtonTextProperty =
        AvaloniaProperty.Register<DialogFooter, string>(nameof(YesButtonText), "Yes");

    public static readonly StyledProperty<string> NoButtonTextProperty =
        AvaloniaProperty.Register<DialogFooter, string>(nameof(NoButtonText), "No");

    private Button? _cancelButton;
    private Button? _noButton;
    private Button? _yesButton;
    private Button? _applyButton;
    private Button? _okButton;

    protected override Type StyleKeyOverride => typeof(DialogFooter);

    public DialogButton Buttons
    {
        get => GetValue(ButtonsProperty);
        set => SetValue(ButtonsProperty, value);
    }

    public DialogMode Mode
    {
        get => GetValue(ModeProperty);
        set => SetValue(ModeProperty, value);
    }

    public bool IsPrimaryEnabled
    {
        get => GetValue(IsPrimaryEnabledProperty);
        set => SetValue(IsPrimaryEnabledProperty, value);
    }

    public bool IsApplyEnabled
    {
        get => GetValue(IsApplyEnabledProperty);
        set => SetValue(IsApplyEnabledProperty, value);
    }

    public bool ShowTopBorder
    {
        get => GetValue(ShowTopBorderProperty);
        set => SetValue(ShowTopBorderProperty, value);
    }

    public ICommand? HelpCommand
    {
        get => GetValue(HelpCommandProperty);
        set => SetValue(HelpCommandProperty, value);
    }

    public object? LeftContent
    {
        get => GetValue(LeftContentProperty);
        set => SetValue(LeftContentProperty, value);
    }

    public string OkButtonText
    {
        get => GetValue(OkButtonTextProperty);
        set => SetValue(OkButtonTextProperty, value);
    }

    public string CancelButtonText
    {
        get => GetValue(CancelButtonTextProperty);
        set => SetValue(CancelButtonTextProperty, value);
    }

    public string ApplyButtonText
    {
        get => GetValue(ApplyButtonTextProperty);
        set => SetValue(ApplyButtonTextProperty, value);
    }

    public string YesButtonText
    {
        get => GetValue(YesButtonTextProperty);
        set => SetValue(YesButtonTextProperty, value);
    }

    public string NoButtonText
    {
        get => GetValue(NoButtonTextProperty);
        set => SetValue(NoButtonTextProperty, value);
    }

    public event EventHandler<DialogResult>? ResultSelected;

    public DialogResult? GetCloseResult() =>
        GetCloseResult(Buttons) is var result && result != DialogResult.None ? result : null;

    public static DialogResult GetCloseResult(DialogButton buttons) => buttons switch
    {
        DialogButton.OK => DialogResult.OK,
        DialogButton.OKCancel or DialogButton.OKCancelApply => DialogResult.Cancel,
        DialogButton.YesNo => DialogResult.No,
        DialogButton.YesNoCancel => DialogResult.Cancel,
        _ => DialogResult.None,
    };

    internal static bool GetDefaultCloseButtonVisible(DialogButton buttons) => buttons != DialogButton.YesNo;

    internal Button? GetPreferredFocusButton()
    {
        ReadOnlySpan<Button?> candidates = [_okButton, _yesButton, _noButton, _cancelButton, _applyButton];
        foreach (var btn in candidates)
        {
            if (btn is { IsVisible: true, IsEffectivelyEnabled: true, Focusable: true })
            {
                return btn;
            }
        }

        return null;
    }

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        Detach(_cancelButton);
        Detach(_noButton);
        Detach(_yesButton);
        Detach(_applyButton);
        Detach(_okButton);

        base.OnApplyTemplate(e);

        _cancelButton = Attach(e.NameScope.Find<Button>("PART_CancelButton"));
        _noButton = Attach(e.NameScope.Find<Button>("PART_NoButton"));
        _yesButton = Attach(e.NameScope.Find<Button>("PART_YesButton"));
        _applyButton = Attach(e.NameScope.Find<Button>("PART_ApplyButton"));
        _okButton = Attach(e.NameScope.Find<Button>("PART_OKButton"));

        UpdateButtons();

        Button? Attach(Button? button)
        {
            if (button is not null)
            {
                button.Click += OnButtonClick;
            }
            return button;
        }

        void Detach(Button? button)
        {
            if (button is not null)
            {
                button.Click -= OnButtonClick;
            }
        }
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ButtonsProperty
            || change.Property == HelpCommandProperty
            || change.Property == LeftContentProperty)
        {
            UpdateButtons();
        }
    }

    private void OnButtonClick(object? sender, RoutedEventArgs e)
    {
        var result = sender == _okButton ? DialogResult.OK
            : sender == _yesButton ? DialogResult.Yes
            : sender == _noButton ? DialogResult.No
            : sender == _applyButton ? DialogResult.Apply
            : DialogResult.Cancel;
        ResultSelected?.Invoke(this, result);
        e.Handled = true;
    }

    private void UpdateButtons()
    {
        var buttons = Buttons;
        SetVisible(_okButton, buttons is DialogButton.OK or DialogButton.OKCancel or DialogButton.OKCancelApply);
        SetVisible(_cancelButton, buttons is DialogButton.OKCancel or DialogButton.OKCancelApply or DialogButton.YesNoCancel);
        SetVisible(_applyButton, buttons is DialogButton.OKCancelApply);
        SetVisible(_yesButton, buttons is DialogButton.YesNo or DialogButton.YesNoCancel);
        SetVisible(_noButton, buttons is DialogButton.YesNo or DialogButton.YesNoCancel);
        IsVisible = buttons != DialogButton.None || HelpCommand is not null || LeftContent is not null;

        static void SetVisible(Button? button, bool visible)
        {
            if (button is not null)
            {
                button.IsVisible = visible;
            }
        }
    }
}
