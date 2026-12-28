using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Noqaro.Extensibility;
using Noqaro.Workbench.Commands;
using Noqaro.Workbench.Extensibility;
using Noqaro.Workbench.FileSystem;
using Noqaro.Workbench.Runtime;
using Noqaro.Workbench.Shell.Pickers;
using Noqaro.Workbench.Shell.Threading;
using Noqaro.Workbench.Shell.Windowing;
using R3;

namespace Noqaro.Workbench.Features.Extensions;

internal sealed partial class ExtensionsViewModel : ViewModelBase, IViewTab, IDisposable
{
    private readonly ExtensionManager _manager;
    private readonly ILocalization _localization;
    private readonly IUiDispatcher _ui;
    private readonly IPathPickerService? _pathPicker;
    private readonly FileSystemRegistry? _fileSystems;
    private readonly IClipboard? _clipboard;
    private readonly WorkbenchLifetime? _lifetime;
    private readonly IDisposable _managerSubscription;
    private readonly IDisposable? _devModeSubscription;
    private readonly IDisposable? _focusSubscription;
    private int _disposed;

    [ObservableProperty]
    public partial string FilterText { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsStatusAll))]
    [NotifyPropertyChangedFor(nameof(IsStatusEnabled))]
    [NotifyPropertyChangedFor(nameof(IsStatusDisabled))]
    [NotifyPropertyChangedFor(nameof(HasActiveFilters))]
    [NotifyPropertyChangedFor(nameof(ActiveFilterCount))]
    public partial ExtensionStatusFilter StatusFilter { get; set; } = ExtensionStatusFilter.All;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOriginAll))]
    [NotifyPropertyChangedFor(nameof(IsOriginInstalled))]
    [NotifyPropertyChangedFor(nameof(IsOriginBundled))]
    [NotifyPropertyChangedFor(nameof(IsOriginDev))]
    [NotifyPropertyChangedFor(nameof(HasActiveFilters))]
    [NotifyPropertyChangedFor(nameof(ActiveFilterCount))]
    public partial ExtensionOriginFilter OriginFilter { get; set; } = ExtensionOriginFilter.All;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    public partial ExtensionItemViewModel? SelectedItem { get; set; }

    [ObservableProperty]
    public partial bool HasItems { get; private set; }

    [ObservableProperty]
    public partial bool IsEmpty { get; private set; }

    [ObservableProperty]
    public partial bool NoMatches { get; private set; }

    [ObservableProperty]
    public partial bool IsDeveloperMode { get; private set; }

    [ObservableProperty]
    public partial bool HasPendingRestart { get; private set; }

    [ObservableProperty]
    public partial string RestartBannerText { get; private set; } = string.Empty;

    public ExtensionsViewModel(
        ExtensionManager manager,
        IDialogs dialogs,
        ILocalization localization,
        IUiDispatcher? ui = null,
        IPathPickerService? pathPicker = null,
        FileSystemRegistry? fileSystems = null,
        ISettings? settings = null,
        ExtensionFocusRequestStore? focusRequests = null,
        IClipboard? clipboard = null,
        WorkbenchLifetime? lifetime = null)
        : base(localization, ui ?? ImmediateUiDispatcher.Instance)
    {
        _manager = manager;
        _localization = localization;
        _ui = ui ?? ImmediateUiDispatcher.Instance;
        _pathPicker = pathPicker;
        _fileSystems = fileSystems;
        _clipboard = clipboard;
        _lifetime = lifetime;

        Overview = new ExtensionOverviewViewModel(manager, dialogs, localization, clipboard);

        if (settings is not null)
        {
            IsDeveloperMode = settings.Get(WorkbenchSettings.DeveloperMode);
            _devModeSubscription = settings.Observe(WorkbenchSettings.DeveloperMode)
                .Subscribe(enabled => _ui.Post(() => IsDeveloperMode = enabled));
        }

        _managerSubscription = _manager.State.Subscribe(OnSnapshotChanged);

        if (focusRequests is not null)
        {
            _focusSubscription = focusRequests.Pending.Subscribe(pending =>
            {
                if (pending is not { } id)
                    return;

                focusRequests.Clear();
                _ui.Post(() => FocusExtension(id));
            });
        }
    }

    public ExtensionOverviewViewModel Overview { get; }
    public ObservableCollection<ExtensionItemViewModel> Items { get; } = [];
    public bool HasSelection => SelectedItem is not null;

    public bool IsStatusAll => StatusFilter == ExtensionStatusFilter.All;
    public bool IsStatusEnabled => StatusFilter == ExtensionStatusFilter.Enabled;
    public bool IsStatusDisabled => StatusFilter == ExtensionStatusFilter.Disabled;

    public bool IsOriginAll => OriginFilter == ExtensionOriginFilter.All;
    public bool IsOriginInstalled => OriginFilter == ExtensionOriginFilter.Installed;
    public bool IsOriginBundled => OriginFilter == ExtensionOriginFilter.Bundled;
    public bool IsOriginDev => OriginFilter == ExtensionOriginFilter.DevelopmentLink;

    public int ActiveFilterCount =>
        (StatusFilter != ExtensionStatusFilter.All ? 1 : 0) + (OriginFilter != ExtensionOriginFilter.All ? 1 : 0);
    public bool HasActiveFilters => ActiveFilterCount > 0;

    public void FocusExtension(ExtensionId extensionId)
    {
        FilterText = string.Empty;
        StatusFilter = ExtensionStatusFilter.All;
        OriginFilter = ExtensionOriginFilter.All;
        var match = Items.FirstOrDefault(i => i.Id == extensionId);
        if (match is not null)
            SelectedItem = match;
    }

    protected override void OnLocaleChanged() => Refresh(_manager.Current);

    [RelayCommand]
    private void RequestRestart() => _lifetime?.RequestRestart();

    [RelayCommand]
    private void SelectStatusAll() => StatusFilter = ExtensionStatusFilter.All;

    [RelayCommand]
    private void SelectStatusEnabled() => StatusFilter = ExtensionStatusFilter.Enabled;

    [RelayCommand]
    private void SelectStatusDisabled() => StatusFilter = ExtensionStatusFilter.Disabled;

    [RelayCommand]
    private void SelectOriginAll() => OriginFilter = ExtensionOriginFilter.All;

    [RelayCommand]
    private void SelectOriginInstalled() => OriginFilter = ExtensionOriginFilter.Installed;

    [RelayCommand]
    private void SelectOriginBundled() => OriginFilter = ExtensionOriginFilter.Bundled;

    [RelayCommand]
    private void SelectOriginDev() => OriginFilter = ExtensionOriginFilter.DevelopmentLink;

    [RelayCommand]
    internal async Task BrowseAndInstallPackageAsync()
    {
        if (_pathPicker is null || _fileSystems is null)
            return;

        var picked = await _pathPicker.PickAsync(new PathPickerRequest(
            _localization[L10n.ExtensionsPickerTitle],
            new PickFile(HostContract.PackageFileExtension),
            ConfirmText: _localization[L10n.ExtensionsInstallButton],
            AllowedExtensions: [HostContract.PackageFileExtension]));

        if (picked is not { IsInitialized: true } uri || _fileSystems.TryGet(uri.Scheme) is not { } fs)
            return;

        var installedId = await Overview.InstallPackageAsync(fs, uri.Path);
        if (installedId is { } id)
            FocusExtension(id);
    }

    [RelayCommand]
    internal async Task BrowseAndLinkDirectoryAsync()
    {
        if (_pathPicker is null || _fileSystems is null)
            return;

        var picked = await _pathPicker.PickAsync(new PathPickerRequest(
            _localization[L10n.ExtensionsLinkPickerTitle],
            new PickDirectory(),
            ConfirmText: _localization[L10n.UriLinkConfirm],
            AllowedSchemes: [ResourceScheme.File]));

        if (picked is not { IsInitialized: true } uri || !_fileSystems.TryToLocalPath(uri, out var physicalDir))
            return;

        var linkedId = await Overview.LinkDirectoryAsync(physicalDir);
        if (linkedId is { } id)
            FocusExtension(id);
    }

    [RelayCommand]
    private Task CopySelectedIdAsync() =>
        SelectedItem?.IdText is { Length: > 0 } id && _clipboard is not null
            ? _clipboard.WriteTextAsync(id)
            : Task.CompletedTask;

    internal async Task HandleDroppedLocalPathAsync(string path)
    {
        ExtensionId? targetId = null;
        if (File.Exists(path) && path.EndsWith(HostContract.PackageFileExtension, StringComparison.OrdinalIgnoreCase))
            targetId = await Overview.InstallPackagePathAsync(path);
        else if (IsDeveloperMode && Directory.Exists(path))
            targetId = await Overview.LinkDirectoryAsync(path);

        if (targetId is { } id)
            FocusExtension(id);
    }

    partial void OnFilterTextChanged(string value) => Refresh(_manager.Current);
    partial void OnStatusFilterChanged(ExtensionStatusFilter value) => Refresh(_manager.Current);
    partial void OnOriginFilterChanged(ExtensionOriginFilter value) => Refresh(_manager.Current);

    partial void OnSelectedItemChanged(ExtensionItemViewModel? oldValue, ExtensionItemViewModel? newValue) =>
        Overview.SetSelectedExtension(newValue);

    [RelayCommand]
    private void ClearFilter()
    {
        FilterText = string.Empty;
        StatusFilter = ExtensionStatusFilter.All;
        OriginFilter = ExtensionOriginFilter.All;
    }

    private void OnItemToggleRequested(ExtensionItemViewModel item) =>
        Overview.ToggleEnabledAsync(item).ObserveBackground();

    private void OnSnapshotChanged(ExtensionSystemState next) =>
        _ui.Post(() => Refresh(next));

    private void Refresh(ExtensionSystemState state)
    {
        var selectedId = SelectedItem?.Id;
        var query = FilterText.Trim();

        Items.Clear();
        var pendingRestartCount = 0;

        foreach (var entry in state.OrderedRecords)
        {
            if (entry.RequiresRestart)
                pendingRestartCount++;

            if (!MatchesStatusFilter(entry, StatusFilter) || !MatchesOriginFilter(entry, OriginFilter))
                continue;

            var localizedName = _localization[entry.DisplayName];
            var localizedDesc = entry.Manifest.Description is null ? null : _localization[entry.Manifest.Description];

            if (!string.IsNullOrEmpty(query) &&
                !localizedName.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                !entry.Id.Value.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                !entry.Manifest.Publisher.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                !(localizedDesc?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false))
            {
                continue;
            }

            var icon = _manager.TryReadIconSource(entry);
            var deps = entry.Manifest.Dependencies
                .Select(d => new ExtensionRelationItemViewModel(
                    d.Id.Value,
                    state.Records.TryGetValue(d.Id, out var depRec) ? _localization[depRec.DisplayName] : d.Id.Value,
                    _localization[d.Reason]))
                .ToArray();
            var recs = entry.Manifest.Recommendations
                .Select(r => new ExtensionRelationItemViewModel(
                    r.Id.Value,
                    state.Records.TryGetValue(r.Id, out var recRec) ? _localization[recRec.DisplayName] : r.Id.Value,
                    _localization[r.Reason]))
                .ToArray();
            var unmetDeps = ExtensionActivationPlanner.FindUnmetDependencies(
                entry.Manifest,
                depId => state.Records.TryGetValue(depId, out var depRec) && depRec.IsEnabled && !depRec.IsUninstalling);

            Items.Add(new ExtensionItemViewModel(
                entry,
                _localization,
                icon,
                deps,
                recs,
                unmetDeps,
                OnItemToggleRequested));
        }

        HasPendingRestart = pendingRestartCount > 0;
        RestartBannerText = pendingRestartCount switch
        {
            <= 0 => string.Empty,
            1 => _localization[L10n.ExtensionsRestartBanner],
            _ => _localization.Format(L10n.ExtensionsRestartBannerCount, ("count", pendingRestartCount))
        };

        HasItems = Items.Count > 0;
        IsEmpty = state.Records.Count == 0;
        NoMatches = !IsEmpty && !HasItems;

        SelectedItem = selectedId is { } id
            ? Items.FirstOrDefault(i => i.Id == id) ?? Items.FirstOrDefault()
            : Items.FirstOrDefault();
    }

    private static bool MatchesStatusFilter(ExtensionRecord entry, ExtensionStatusFilter filter) => filter switch
    {
        ExtensionStatusFilter.Enabled => entry.IsEnabled && !entry.IsUninstalling,
        ExtensionStatusFilter.Disabled => !entry.IsEnabled || entry.IsUninstalling,
        _ => true
    };

    private static bool MatchesOriginFilter(ExtensionRecord entry, ExtensionOriginFilter filter) => filter switch
    {
        ExtensionOriginFilter.Installed => !entry.IsBundled && !entry.IsDevelopmentLink,
        ExtensionOriginFilter.Bundled => entry.IsBundled,
        ExtensionOriginFilter.DevelopmentLink => entry.IsDevelopmentLink,
        _ => true
    };

    ValueTask IAsyncDisposable.DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        _focusSubscription?.Dispose();
        _devModeSubscription?.Dispose();
        _managerSubscription.Dispose();
    }
}
