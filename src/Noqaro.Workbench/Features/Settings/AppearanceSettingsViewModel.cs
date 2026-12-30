using System.Collections.Immutable;
using Avalonia.Styling;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Noqaro.Workbench.Runtime;
using Noqaro.Workbench.Settings;
using Noqaro.Workbench.Chrome;
using Noqaro.Extensibility;
using Noqaro.Workbench.Features.Knowledge;
using Noqaro.Workbench.FileSystem;
using Noqaro.Workbench.Shell.Pickers;
using Noqaro.Workbench.Shell.Threading;
using R3;
using Zio;

namespace Noqaro.Workbench.Features.Settings;

internal sealed record ThemeOption(ThemeMode Mode, string Label);
internal sealed record LanguageOption(LocalePreference Preference, string Label);
internal sealed record DocLanguageOption(string Code, string Label);

internal sealed partial class AppearanceSettingsViewModel : ViewModelBase, ISettingsPage, IDisposable
{
    private readonly SettingsService _settings;
    private readonly ILocalization _localization;
    private readonly IUiDispatcher _ui;
    private readonly IPathPickerService? _pathPicker;
    private readonly FileSystemRegistry? _fileSystems;
    private readonly IDisposable _subscription;
    private readonly Subject<WorkbenchBackgroundSettings> _backgroundWrites = new();
    private readonly IDisposable _backgroundWriteSub;
    private bool _syncing;
    private int _backgroundCheckVersion;

