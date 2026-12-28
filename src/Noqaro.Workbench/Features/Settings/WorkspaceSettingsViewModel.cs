using System.Collections.Immutable;
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Noqaro.Extensibility;
using Noqaro.Workbench.Commands;
using Noqaro.Workbench.FileSystem;
using Noqaro.Workbench.Primitives;
using Noqaro.Workbench.Runtime;
using Noqaro.Workbench.Settings;
using Noqaro.Workbench.Shell.Threading;
using Noqaro.Workbench.Workspace;
using R3;

namespace Noqaro.Workbench.Features.Settings;

internal enum ExcludeScope
{
    Global = 0,
    Workspace = 1
}

internal sealed record SchemeProviderChoiceViewModel(
    ExtensionId Owner,
    string DisplayName,
    IconSource Icon)
{
    public string OwnerIdText => Owner.Value;
    public override string ToString() => $"{DisplayName} ({Owner.Value})";
}

internal sealed partial class SchemeProviderRowViewModel : ObservableObject
{
    private readonly Func<ResourceScheme, ExtensionId, Task> _onSelected;
    private bool _suppressCallback;

    public SchemeProviderRowViewModel(
        ResourceScheme scheme,
        IReadOnlyList<SchemeProviderChoiceViewModel> candidates,
        SchemeProviderChoiceViewModel? selected,
        Func<ResourceScheme, ExtensionId, Task> onSelected)
    {
        Scheme = scheme;
        SchemeLabel = $"{scheme.Value}://";
        Candidates = candidates;
        _onSelected = onSelected;

        _suppressCallback = true;
        SelectedProvider = selected;
        _suppressCallback = false;
    }

    public ResourceScheme Scheme { get; }
    public string SchemeLabel { get; }
    public IReadOnlyList<SchemeProviderChoiceViewModel> Candidates { get; }
    public bool HasMultipleProviders => Candidates.Count > 1;
    public bool IsSingleProvider => Candidates.Count == 1;
    public SchemeProviderChoiceViewModel? SingleProvider => Candidates.Count == 1 ? Candidates[0] : null;
    public bool IsAmbiguous => HasMultipleProviders && SelectedProvider is null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAmbiguous))]
    public partial SchemeProviderChoiceViewModel? SelectedProvider { get; set; }

    partial void OnSelectedProviderChanged(SchemeProviderChoiceViewModel? value)
    {
        if (_suppressCallback || value is null)
            return;

        _onSelected(Scheme, value.Owner).ObserveBackground();
    }
}

internal sealed class ExcludeRuleRow(string pattern, Func<string, Task> removeAsync)
{
    public string Pattern => pattern;
    public IAsyncRelayCommand RemoveCommand { get; } = new AsyncRelayCommand(() => removeAsync(pattern));
}

internal sealed class ExcludePresetItem(string pattern, Func<string, Task> addAsync)
{
    public string Pattern => pattern;
    public string Label => $"+ {pattern}";
    public IAsyncRelayCommand AddCommand { get; } = new AsyncRelayCommand(() => addAsync(pattern));
}

internal sealed partial class WorkspaceSettingsViewModel : ViewModelBase, ISettingsPage, IDisposable
{
    private static readonly string[] BuiltInPresets =
    [
        ".git",
        "node_modules",
        "bin",
        "obj",
        "dist",
        "target",
        "__pycache__",
        ".venv",
        "*.log"
    ];

    private readonly SettingsService _settings;
    private readonly WorkspaceService _workspace;
    private readonly FileSystemRegistry? _fileSystems;
    private readonly ILocalization _localization;
    private readonly IDisposable _settingsSub;
    private readonly IDisposable _limitSub;
    private readonly IDisposable _showHiddenSub;
    private readonly IDisposable _largeFileSub;
    private readonly IDisposable _workspaceSub;
    private readonly IDisposable _fsProvidersSettingSub;
    private readonly IDisposable? _fsRegistrySub;
    private bool _syncingLimit;
    private bool _syncingLargeFile;

    public WorkspaceSettingsViewModel(
        SettingsService settings,
        WorkspaceService workspace,
        ILocalization localization,
        IUiDispatcher ui,
        FileSystemRegistry? fileSystems = null)
        : base(localization, ui)
    {
        _settings = settings;
        _workspace = workspace;
        _fileSystems = fileSystems;
        _localization = localization;

        foreach (var preset in BuiltInPresets)
            Presets.Add(new ExcludePresetItem(preset, AddPatternAsync));

        _settingsSub = settings.Observe(WorkbenchSettings.WorkspaceExcludes).Subscribe(ui.OnUi<ImmutableArray<string>>(_ => Refresh()));
        _limitSub = settings.Observe(WorkbenchSettings.WorkspaceSearchMaxEntries).Subscribe(ui.OnUi<int>(ApplySearchLimit));
        _showHiddenSub = settings.Observe(WorkbenchSettings.ShowHiddenFiles).Subscribe(ui.OnUi<bool>(v => ShowHiddenFiles = v));
        _largeFileSub = settings.Observe(WorkbenchSettings.LargeFileWarningThresholdMb).Subscribe(ui.OnUi<int>(ApplyLargeFileThreshold));
        _workspaceSub = workspace.HostState.Subscribe(ui.OnUi<HostWorkspaceState>(_ => Refresh()));
        _fsProvidersSettingSub = settings.Observe(WorkbenchSettings.FileSystemProviders).Subscribe(ui.OnUi<ImmutableDictionary<ResourceScheme, ExtensionId>>(_ => RefreshSchemeProviders()));
        _fsRegistrySub = fileSystems?.Changed.Subscribe(ui.OnUi<Unit>(_ => RefreshSchemeProviders()));

        Refresh();
        RefreshSchemeProviders();
    }

