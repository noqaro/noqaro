using System.Collections.Immutable;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Noqaro.Extensibility;
using Noqaro.Workbench.Features.Settings;
using Noqaro.Workbench.Runtime;
using Noqaro.Workbench.Shell;
using Noqaro.Workbench.Shell.Threading;
using R3;

namespace Noqaro.Workbench.Features.Terminal;

internal sealed partial class TerminalViewModel : ViewModelBase, IToolWindow, IAsyncDisposable
{
    private readonly TerminalProfileService _profiles;
    private readonly TerminalLauncher _launcher;
    private readonly IViewTabs _viewTabs;
    private readonly SettingsDialogLauncher _settingsDialog;
    private readonly IUiDispatcher _ui;
    private readonly ILocalization _localization;
    private readonly List<TerminalSessionViewModel> _sessions = [];
    private readonly List<Task> _pendingDisposals = [];
    private readonly ReactiveProperty<bool> _hasActiveSession = new(false);
    private readonly ReactiveProperty<bool> _isSearchOpen = new(false);
    private readonly ToolWindowCommandItem _newTabAction;
    private readonly IDisposable _profilesSub;
    private readonly IDisposable? _openSub;

    private int _nextId;
    private bool _initialized;

    public TerminalViewModel(
        TerminalProfileService profiles,
        TerminalLauncher launcher,
        IViewTabs viewTabs,
        SettingsDialogLauncher settingsDialog,
        IUiDispatcher ui,
        ILocalization localization,
        IToolWindowContext? context = null,
        IToolWindows? toolWindows = null)
        : base(localization, ui)
    {
        _profiles = profiles;
        _launcher = launcher;
        _viewTabs = viewTabs;
        _settingsDialog = settingsDialog;
        _ui = ui;
        _localization = localization;
        Chrome = context?.Chrome ?? new ToolWindowChrome();

        _newTabAction = ToolWindowAction.Command(
            L10n.TerminalNewTab,
            NewDefaultSessionCommand,
            IntellijIcons.General.Add);

        Chrome.SetActions(
            ToolWindowAction.Toggle(
                L10n.TerminalActionSearch,
                _isSearchOpen,
                _ => ToggleSearch(),
                IntellijIcons.General.Search,
                isEnabled: _hasActiveSession),
            ToolWindowAction.Command(
                L10n.TerminalActionClear,
                ClearActiveSessionCommand,
                IntellijIcons.General.Delete),
            ToolWindowAction.Command(
                L10n.TerminalActionRestart,
                RestartActiveSessionCommand,
                IntellijIcons.Run.Restart));

        RefreshTabs();
        RefreshOverflowMenu();

        _profilesSub = _profiles.Profiles.Skip(1).Subscribe(ui.OnUi<ImmutableArray<TerminalProfile>>(_ => RefreshOverflowMenu()));
        if (context is not null)
        {
            _openSub = context.IsOpen
                .Where(static isOpen => isOpen)
                .Take(1)
                .Subscribe(ui.OnUi<bool>(_ => EnsureDefaultSession()));
        }
        else if (toolWindows is not null)
        {
            _openSub = toolWindows.ObserveOpen<TerminalViewModel>()
                .Where(static isOpen => isOpen)
                .Take(1)
                .Subscribe(ui.OnUi<bool>(_ => EnsureDefaultSession()));
        }
    }

    public ToolWindowChrome Chrome { get; }

