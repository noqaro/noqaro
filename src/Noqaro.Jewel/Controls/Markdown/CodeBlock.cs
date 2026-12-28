using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Metadata;
using Avalonia.Controls.Primitives;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Styling;
using Avalonia.Threading;
using Noqaro.Jewel.Icons;

namespace Noqaro.Jewel.Controls;

/// <summary>
/// Pluggable syntax highlighter for <see cref="CodeBlock"/>.
/// </summary>
public interface ICodeSyntaxHighlighter
{
    void PopulateInlines(InlineCollection target, string code, string? language, bool isDarkTheme);
}

[TemplatePart("PART_CodeText", typeof(SelectableTextBlock))]
[TemplatePart("PART_CopyButton", typeof(Button))]
public class CodeBlock : TemplatedControl
{
    public static readonly StyledProperty<string?> CodeProperty =
        AvaloniaProperty.Register<CodeBlock, string?>(nameof(Code));

    public static readonly StyledProperty<string?> LanguageProperty =
        AvaloniaProperty.Register<CodeBlock, string?>(nameof(Language));

    public static readonly StyledProperty<ICodeSyntaxHighlighter?> HighlighterProperty =
        AvaloniaProperty.Register<CodeBlock, ICodeSyntaxHighlighter?>(nameof(Highlighter));

    public static readonly DirectProperty<CodeBlock, IconKey> CopyIconProperty =
        AvaloniaProperty.RegisterDirect<CodeBlock, IconKey>(
            nameof(CopyIcon),
            o => o.CopyIcon);

    private SelectableTextBlock? _codeText;
    private Button? _copyButton;
    private DispatcherTimer? _copyResetTimer;
    private IconKey _copyIcon = AllIconsKeys.General.Copy;

    static CodeBlock()
    {
        CodeProperty.Changed.AddClassHandler<CodeBlock>((c, _) => c.RefreshHighlighting());
        LanguageProperty.Changed.AddClassHandler<CodeBlock>((c, _) => c.RefreshHighlighting());
        HighlighterProperty.Changed.AddClassHandler<CodeBlock>((c, _) => c.RefreshHighlighting());
    }

    public string? Code
    {
        get => GetValue(CodeProperty);
        set => SetValue(CodeProperty, value);
    }

    public string? Language
    {
        get => GetValue(LanguageProperty);
        set => SetValue(LanguageProperty, value);
    }

    public ICodeSyntaxHighlighter? Highlighter
    {
        get => GetValue(HighlighterProperty);
        set => SetValue(HighlighterProperty, value);
    }

    public IconKey CopyIcon => _copyIcon;

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        if (_copyButton is not null)
            _copyButton.Click -= OnCopyClick;

        base.OnApplyTemplate(e);
        _codeText = e.NameScope.Find<SelectableTextBlock>("PART_CodeText");
        _copyButton = e.NameScope.Find<Button>("PART_CopyButton");
        if (_copyButton is not null)
            _copyButton.Click += OnCopyClick;

        RefreshHighlighting();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        ActualThemeVariantChanged += OnThemeChanged;
        RefreshHighlighting();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        StopCopyResetTimer();
        ActualThemeVariantChanged -= OnThemeChanged;
        base.OnDetachedFromVisualTree(e);
    }

    private void OnThemeChanged(object? sender, EventArgs e) => RefreshHighlighting();

    private void RefreshHighlighting()
    {
        if (_codeText is null)
            return;

        InlineCollection inlines = _codeText.Inlines ??= new InlineCollection();
        string text = (Code ?? string.Empty).TrimEnd('\r', '\n');
        bool isDark = ActualThemeVariant == ThemeVariant.Dark;

        if (Highlighter is { } custom)
        {
            inlines.Clear();
            custom.PopulateInlines(inlines, text, Language, isDark);
        }
        else
        {
            CodeSyntaxHighlighter.PopulateInlines(inlines, text, Language, isDark);
        }
    }

    private void OnCopyClick(object? sender, RoutedEventArgs e) =>
        _ = CopyCodeToClipboardAsync();

    private async Task CopyCodeToClipboardAsync()
    {
        if (TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard || string.IsNullOrEmpty(Code))
            return;

        try
        {
            await clipboard.SetTextAsync(Code);
        }
        catch
        {
            return;
        }

        if (TopLevel.GetTopLevel(this) is null)
            return;

        StopCopyResetTimer();
        SetAndRaise(CopyIconProperty, ref _copyIcon, AllIconsKeys.Actions.Checked);
        _copyResetTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1400) };
        _copyResetTimer.Tick += OnCopyResetTimerTick;
        _copyResetTimer.Start();
    }

    private void OnCopyResetTimerTick(object? sender, EventArgs e)
    {
        StopCopyResetTimer();
        SetAndRaise(CopyIconProperty, ref _copyIcon, AllIconsKeys.General.Copy);
    }

    private void StopCopyResetTimer()
    {
        if (_copyResetTimer is null)
            return;
        _copyResetTimer.Stop();
        _copyResetTimer.Tick -= OnCopyResetTimerTick;
        _copyResetTimer = null;
    }
}
