using System.Runtime.ExceptionServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Metadata;
using Avalonia.Controls.Primitives;
using Avalonia.Input;

using Noqaro.Jewel.Icons;

namespace Noqaro.Jewel.Controls;

[TemplatePart("PART_ButtonsPanel", typeof(StackPanel))]
public class MessageBoxWindow : DialogWindow
{
    public static readonly StyledProperty<string> MessageProperty =
        AvaloniaProperty.Register<MessageBoxWindow, string>(nameof(Message), string.Empty);

    public static readonly StyledProperty<IconKey?> IconKeyProperty =
        AvaloniaProperty.Register<MessageBoxWindow, IconKey?>(nameof(IconKey));

    private readonly IReadOnlyList<MessageBoxChoice> _choices;
    private readonly MessageBoxChoice? _cancelChoice;
    private StackPanel? _buttonsPanel;
    private bool _isHandlingClick;

    internal MessageBoxWindow(string message, string? title, MessageBoxIcon icon, IReadOnlyList<MessageBoxChoice> choices)
    {
        _choices = choices;
        _cancelChoice = choices.FirstOrDefault(static c => c.IsCancel);

        Title = title ?? string.Empty;
        Message = message;
        IconKey = icon switch
        {
            MessageBoxIcon.Information => AllIconsKeys.General.InformationDialog,
            MessageBoxIcon.Question => AllIconsKeys.General.QuestionDialog,
            MessageBoxIcon.Warning => AllIconsKeys.General.WarningDialog,
            MessageBoxIcon.Error => AllIconsKeys.General.ErrorDialog,
            _ => null,
        };

        CanResize = false;
        IsCloseButtonVisible = _cancelChoice is not null || choices.Count == 1;
        MinWidth = 340;
        MaxWidth = 520;
    }

    protected override Type StyleKeyOverride => typeof(MessageBoxWindow);

    public string Message
    {
        get => GetValue(MessageProperty);
        set => SetValue(MessageProperty, value);
    }

    public IconKey? IconKey
    {
        get => GetValue(IconKeyProperty);
        set => SetValue(IconKeyProperty, value);
    }

    internal object? Result { get; private set; }
    internal ExceptionDispatchInfo? Error { get; private set; }

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        base.OnApplyTemplate(e);
        _buttonsPanel = e.NameScope.Find<StackPanel>("PART_ButtonsPanel");
        PopulateButtons();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (!e.Handled && e.Key == Key.C && e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            CopySummaryToClipboard();
            e.Handled = true;
            return;
        }

        base.OnKeyDown(e);
    }

    protected override void OnCloseButtonClick()
    {
        Result = _cancelChoice is not null ? _cancelChoice.Value : (_choices.Count == 1 ? _choices[0].Value : null);
        Close(Result);
    }

    protected override void FocusFallbackButton()
    {
        if (_buttonsPanel is not null)
        {
            var buttons = _buttonsPanel.Children
                .OfType<Button>()
                .Where(static b => b.Focusable && b.IsEffectivelyEnabled && b.IsEffectivelyVisible)
                .ToList();
            var preferred = buttons.FirstOrDefault(static b => b.IsDefault) ?? buttons.FirstOrDefault();
            if (preferred is not null)
            {
                preferred.Focus(NavigationMethod.Unspecified);
                return;
            }
        }

        base.FocusFallbackButton();
    }

    private void PopulateButtons()
    {
        if (_buttonsPanel is null)
        {
            return;
        }

        _buttonsPanel.Children.Clear();
        // Match DialogFooter Windows/IntelliJ ordering: primary on left, secondary/Cancel on right
        for (var i = 0; i < _choices.Count; i++)
        {
            var choice = _choices[i];
            var btn = new Button
            {
                Content = choice.Text,
                IsDefault = choice.IsDefault,
                IsCancel = choice.IsCancel,
                MinWidth = 72,
            };
            if (choice.IsDefault)
            {
                btn.Classes.Add("default");
            }

            if (choice.IsDestructive)
            {
                btn.Classes.Add("destructive");
            }

            btn.Click += (_, _) => _ = HandleChoiceClickAsync(choice);

            _buttonsPanel.Children.Add(btn);
        }
    }

    private async Task HandleChoiceClickAsync(MessageBoxChoice choice)
    {
        if (_isHandlingClick)
        {
            return;
        }

        _isHandlingClick = true;
        try
        {
            if (choice.OnClick is not null)
            {
                await choice.OnClick();
            }

            Result = choice.Value;
        }
        catch (Exception ex)
        {
            Error = ExceptionDispatchInfo.Capture(ex);
        }
        finally
        {
            _isHandlingClick = false;
        }

        Close(Result);
    }

    private void CopySummaryToClipboard() => _ = CopySummaryToClipboardAsync();

    private async Task CopySummaryToClipboardAsync()
    {
        if (GetTopLevel(this)?.Clipboard is not { } clipboard)
        {
            return;
        }

        var buttons = string.Join(" / ", _choices.Select(static c => c.Text));
        var text = $"[{Title}]\n{Message}\n[{buttons}]";
        try
        {
            await Avalonia.Input.Platform.ClipboardExtensions.SetTextAsync(clipboard, text);
        }
        catch
        {
        }
    }
}
