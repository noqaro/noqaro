using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Noqaro.Controls.Editor;
using Noqaro.Extensibility;
using Noqaro.Workbench.Features.TextEditor;
using Noqaro.Workbench.Runtime;
using Noqaro.Workbench.Settings;
using Noqaro.Workbench.Shell.Threading;

namespace Noqaro.Workbench.Features.Settings;

internal sealed partial class TextEditorSettingsViewModel : ViewModelBase, ISettingsPage, IDisposable
{
    private readonly SettingsService _settings;
    private readonly IDisposable _subscription;
    private bool _syncing;

    public TextEditorSettingsViewModel(
        SettingsService settings,
        ILocalization localization,
        IUiDispatcher ui)
        : base(localization, ui)
    {
        _settings = settings;
        Refresh();
        _subscription = _settings.SubscribeDocument(_ => ui.Post(Refresh));
    }

    [ObservableProperty]
    public partial decimal? FontSize { get; set; } = 13.5m;

    [ObservableProperty]
    public partial decimal? LineHeight { get; set; } = 1.45m;

    [ObservableProperty]
    public partial int LineNumberModeIndex { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBoundedWordWrap))]
    public partial int WordWrapModeIndex { get; set; }

    [ObservableProperty]
    public partial decimal? WordWrapColumn { get; set; } = 100m;

    public bool IsBoundedWordWrap => WordWrapModeIndex == 2;

    [ObservableProperty]
    public partial bool HighlightActiveLine { get; private set; } = true;

    [ObservableProperty]
    public partial bool ShowIndentGuides { get; private set; } = true;

    [ObservableProperty]
    public partial bool ShowWhitespace { get; private set; }

    [ObservableProperty]
    public partial int DefaultIndentModeIndex { get; set; }

    [ObservableProperty]
    public partial decimal? TabSize { get; set; } = 4m;

    [ObservableProperty]
    public partial bool AutoClosePairs { get; private set; } = true;

    partial void OnFontSizeChanged(decimal? value)
    {
        if (_syncing || value is not { } number)
            return;

        double clamped = Math.Clamp((double)number, 9.0, 36.0);
        _settings.SetAsync(TextEditorSettings.FontSize, Math.Round(clamped, 1)).ObserveBackground();
    }

    partial void OnLineHeightChanged(decimal? value)
    {
        if (_syncing || value is not { } number)
            return;

        double clamped = Math.Clamp((double)number, 1.1, 2.5);
        _settings.SetAsync(TextEditorSettings.LineHeight, Math.Round(clamped, 2)).ObserveBackground();
    }

    partial void OnLineNumberModeIndexChanged(int value)
    {
        if (_syncing)
            return;

        var mode = value switch
        {
            1 => TextLineNumberMode.Relative,
            2 => TextLineNumberMode.Hidden,
            _ => TextLineNumberMode.Regular
        };
        _settings.SetAsync(TextEditorSettings.LineNumbers, mode).ObserveBackground();
    }

    partial void OnWordWrapModeIndexChanged(int value)
    {
        if (_syncing)
            return;

        var mode = value switch
        {
            1 => EditorWrapMode.Viewport,
            2 => EditorWrapMode.Bounded,
            _ => EditorWrapMode.Off
        };
        _settings.SetAsync(TextEditorSettings.WordWrap, mode).ObserveBackground();
    }

    partial void OnWordWrapColumnChanged(decimal? value)
    {
        if (_syncing || value is not { } number)
            return;

        int clamped = Math.Clamp((int)decimal.Round(number), 40, 400);
        _settings.SetAsync(TextEditorSettings.WordWrapColumn, clamped).ObserveBackground();
    }

    partial void OnDefaultIndentModeIndexChanged(int value)
    {
        if (_syncing)
            return;

        _settings.SetAsync(TextEditorSettings.InsertSpaces, value == 0).ObserveBackground();
    }

    partial void OnTabSizeChanged(decimal? value)
    {
        if (_syncing || value is not { } number)
            return;

        int clamped = Math.Clamp((int)decimal.Round(number), 1, 16);
        _settings.SetAsync(TextEditorSettings.TabSize, clamped).ObserveBackground();
    }

    [RelayCommand]
    private Task ToggleHighlightActiveLineAsync() =>
        _settings.SetAsync(TextEditorSettings.HighlightActiveLine, !HighlightActiveLine);

    [RelayCommand]
    private Task ToggleIndentGuidesAsync() =>
        _settings.SetAsync(TextEditorSettings.ShowIndentGuides, !ShowIndentGuides);

    [RelayCommand]
    private Task ToggleShowWhitespaceAsync() =>
        _settings.SetAsync(TextEditorSettings.ShowWhitespace, !ShowWhitespace);

    [RelayCommand]
    private Task ToggleAutoClosePairsAsync() =>
        _settings.SetAsync(TextEditorSettings.AutoClosePairs, !AutoClosePairs);

    private void Refresh()
    {
        _syncing = true;
        try
        {
            FontSize = (decimal)Math.Clamp(_settings.Get(TextEditorSettings.FontSize), 9.0, 36.0);
            LineHeight = (decimal)Math.Clamp(_settings.Get(TextEditorSettings.LineHeight), 1.1, 2.5);
            LineNumberModeIndex = _settings.Get(TextEditorSettings.LineNumbers) switch
            {
                TextLineNumberMode.Relative => 1,
                TextLineNumberMode.Hidden => 2,
                _ => 0
            };
            WordWrapModeIndex = _settings.Get(TextEditorSettings.WordWrap) switch
            {
                EditorWrapMode.Viewport => 1,
                EditorWrapMode.Bounded => 2,
                _ => 0
            };
            WordWrapColumn = Math.Clamp(_settings.Get(TextEditorSettings.WordWrapColumn), 40, 400);
            HighlightActiveLine = _settings.Get(TextEditorSettings.HighlightActiveLine);
            ShowIndentGuides = _settings.Get(TextEditorSettings.ShowIndentGuides);
            ShowWhitespace = _settings.Get(TextEditorSettings.ShowWhitespace);
            DefaultIndentModeIndex = _settings.Get(TextEditorSettings.InsertSpaces) ? 0 : 1;
            TabSize = Math.Clamp(_settings.Get(TextEditorSettings.TabSize), 1, 16);
            AutoClosePairs = _settings.Get(TextEditorSettings.AutoClosePairs);
        }
        finally
        {
            _syncing = false;
        }
    }

    public void Dispose() => _subscription.Dispose();
}
