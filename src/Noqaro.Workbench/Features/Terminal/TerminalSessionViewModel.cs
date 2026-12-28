using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Noqaro.Extensibility;
using Noqaro.Workbench.Shell;
using Noqaro.Workbench.Shell.Threading;
using R3;
using SvcSystems.UI.Terminal;

namespace Noqaro.Workbench.Features.Terminal;

internal sealed partial class TerminalSessionViewModel : ViewModelBase, IAsyncDisposable
{
    private readonly TerminalProfileService _profiles;
    private readonly IUiDispatcher _ui;
    private readonly ILocalization _localization;
    private readonly Action<string>? _onTitleChanged;
    private readonly Action? _onCloseRequested;
    private readonly TerminalSessionHost _host;
    private readonly IDisposable _fontSizeSub;
    private string _displayTitle;

    public TerminalSessionViewModel(
        string id,
        TerminalProfile profile,
        TerminalProfileService profiles,
        TerminalLauncher launcher,
        IUiDispatcher ui,
        ILocalization localization,
        Action<string>? onTitleChanged = null,
        Action? onCloseRequested = null)
        : base(localization, ui)
    {
        Id = id;
        Profile = profile;
        _profiles = profiles;
        _ui = ui;
        _localization = localization;
        _onTitleChanged = onTitleChanged;
        _onCloseRequested = onCloseRequested;
        _displayTitle = profile.DisplayName;

        WorkingDirectory = profiles.ResolveWorkingDirectory(profile);
        FontSize = profiles.FontSize;

        _host = new TerminalSessionHost(
            id,
            profile,
            WorkingDirectory,
            launcher,
            ui,
            (_, code) =>
            {
                IsExited = true;
                ExitedBannerText = _localization.Format(L10n.TerminalExitedBanner, ("code", code));
            },
            (_, reason) =>
            {
                IsExited = true;
                ExitedBannerText = _localization.Format(L10n.TerminalFaultedBanner, ("reason", reason));
            },
            profiles.Scrollback);

        Model = _host.Model;
        Model.Terminal.TitleChanged += OnModelTitleChanged;
        _fontSizeSub = profiles.FontSizeChanged.Subscribe(ui.OnUi<int>(size => FontSize = size));
    }

    public string Id { get; }
    public TerminalProfile Profile { get; }
    public string WorkingDirectory { get; }
    public TerminalControlModel Model { get; }
    public string DisplayTitle => _displayTitle;
    public bool SmartCopy => _profiles.SmartCopy;

    [ObservableProperty]
    public partial double FontSize { get; set; }

    [ObservableProperty]
    public partial bool IsExited { get; set; }

    [ObservableProperty]
    public partial string ExitedBannerText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsSearchOpen { get; set; }

    [ObservableProperty]
    public partial string SearchQuery { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string SearchMatchText { get; set; } = "0/0";

    public void Start() => _host.Start();

    [RelayCommand]
    public async Task RestartAsync()
    {
        IsExited = false;
        ExitedBannerText = string.Empty;
        ApplyDisplayTitle(Profile.DisplayName);
        await _host.RestartAsync();
    }

    [RelayCommand]
    public void Clear() => _host.ClearBuffer();

    [RelayCommand]
    public void RequestClose() => _onCloseRequested?.Invoke();

    [RelayCommand]
    public void ToggleSearch()
    {
        if (IsSearchOpen)
            CloseSearch();
        else
            OpenSearch();
    }

    [RelayCommand]
    public void OpenSearch() => IsSearchOpen = true;

    [RelayCommand]
    public void CloseSearch()
    {
        IsSearchOpen = false;
        SearchQuery = string.Empty;
        Model.Search(string.Empty);
        SearchMatchText = "0/0";
    }

    [RelayCommand]
    public void NextSearchMatch()
    {
        if (string.IsNullOrEmpty(SearchQuery))
            return;

        Model.SelectNextSearchResult();
        RefreshSearchCount();
    }

    [RelayCommand]
    public void PreviousSearchMatch()
    {
        if (string.IsNullOrEmpty(SearchQuery))
            return;

        Model.SelectPreviousSearchResult();
        RefreshSearchCount();
    }

    partial void OnSearchQueryChanged(string value)
    {
        Model.Search(value);
        RefreshSearchCount();
    }

    internal static string ResolveDisplayTitle(string profileTitle, string? applicationTitle, bool suppressApplicationTitle)
    {
        if (suppressApplicationTitle)
            return profileTitle;

        var sanitized = SanitizeApplicationTitle(applicationTitle);
        return sanitized.Length > 0 ? sanitized : profileTitle;
    }

    internal static string SanitizeApplicationTitle(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return string.Empty;

        var sb = new StringBuilder(raw.Length);
        var lastWasSpace = false;
        foreach (var ch in raw)
        {
            if (ch < 0x20 || ch == 0x7F)
            {
                if ((ch is '\r' or '\n' or '\t') && sb.Length > 0 && !lastWasSpace)
                {
                    sb.Append(' ');
                    lastWasSpace = true;
                }
                continue;
            }

            if (char.IsWhiteSpace(ch))
            {
                if (sb.Length > 0 && !lastWasSpace)
                {
                    sb.Append(' ');
                    lastWasSpace = true;
                }
                continue;
            }

            sb.Append(ch);
            lastWasSpace = false;
        }

        return sb.ToString().Trim();
    }

    private void OnModelTitleChanged(object? sender, EventArgs e)
    {
        if (Profile.SuppressApplicationTitle)
            return;

        var next = ResolveDisplayTitle(Profile.DisplayName, Model.Title, suppressApplicationTitle: false);
        if (_ui.CheckAccess())
            ApplyDisplayTitle(next);
        else
            _ui.Post(() => ApplyDisplayTitle(next));
    }

    private void ApplyDisplayTitle(string nextTitle)
    {
        if (string.Equals(_displayTitle, nextTitle, StringComparison.Ordinal))
            return;

        _displayTitle = nextTitle;
        OnPropertyChanged(nameof(DisplayTitle));
        _onTitleChanged?.Invoke(nextTitle);
    }

    private void RefreshSearchCount()
    {
        if (Model.SearchResultCount <= 0)
        {
            SearchMatchText = "0/0";
            return;
        }

        var current = Model.CurrentSearchResultIndex >= 0
            ? Model.CurrentSearchResultIndex + 1
            : 1;
        SearchMatchText = $"{current}/{Model.SearchResultCount}";
    }

    public async ValueTask DisposeAsync()
    {
        Model.Terminal.TitleChanged -= OnModelTitleChanged;
        _fontSizeSub.Dispose();
        await _host.DisposeAsync().ConfigureAwait(false);
    }
}