    [ObservableProperty]
    public partial bool IsBackgroundFileMissing { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSystemTheme), nameof(IsLightTheme), nameof(IsDarkTheme), nameof(IsSyncWithOs), nameof(CanChooseExplicitTheme))]
    public partial ThemeMode SelectedTheme { get; private set; } = ThemeMode.System;

    [ObservableProperty]
    public partial ImmutableArray<ThemeOption> ThemeOptions { get; private set; } = [];

    [ObservableProperty]
    public partial ThemeOption? SelectedExplicitTheme { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIconAndTextStripe), nameof(IsIconOnlyStripe), nameof(ShowStripeLabels))]
    public partial ToolStripeLabelMode SelectedStripeLabelMode { get; private set; } = ToolStripeLabelMode.IconOnly;

    [ObservableProperty]
    public partial ImmutableArray<LanguageOption> LanguageOptions { get; private set; } = [];

    [ObservableProperty]
    public partial LanguageOption? SelectedLanguage { get; set; }

    [ObservableProperty]
    public partial ImmutableArray<DocLanguageOption> DocLanguageOptions { get; private set; } = [];

    [ObservableProperty]
    public partial DocLanguageOption? SelectedDocLanguage { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(
        nameof(HasBackgroundImage),
        nameof(RecentBackgroundImages),
        nameof(HasRecentBackgroundImages),
        nameof(BackgroundOpacity),
        nameof(BackgroundOpacityNumeric),
        nameof(IsFlipHorizontal),
        nameof(IsFlipVertical),
        nameof(IsPlacementFill),
        nameof(IsPlacementFit),
        nameof(IsPlacementCenter),
        nameof(IsPlacementTile),
        nameof(IsAnchorTopLeft),
        nameof(IsAnchorTopCenter),
        nameof(IsAnchorTopRight),
        nameof(IsAnchorMiddleLeft),
        nameof(IsAnchorCenter),
        nameof(IsAnchorMiddleRight),
        nameof(IsAnchorBottomLeft),
        nameof(IsAnchorBottomCenter),
        nameof(IsAnchorBottomRight))]
    public partial WorkbenchBackgroundSettings Background { get; private set; } = WorkbenchBackgroundSettings.Empty;

    [ObservableProperty]
    public partial string BackgroundImageInput { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLoadError))]
    public partial string? LoadError { get; private set; }

    public string ProductName { get; }
    public string PreviewHeaderComment => $"// {ProductName} Workbench Preview";

    public AppearanceSettingsViewModel(
        SettingsService settings,
        ILocalization localization,
        IUiDispatcher ui,
        ProductIdentity product,
        IPathPickerService? pathPicker = null,
        FileSystemRegistry? fileSystems = null)
        : base(localization, ui)
    {
        ProductName = product.DisplayName;
        _settings = settings;
        _localization = localization;
        _ui = ui;
        _pathPicker = pathPicker;
        _fileSystems = fileSystems;
        _backgroundWriteSub = _backgroundWrites
            .SubscribeAwait(
                async (target, _) => await _settings.SetAsync(AppearanceSettings.Background, target).ConfigureAwait(false),
                AwaitOperation.Switch);
        Refresh();
        _subscription = _settings.SubscribeDocument(_ => _ui.Post(Refresh));
    }

    internal FileSystemRegistry? FileSystems => _fileSystems;

    internal async Task BrowseBackgroundImageAsync()
    {
        if (_pathPicker is null)
            return;

        var initialScheme = Background.ImageUri?.Scheme;
        var initialDir = Background.ImageUri is { IsInitialized: true } currentUri
            ? (UPath?)currentUri.Path.GetParentOrRoot()
            : null;

        var picked = await _pathPicker.PickAsync(new PathPickerRequest(
            _localization[L10n.AppearanceBgPickerTitle],
            new PickFile(),
            ConfirmText: _localization[L10n.CommonOpen],
            InitialScheme: initialScheme,
            AllowedExtensions: [".png", ".jpg", ".jpeg", ".webp", ".bmp", ".gif"],
            InitialDirectory: initialDir));

        if (picked is { IsInitialized: true } uri)
            await SetBackgroundImageAsync(uri);
    }

    internal Task ClearRecentBackgroundImagesAsync() =>
        UpdateBackgroundAsync(Background.ClearRecentImages());

    protected override void OnLocaleChanged()
    {
        RefreshThemeOptions();
        RefreshLanguageOptions();
    }

    internal string Localize(LocalizationKey key) => _localization[key];

    public bool IsSystemTheme => SelectedTheme == ThemeMode.System;
    public bool IsLightTheme => SelectedTheme == ThemeMode.Light;
    public bool IsDarkTheme => SelectedTheme == ThemeMode.Dark;
    public bool CanChooseExplicitTheme => SelectedTheme != ThemeMode.System;

    public bool IsSyncWithOs
    {
        get => SelectedTheme == ThemeMode.System;
        set
        {
            if (_syncing)
                return;

            if (value)
            {
                SetThemeAsync(ThemeMode.System).ObserveBackground();
            }
            else if (SelectedTheme == ThemeMode.System)
            {
                var explicitMode = ResolveEffectiveExplicitTheme();
                SetThemeAsync(explicitMode).ObserveBackground();
            }
        }
    }

    public bool IsIconAndTextStripe => SelectedStripeLabelMode == ToolStripeLabelMode.IconAndText;
    public bool IsIconOnlyStripe => SelectedStripeLabelMode == ToolStripeLabelMode.IconOnly;

    public bool ShowStripeLabels
    {
        get => SelectedStripeLabelMode == ToolStripeLabelMode.IconAndText;
        set
        {
            if (_syncing)
                return;

            SetStripeLabelModeAsync(value ? ToolStripeLabelMode.IconAndText : ToolStripeLabelMode.IconOnly).ObserveBackground();
        }
    }

    public bool HasLoadError => !string.IsNullOrWhiteSpace(LoadError);

    public bool HasBackgroundImage => Background.HasImage;
    public ImmutableArray<ResourceUri> RecentBackgroundImages => Background.RecentImages;
    public bool HasRecentBackgroundImages => !Background.RecentImages.IsEmpty;

    public double BackgroundOpacity
    {
        get => Background.Opacity;
        set
        {
            if (_syncing)
                return;

            var clamped = Math.Clamp((int)Math.Round(value), 0, 100);
            if (clamped != Background.Opacity)
                UpdateBackground(Background with { Opacity = clamped });
        }
    }

    public decimal? BackgroundOpacityNumeric
    {
        get => Background.Opacity;
        set
        {
            if (_syncing || value is null)
                return;

            var clamped = Math.Clamp((int)decimal.Round(value.Value), 0, 100);
            if (clamped != Background.Opacity)
                UpdateBackground(Background with { Opacity = clamped });
        }
    }

    public bool IsFlipHorizontal
    {
        get => Background.Flip.HasFlag(BackgroundFlip.Horizontal);
        set
        {
            if (_syncing)
                return;

            var next = value
                ? Background.Flip | BackgroundFlip.Horizontal
                : Background.Flip & ~BackgroundFlip.Horizontal;
            if (next != Background.Flip)
                UpdateBackground(Background with { Flip = next });
        }
    }

    public bool IsFlipVertical
    {
        get => Background.Flip.HasFlag(BackgroundFlip.Vertical);
        set
        {
            if (_syncing)
                return;

            var next = value
                ? Background.Flip | BackgroundFlip.Vertical
                : Background.Flip & ~BackgroundFlip.Vertical;
            if (next != Background.Flip)
                UpdateBackground(Background with { Flip = next });
        }
    }

    public bool IsPlacementFill => Background.Placement == BackgroundPlacement.Fill;
    public bool IsPlacementFit => Background.Placement == BackgroundPlacement.Fit;
    public bool IsPlacementCenter => Background.Placement == BackgroundPlacement.Center;
    public bool IsPlacementTile => Background.Placement == BackgroundPlacement.Tile;

    public bool IsAnchorTopLeft => Background.Anchor == BackgroundAnchor.TopLeft;
    public bool IsAnchorTopCenter => Background.Anchor == BackgroundAnchor.TopCenter;
    public bool IsAnchorTopRight => Background.Anchor == BackgroundAnchor.TopRight;
    public bool IsAnchorMiddleLeft => Background.Anchor == BackgroundAnchor.MiddleLeft;
    public bool IsAnchorCenter => Background.Anchor == BackgroundAnchor.Center;
    public bool IsAnchorMiddleRight => Background.Anchor == BackgroundAnchor.MiddleRight;
    public bool IsAnchorBottomLeft => Background.Anchor == BackgroundAnchor.BottomLeft;
    public bool IsAnchorBottomCenter => Background.Anchor == BackgroundAnchor.BottomCenter;
    public bool IsAnchorBottomRight => Background.Anchor == BackgroundAnchor.BottomRight;

    partial void OnSelectedExplicitThemeChanged(ThemeOption? value)
    {
        if (_syncing || value is null || SelectedTheme == ThemeMode.System)
            return;

        if (SelectedTheme != value.Mode)
            SetThemeAsync(value.Mode).ObserveBackground();
    }

    partial void OnSelectedLanguageChanged(LanguageOption? value)
    {
        if (_syncing || value is null)
            return;

        var current = _settings.Get(AppearanceSettings.Language);
        if (current != value.Preference)
            _settings.SetAsync(AppearanceSettings.Language, value.Preference).ObserveBackground();
    }

    partial void OnSelectedDocLanguageChanged(DocLanguageOption? value)
    {
        if (_syncing || value is null)
            return;

        var normalized = SupportedLanguages.IsSupported(value.Code) ? value.Code.Trim() : string.Empty;
        var current = _settings.Get(KnowledgeSettings.PreferredLanguage);
        if (!string.Equals(current, normalized, StringComparison.OrdinalIgnoreCase))
            _settings.SetAsync(KnowledgeSettings.PreferredLanguage, normalized).ObserveBackground();
    }

    [RelayCommand]
    private Task SelectSystemThemeAsync() => SetThemeAsync(ThemeMode.System);

    [RelayCommand]
    private Task SelectLightThemeAsync() => SetThemeAsync(ThemeMode.Light);

    [RelayCommand]
    private Task SelectDarkThemeAsync() => SetThemeAsync(ThemeMode.Dark);

    [RelayCommand]
    private Task SelectIconAndTextStripeAsync() => SetStripeLabelModeAsync(ToolStripeLabelMode.IconAndText);

    [RelayCommand]
    private Task SelectIconOnlyStripeAsync() => SetStripeLabelModeAsync(ToolStripeLabelMode.IconOnly);

    [RelayCommand]
    private Task CommitBackgroundPathAsync()
    {
        var raw = BackgroundImageInput.Trim();
        if (string.IsNullOrEmpty(raw))
            return ClearBackgroundImageAsync();

        if (ResourceUri.TryParse(raw, out var uri))
            return SetBackgroundImageAsync(uri);

        BackgroundImageInput = Background.ImageUri?.ToString() ?? string.Empty;
        return Task.CompletedTask;
    }

    [RelayCommand]
    private Task ClearBackgroundImageAsync()
    {
        BackgroundImageInput = string.Empty;
        return UpdateBackgroundAsync(Background.ClearImage());
    }

    [RelayCommand]
    private Task SelectPlacementAsync(BackgroundPlacement placement) =>
        Background.Placement == placement
            ? Task.CompletedTask
            : UpdateBackgroundAsync(Background with { Placement = placement });

    [RelayCommand]
    private Task SelectAnchorAsync(BackgroundAnchor anchor) =>
        Background.Anchor == anchor
            ? Task.CompletedTask
            : UpdateBackgroundAsync(Background with { Anchor = anchor });

    public Task SetBackgroundImageAsync(ResourceUri? uri)
    {
        BackgroundImageInput = uri is { IsInitialized: true } valid ? valid.ToString() : string.Empty;
        var next = uri is { IsInitialized: true } validUri
            ? Background.WithImage(validUri)
            : Background.ClearImage();
        return UpdateBackgroundAsync(next);
    }

    private void UpdateBackground(WorkbenchBackgroundSettings next)
    {
        if (Background.Equals(next))
            return;

        Background = next;
        _backgroundWrites.OnNext(next);
    }

    private Task UpdateBackgroundAsync(WorkbenchBackgroundSettings next)
    {
        UpdateBackground(next);
        return Task.CompletedTask;
    }

    private async Task SetThemeAsync(ThemeMode mode)
    {
        if (SelectedTheme == mode)
            return;

        await _settings.SetAsync(AppearanceSettings.Theme, mode);
    }

    private async Task SetStripeLabelModeAsync(ToolStripeLabelMode mode)
    {
        if (SelectedStripeLabelMode == mode)
            return;

        await _settings.SetAsync(AppearanceSettings.ToolStripeLabels, mode);
    }

    private void Refresh()
    {
        _syncing = true;
        try
        {
            LoadError = _settings.LoadError;
            SelectedTheme = _settings.Get(AppearanceSettings.Theme);
            SelectedStripeLabelMode = _settings.Get(AppearanceSettings.ToolStripeLabels);
            var latestBackground = _settings.Get(AppearanceSettings.Background);
            if (!Background.Equals(latestBackground))
            {
                Background = latestBackground;
                BackgroundImageInput = Background.ImageUri?.ToString() ?? string.Empty;
                ProbeBackgroundFileExistsAsync(Background.ImageUri).ObserveBackground();
            }
            RefreshThemeOptionsCore();
            RefreshLanguageOptionsCore();
        }
        finally
        {
            _syncing = false;
        }
    }

    private async Task ProbeBackgroundFileExistsAsync(ResourceUri? uri)
    {
        var version = Interlocked.Increment(ref _backgroundCheckVersion);
        if (uri is not { IsInitialized: true } target)
        {
            _ui.Post(() =>
            {
                if (Volatile.Read(ref _backgroundCheckVersion) == version)
                    IsBackgroundFileMissing = false;
            });
            return;
        }

        var missing = await Task.Run(async () =>
            _fileSystems?.TryGet(target.Scheme) is not { } fs ||
            !await fs.FileExistsAsync(target.Path).ConfigureAwait(false)).ConfigureAwait(false);

        _ui.Post(() =>
        {
            if (Volatile.Read(ref _backgroundCheckVersion) == version)
                IsBackgroundFileMissing = missing;
        });
    }

    private void RefreshThemeOptions()
    {
        _syncing = true;
        try
        {
            RefreshThemeOptionsCore();
        }
        finally
        {
            _syncing = false;
        }
    }

    private void RefreshThemeOptionsCore()
    {
        ThemeOptions =
        [
            new ThemeOption(ThemeMode.Light, _localization[L10n.AppearanceThemeLight]),
            new ThemeOption(ThemeMode.Dark, _localization[L10n.AppearanceThemeDark]),
        ];

        var targetMode = SelectedTheme == ThemeMode.System ? ResolveEffectiveExplicitTheme() : SelectedTheme;
        SelectedExplicitTheme = ThemeOptions.FirstOrDefault(o => o.Mode == targetMode) ?? ThemeOptions[1];
    }

    private void RefreshLanguageOptions()
    {
        _syncing = true;
        try
        {
            RefreshLanguageOptionsCore();
        }
        finally
        {
            _syncing = false;
        }
    }

    private void RefreshLanguageOptionsCore()
    {
        var currentPref = _settings.Get(AppearanceSettings.Language);
        var options = ImmutableArray.CreateBuilder<LanguageOption>(1 + SupportedLanguages.All.Length);
        options.Add(new LanguageOption(LocalePreference.System, _localization[L10n.AppearanceLanguageFollowSystem]));
        foreach (var lang in SupportedLanguages.All)
            options.Add(new LanguageOption(new LocalePreference(lang.Code), lang.DisplayName));

        LanguageOptions = options.ToImmutable();
        SelectedLanguage = LanguageOptions.FirstOrDefault(o => o.Preference == currentPref)
            ?? LanguageOptions[0];

        var currentDocLang = _settings.Get(KnowledgeSettings.PreferredLanguage);
        var docOptions = ImmutableArray.CreateBuilder<DocLanguageOption>(1 + SupportedLanguages.All.Length);
        docOptions.Add(new DocLanguageOption(string.Empty, _localization[L10n.KbLanguageFollowUi]));
        foreach (var lang in SupportedLanguages.All)
            docOptions.Add(new DocLanguageOption(lang.Code, lang.DisplayName));

        DocLanguageOptions = docOptions.ToImmutable();
        SelectedDocLanguage = DocLanguageOptions.FirstOrDefault(o =>
            string.Equals(o.Code, currentDocLang, StringComparison.OrdinalIgnoreCase))
            ?? DocLanguageOptions[0];
    }

    private static ThemeMode ResolveEffectiveExplicitTheme() =>
        Avalonia.Application.Current?.ActualThemeVariant == ThemeVariant.Light
            ? ThemeMode.Light
            : ThemeMode.Dark;

    public void Dispose()
    {
        _subscription.Dispose();
        _backgroundWriteSub.Dispose();
        _backgroundWrites.Dispose();
    }
}