    public ObservableCollection<ExcludeRuleRow> Rules { get; } = [];
    public ObservableCollection<ExcludePresetItem> Presets { get; } = [];
    public ObservableCollection<string> InheritedGlobalRules { get; } = [];
    public ObservableCollection<SchemeProviderRowViewModel> SchemeProviders { get; } = [];

    [ObservableProperty]
    public partial bool HasSchemeProviders { get; private set; }

    [ObservableProperty]
    public partial int SelectedScopeIndex { get; set; }

    [ObservableProperty]
    public partial string NewPattern { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool HasOpenWorkspace { get; private set; }

    [ObservableProperty]
    public partial bool HasRules { get; private set; }

    [ObservableProperty]
    public partial string ActiveSectionHeader { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string InheritedHeader { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial bool ShowHiddenFiles { get; private set; }

    [ObservableProperty]
    public partial decimal? LargeFileWarningThresholdMb { get; set; } = 20;

    [ObservableProperty]
    public partial decimal? SearchMaxEntries { get; set; } = 50_000;

    [RelayCommand]
    private Task ToggleShowHiddenFilesAsync() =>
        _settings.SetAsync(WorkbenchSettings.ShowHiddenFiles, !ShowHiddenFiles);

    partial void OnLargeFileWarningThresholdMbChanged(decimal? value)
    {
        if (_syncingLargeFile || value is not { } number)
            return;

        var clamped = Math.Clamp((int)decimal.Round(number), 0, 4096);
        if (clamped != _settings.Get(WorkbenchSettings.LargeFileWarningThresholdMb))
            _settings.SetAsync(WorkbenchSettings.LargeFileWarningThresholdMb, clamped).ObserveBackground();
    }

    private void ApplyLargeFileThreshold(int value)
    {
        var clamped = Math.Clamp(value, 0, 4096);
        _syncingLargeFile = true;
        try
        {
            LargeFileWarningThresholdMb = clamped;
        }
        finally
        {
            _syncingLargeFile = false;
        }
    }

    partial void OnSearchMaxEntriesChanged(decimal? value)
    {
        if (_syncingLimit || value is null)
            return;

        var clamped = Math.Clamp((int)value.Value, 1_000, 500_000);
        if (clamped != _settings.Get(WorkbenchSettings.WorkspaceSearchMaxEntries))
            _settings.SetAsync(WorkbenchSettings.WorkspaceSearchMaxEntries, clamped).ObserveBackground();
    }

    private void ApplySearchLimit(int value)
    {
        var clamped = Math.Clamp(value, 1_000, 500_000);
        _syncingLimit = true;
        try
        {
            SearchMaxEntries = clamped;
        }
        finally
        {
            _syncingLimit = false;
        }
    }

    public ExcludeScope ActiveScope => SelectedScopeIndex == (int)ExcludeScope.Workspace
        ? ExcludeScope.Workspace
        : ExcludeScope.Global;

    public bool IsGlobalScope => ActiveScope == ExcludeScope.Global;
    public bool IsWorkspaceScope => ActiveScope == ExcludeScope.Workspace;
    public bool CanEditActiveScope => IsGlobalScope || HasOpenWorkspace;
    public bool ShowNoWorkspaceHint => IsWorkspaceScope && !HasOpenWorkspace;
    public bool ShowEmptyRulesHint => CanEditActiveScope && !HasRules;
    public bool ShowInheritedGlobal => IsWorkspaceScope && HasOpenWorkspace && InheritedGlobalRules.Count > 0;

    partial void OnSelectedScopeIndexChanged(int value)
    {
        NotifyScopeVisibility();
        Refresh();
    }

    protected override void OnLocaleChanged()
    {
        Refresh();
        RefreshSchemeProviders();
    }

    [RelayCommand]
    private async Task AddRuleAsync()
    {
        var pattern = NewPattern.Trim();
        if (string.IsNullOrEmpty(pattern))
            return;

        NewPattern = string.Empty;
        await AddPatternAsync(pattern).ConfigureAwait(true);
    }

    [RelayCommand]
    private async Task ResetGlobalDefaultsAsync()
    {
        await _settings.SetAsync(WorkbenchSettings.WorkspaceExcludes, WorkspaceContract.DefaultExcludes).ConfigureAwait(true);
    }

    private async Task AddPatternAsync(string pattern)
    {
        var trimmed = pattern.Trim();
        if (string.IsNullOrEmpty(trimmed))
            return;

        if (IsGlobalScope)
        {
            var current = _settings.Get(WorkbenchSettings.WorkspaceExcludes);
            if (current.Contains(trimmed, StringComparer.OrdinalIgnoreCase))
                return;

            await _settings.SetAsync(WorkbenchSettings.WorkspaceExcludes, current.Add(trimmed)).ConfigureAwait(true);
        }
        else if (!_workspace.Current.IsEmpty)
        {
            var current = _workspace.Current.Excludes;
            if (current.Contains(trimmed, StringComparer.OrdinalIgnoreCase))
                return;

            await _workspace.UpdateExcludesAsync(current.Add(trimmed)).ConfigureAwait(true);
        }
    }

    private async Task RemovePatternAsync(string pattern)
    {
        if (IsGlobalScope)
        {
            var current = _settings.Get(WorkbenchSettings.WorkspaceExcludes);
            var next = current.RemoveAll(p => string.Equals(p, pattern, StringComparison.OrdinalIgnoreCase));
            if (next.Length != current.Length)
                await _settings.SetAsync(WorkbenchSettings.WorkspaceExcludes, next).ConfigureAwait(true);
        }
        else if (!_workspace.Current.IsEmpty)
        {
            var current = _workspace.Current.Excludes;
            var next = current.RemoveAll(p => string.Equals(p, pattern, StringComparison.OrdinalIgnoreCase));
            if (next.Length != current.Length)
                await _workspace.UpdateExcludesAsync(next).ConfigureAwait(true);
        }
    }

    private void Refresh()
    {
        var globalRules = _settings.Get(WorkbenchSettings.WorkspaceExcludes);
        HasOpenWorkspace = !_workspace.Current.IsEmpty;

        ActiveSectionHeader = IsGlobalScope
            ? _localization[L10n.WorkspaceExcludesGlobalHeader]
            : _localization[L10n.WorkspaceExcludesCurrentHeader];

        Rules.Clear();
        var active = IsGlobalScope
            ? globalRules
            : HasOpenWorkspace ? _workspace.Current.Excludes : [];

        foreach (var pattern in active)
            Rules.Add(new ExcludeRuleRow(pattern, RemovePatternAsync));

        HasRules = Rules.Count > 0;

        InheritedGlobalRules.Clear();
        foreach (var pattern in globalRules)
            InheritedGlobalRules.Add(pattern);

        InheritedHeader = _localization.Format(L10n.WorkspaceExcludesInheritedHeader, ("count", InheritedGlobalRules.Count));
        NotifyScopeVisibility();
    }

    private void RefreshSchemeProviders()
    {
        SchemeProviders.Clear();
        if (_fileSystems is null)
        {
            HasSchemeProviders = false;
            return;
        }

        var preferred = _settings.Get(WorkbenchSettings.FileSystemProviders);
        foreach (var scheme in _fileSystems.GetProviderSchemes())
        {
            var providers = _fileSystems.GetProviders(scheme);
            if (providers.IsEmpty)
                continue;

            var choices = providers
                .Select(p => new SchemeProviderChoiceViewModel(
                    p.Owner,
                    _localization[p.Entry.DisplayName],
                    p.Entry.Icon.Or(IntellijIcons.Nodes.Folder)))
                .ToArray();

            SchemeProviderChoiceViewModel? selected = null;
            if (choices.Length == 1)
            {
                selected = choices[0];
            }
            else if (preferred.TryGetValue(scheme, out var lockedOwner))
            {
                selected = choices.FirstOrDefault(c => c.Owner == lockedOwner);
            }

            SchemeProviders.Add(new SchemeProviderRowViewModel(
                scheme,
                choices,
                selected,
                SelectSchemeProviderAsync));
        }

        HasSchemeProviders = SchemeProviders.Count > 0;
    }

    private Task SelectSchemeProviderAsync(ResourceScheme scheme, ExtensionId owner) =>
        _fileSystems is not null
            ? _fileSystems.SelectProviderAsync(scheme, owner)
            : Task.CompletedTask;

    private void NotifyScopeVisibility()
    {
        OnPropertyChanged(nameof(IsGlobalScope));
        OnPropertyChanged(nameof(IsWorkspaceScope));
        OnPropertyChanged(nameof(CanEditActiveScope));
        OnPropertyChanged(nameof(ShowNoWorkspaceHint));
        OnPropertyChanged(nameof(ShowEmptyRulesHint));
        OnPropertyChanged(nameof(ShowInheritedGlobal));
    }

    public void Dispose()
    {
        _fsRegistrySub?.Dispose();
        _fsProvidersSettingSub.Dispose();
        _settingsSub.Dispose();
        _limitSub.Dispose();
        _showHiddenSub.Dispose();
        _largeFileSub.Dispose();
        _workspaceSub.Dispose();
    }
}