    public ImmutableArray<TerminalProfile> Profiles => _profiles.CurrentProfiles;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RestartActiveSessionCommand))]
    [NotifyCanExecuteChangedFor(nameof(ClearActiveSessionCommand))]
    [NotifyCanExecuteChangedFor(nameof(CloseActiveTabCommand))]
    public partial TerminalSessionViewModel? ActiveSession { get; set; }

    [ObservableProperty]
    public partial bool HasSessions { get; set; }

    partial void OnActiveSessionChanging(TerminalSessionViewModel? value)
    {
        if (ActiveSession is not null)
            ActiveSession.PropertyChanged -= OnActiveSessionPropertyChanged;
    }

    partial void OnActiveSessionChanged(TerminalSessionViewModel? value)
    {
        if (value is not null)
            value.PropertyChanged += OnActiveSessionPropertyChanged;

        var hasActive = value is not null;
        _hasActiveSession.Value = hasActive;
        _isSearchOpen.Value = value?.IsSearchOpen ?? false;
        Chrome.SetAlwaysShowActions(hasActive);
    }

    private void OnActiveSessionPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(TerminalSessionViewModel.IsSearchOpen))
            _isSearchOpen.Value = ActiveSession?.IsSearchOpen ?? false;
    }

    public void EnsureDefaultSession()
    {
        if (_initialized)
            return;

        _initialized = true;
        if (_sessions.Count == 0)
            NewDefaultSession();
    }

    [RelayCommand]
    public void NewDefaultSession() => OpenProfile(_profiles.DefaultProfile);

    public void OpenProfile(TerminalProfile profile)
    {
        _initialized = true;
        var id = $"term_{Interlocked.Increment(ref _nextId)}";
        var session = new TerminalSessionViewModel(
            id,
            profile,
            _profiles,
            _launcher,
            _ui,
            _localization,
            onTitleChanged: _ => RefreshTabs(),
            onCloseRequested: () => CloseTab(id));

        _sessions.Add(session);
        ActiveSession = session;
        HasSessions = true;
        session.Start();
        RefreshTabs();
    }

    public Task OpenInEditorAreaAsync(TerminalProfile? profile = null)
    {
        var resolved = profile ?? _profiles.DefaultProfile;
        var key = _profiles.CreateEditorInstanceKey(resolved);
        return _viewTabs.OpenAsync<TerminalTabViewModel>(key);
    }

    public void SelectTab(string id)
    {
        var session = FindSession(id);
        if (session is null || ReferenceEquals(ActiveSession, session))
            return;

        ActiveSession = session;
        Chrome.SelectTab(session.Id);
    }

    public void CloseTab(string id)
    {
        var index = _sessions.FindIndex(s => string.Equals(s.Id, id, StringComparison.Ordinal));
        if (index < 0)
            return;

        var closing = _sessions[index];
        _sessions.RemoveAt(index);

        if (ReferenceEquals(ActiveSession, closing))
        {
            ActiveSession = _sessions.Count == 0
                ? null
                : _sessions[Math.Min(index, _sessions.Count - 1)];
        }

        HasSessions = _sessions.Count > 0;
        TrackDisposal(closing.DisposeAsync().AsTask());
        RefreshTabs();
    }

    [RelayCommand(CanExecute = nameof(CanActOnActiveSession))]
    public void CloseActiveTab()
    {
        if (ActiveSession is { } active)
            CloseTab(active.Id);
    }

    [RelayCommand(CanExecute = nameof(CanActOnActiveSession))]
    public void RestartActiveSession()
    {
        if (ActiveSession is { } active)
            TrackDisposal(active.RestartAsync());
    }

    [RelayCommand(CanExecute = nameof(CanActOnActiveSession))]
    public void ClearActiveSession() => ActiveSession?.Clear();

    private bool CanActOnActiveSession() => ActiveSession is not null;

    [RelayCommand]
    public void ToggleSearch()
    {
        ActiveSession?.ToggleSearch();
        _isSearchOpen.Value = ActiveSession?.IsSearchOpen ?? false;
    }

    private TerminalSessionViewModel? FindSession(string id)
    {
        foreach (var session in _sessions)
        {
            if (string.Equals(session.Id, id, StringComparison.Ordinal))
                return session;
        }

        return null;
    }

    private void RefreshTabs()
    {
        var tabs = ImmutableArray.CreateBuilder<ToolWindowTab>(_sessions.Count);
        foreach (var session in _sessions)
            tabs.Add(new ToolWindowTab(session.Id, session.DisplayTitle, IsClosable: true));

        Chrome.SetTabs(
            tabs.MoveToImmutable(),
            activeTabId: ActiveSession?.Id,
            onSelect: SelectTab,
            onClose: CloseTab,
            addTabAction: _newTabAction);
    }

    private void RefreshOverflowMenu()
    {
        var profiles = _profiles.CurrentProfiles;
        var overflow = ImmutableArray.CreateBuilder<ToolWindowMenuItem>(profiles.Length + 4);
        var hasCustom = false;

        foreach (var profile in profiles)
        {
            if (!profile.IsBuiltIn && !hasCustom)
            {
                hasCustom = true;
                overflow.Add(ToolWindowAction.Separator);
            }

            var profileId = profile.Id;
            overflow.Add(ToolWindowAction.Command(
                profile.DisplayName,
                () => OpenProfile(_profiles.ResolveProfile(profileId)),
                IntellijIcons.FileTypes.Shell));
        }

        overflow.Add(ToolWindowAction.Separator);
        overflow.Add(ToolWindowAction.Command(
            L10n.TerminalOpenInEditor,
            _ => OpenInEditorAreaAsync(),
            IntellijIcons.General.Layout));
        overflow.Add(ToolWindowAction.Command(
            L10n.TerminalOpenSettings,
            _ => _settingsDialog.ShowOrActivateAsync($"{HostContract.WorkbenchOwnerId}/terminal"),
            IntellijIcons.General.Settings));

        Chrome.SetOverflowActions(overflow.ToImmutable().AsSpan());
    }

    private void TrackDisposal(Task task)
    {
        _pendingDisposals.RemoveAll(t => t.IsCompleted);
        _pendingDisposals.Add(task);
    }

    public async ValueTask DisposeAsync()
    {
        _openSub?.Dispose();
        _profilesSub.Dispose();
        if (ActiveSession is not null)
            ActiveSession.PropertyChanged -= OnActiveSessionPropertyChanged;

        var sessions = _sessions.ToArray();
        _sessions.Clear();

        foreach (var session in sessions)
            await session.DisposeAsync().ConfigureAwait(false);

        if (_pendingDisposals.Count > 0)
            await Task.WhenAll(_pendingDisposals).ConfigureAwait(false);

        _pendingDisposals.Clear();
        _hasActiveSession.Dispose();
        _isSearchOpen.Dispose();
    }
}
