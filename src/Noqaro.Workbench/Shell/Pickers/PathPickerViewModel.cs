using System.Collections.Immutable;
using System.Collections.ObjectModel;

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Noqaro.Workbench.Documents;
using Noqaro.Workbench.Extensibility;
using Noqaro.Workbench.Runtime;
using Noqaro.Workbench.Workspace;
using Noqaro.Extensibility;
using Noqaro.Workbench.FileSystem;
using Noqaro.Jewel;
using Noqaro.Jewel.Controls;
using Noqaro.Workbench.Shell.Collections;
using Noqaro.Workbench.Shell.Threading;
using R3;
using Zio;

namespace Noqaro.Workbench.Shell.Pickers;

internal sealed partial class PathPickerViewModel : ViewModelBase, IDialogContext, IDisposable
{
    private readonly FileSystemRegistry _fileSystems;
    private readonly IReadOnlyList<WorkspaceMount> _mounts;
    private readonly ImmutableArray<ResourceUri> _recentDirectories;
    private ImmutableArray<ResourceUri> _existingRecentDirectories = [];
    private readonly EditorResolver _editorResolver;
    private readonly ContributionRegistry? _contributions;
    private readonly ILocalization _localization;
    private readonly IUiDispatcher _ui;
    private readonly ImmutableArray<ResourceScheme> _allowedSchemes;
    private readonly CancellationTokenSource _disposeCts = new();
    private readonly Subject<string> _filterSubject = new();
    private readonly IDisposable _filterSubscription;
    private readonly IDisposable _connectionSubscription;
    private CancellationTokenSource? _loadCts;
    private PathPickerState _state;
    private bool _syncing;

    [ObservableProperty]
    public partial string AddressInput { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsEditingAddress { get; private set; }

    [ObservableProperty]
    public partial OutlineKind AddressOutline { get; private set; } = OutlineKind.None;

    [ObservableProperty]
    public partial string? AddressValidationMessage { get; private set; }

    public string SchemePrefix => $"{_state.Scheme.Value}:";

    [ObservableProperty]
    public partial string FilterText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string FileNameInput { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsCreatingFolder { get; private set; }

    [ObservableProperty]
    public partial string NewFolderName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial OutlineKind NewFolderOutline { get; private set; } = OutlineKind.None;

    [ObservableProperty]
    public partial string? NewFolderValidationMessage { get; private set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(OpenCommand))]
    public partial PathPickerEntryItem? SelectedEntry { get; set; }

    [ObservableProperty]
    public partial PathPickerExtensionFilterOption? SelectedExtensionFilter { get; set; }

    public bool IsLoading => _state.Listing.IsLoading;
    public bool IsSchemeConnecting => _state.Listing is PathPickerListing.Connecting;
    public bool IsSchemeDisconnected => _state.Listing is PathPickerListing.Disconnected;
    public string DisconnectedTitle => _state.Listing is PathPickerListing.Disconnected { RequiresInteraction: true }
        ? _localization[L10n.FsInteractionRequiredTitle]
        : _localization[L10n.FsDisconnectedTitle];
    public string DisconnectedDescription => _state.Listing is PathPickerListing.Disconnected disconnected
        ? !string.IsNullOrWhiteSpace(disconnected.Reason)
            ? disconnected.Reason
            : disconnected.RequiresInteraction
                ? _localization.Format(L10n.FsInteractionRequiredDescription, ("scheme", _state.Scheme.Value))
                : _localization.Format(L10n.FsDisconnectedDescription, ("scheme", _state.Scheme.Value))
        : string.Empty;
    public bool HasDirectoryError => _state.Listing is PathPickerListing.Failed;
    public string DirectoryErrorTitle => _state.Listing is PathPickerListing.Failed failed
        ? failed.Kind switch
        {
            PathPickerErrorKind.AccessDenied => _localization[L10n.ExplorerErrorAccessDenied],
            PathPickerErrorKind.DirectoryNotFound => _localization[L10n.ExplorerErrorNotFound],
            _ => _localization[L10n.ExplorerErrorReadFailed]
        }
        : string.Empty;
    public string DirectoryErrorDescription => _state.Listing is PathPickerListing.Failed failed ? failed.Message : string.Empty;

    [ObservableProperty]
    public partial bool IsEmptyDirectory { get; private set; }

    [ObservableProperty]
    public partial bool IsNoMatches { get; private set; }

    [ObservableProperty]
    public partial bool HasEntries { get; private set; }

    [ObservableProperty]
    public partial string SummaryText { get; private set; } = string.Empty;

    public bool CanGoBack => _state.CanGoBack;
    public bool CanGoForward => _state.CanGoForward;
    public bool CanGoUp => _state.CanGoUp;
    public bool CanOpen => _state.CanOpen;
    public bool CanCreateFolder => _state.CanCreateFolder;

    [ObservableProperty]
    public partial bool ShowHiddenFiles { get; set; }

    [ObservableProperty]
    public partial bool IsDetailsOpen { get; set; }

    public bool IsOverwriteWarning => _state.IsOverwriteWarning;
    public string TargetUriText => _state.TargetResource?.ToString() ?? _localization[L10n.PathPickerTargetNone];

    [ObservableProperty]
    public partial bool HasDetailsSelection { get; private set; }

    [ObservableProperty]
    public partial IconSource DetailsIcon { get; private set; }

    [ObservableProperty]
    public partial string DetailsName { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string DetailsKind { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string DetailsSize { get; private set; } = "—";

    [ObservableProperty]
    public partial string DetailsCreated { get; private set; } = "—";

    [ObservableProperty]
    public partial string DetailsModified { get; private set; } = "—";

    [ObservableProperty]
    public partial string DetailsAccessed { get; private set; } = "—";

    [ObservableProperty]
    public partial string DetailsScheme { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string DetailsUri { get; private set; } = string.Empty;

    public PathPickerViewModel(
        FileSystemRegistry fileSystems,
        IReadOnlyList<WorkspaceMount> mounts,
        EditorResolver editorResolver,
        PathPickerRequest request,
        bool initialShowHiddenFiles,
        ILocalization localization,
        IUiDispatcher ui,
        ImmutableArray<ResourceUri> recentDirectories = default,
        ContributionRegistry? contributions = null)
    {
        _fileSystems = fileSystems;
        _mounts = mounts;
        _recentDirectories = recentDirectories.IsDefault ? [] : recentDirectories;
        _editorResolver = editorResolver;
        _contributions = contributions;
        _localization = localization;
        _ui = ui;

        var allSchemes = fileSystems.GetSchemes();
        if (!request.AllowedSchemes.IsDefaultOrEmpty)
        {
            var allowedSet = request.AllowedSchemes.ToHashSet();
            var filtered = allSchemes.Where(allowedSet.Contains).ToImmutableArray();
            _allowedSchemes = filtered.Length > 0 ? filtered : [.. request.AllowedSchemes.Distinct()];
        }
        else
        {
            _allowedSchemes = allSchemes.IsDefaultOrEmpty ? [ResourceScheme.File] : allSchemes;
        }

        var normalizedExtensions = request.Mode.Value is PickDirectory ? [] : NormalizeExtensions(request);
        var saveTarget = request.Mode.Value is SaveFile save ? save.SuggestedTarget : null;

        Attribution = request.Attribution;
        HasAttribution = request.Attribution is not null;
        AttributionHeader = request.Attribution is null
            ? string.Empty
            : _localization.Format(L10n.PathPickerRequestedBy, ("name", _localization[request.Attribution.ExtensionDisplayName]));
        AttributionDetails = request.Attribution?.ExtensionId.Value ?? string.Empty;

        var firstSource = mounts
            .Select(static m => m.Status.Value is MountReady r ? (ResourceUri?)r.Root : null)
            .FirstOrDefault(static s => s is not null);
        var lastRecent = ResolveMostRecentValidDirectory();
        var initialScheme = ResolveInitialScheme(saveTarget?.Scheme, request.InitialScheme, lastRecent?.Scheme, firstSource?.Scheme);
        var initialDir = ResolveInitialDirectory(initialScheme, saveTarget, request.InitialDirectory, lastRecent, firstSource);
        var initialFileName = saveTarget is { } s ? s.Path.GetName() : string.Empty;

        IsSaveMode = request.Mode.Value is SaveFile;
        HasExtensionFilter = normalizedExtensions.Length > 0;
        ShowBottomFormBar = IsSaveMode || HasExtensionFilter;
        HasMultipleSchemes = _allowedSchemes.Length > 1;

        OpenButtonText = request.ConfirmText
            ?? request.Mode switch
            {
                SaveFile => _localization[L10n.CommonSave],
                PickFile => _localization[L10n.CommonOpen],
                PickDirectory => _localization[L10n.PathPickerConfirmSelectFolder]
            };

        if (HasExtensionFilter)
        {
            var patterns = string.Join(", ", normalizedExtensions.Select(static e => "*" + e));
            ExtensionFilterOptions.Add(new PathPickerExtensionFilterOption(
                true,
                _localization.Format(L10n.PathPickerFilterMatchingFiles, ("patterns", patterns))));
            ExtensionFilterOptions.Add(new PathPickerExtensionFilterOption(
                false,
                _localization[L10n.PathPickerFilterAllFiles]));
        }

        _state = new PathPickerState(
            Mode: request.Mode,
            Scheme: initialScheme,
            CurrentPath: initialDir,
            History: [new ResourceUri(initialScheme, initialDir)],
            HistoryIndex: 0,
            Generation: 0,
            Listing: PathPickerListing.Idle.Instance,
            AllowedExtensions: normalizedExtensions,
            SelectedPath: null,
            FileName: initialFileName,
            FilterText: string.Empty,
            ShowHiddenFiles: initialShowHiddenFiles,
            UseExtensionFilter: HasExtensionFilter,
            IsDetailsOpen: false,
            SortColumn: PathPickerSortColumn.Name,
            SortAscending: true,
            Attribution: request.Attribution);

        _filterSubscription = _filterSubject
            .Debounce(TimeSpan.FromMilliseconds(90))
            .Subscribe(query => _ui.Post(() =>
            {
                if (!_disposeCts.IsCancellationRequested && string.Equals(FilterText, query, StringComparison.Ordinal))
                    ApplyState(_state with { FilterText = query });
            }));

        _connectionSubscription = _fileSystems.ConnectionStateChanged.Subscribe(change => _ui.Post(() =>
        {
            if (_disposeCts.IsCancellationRequested)
                return;

            if (change.State.Value is FileSystemConnected)
                ProbeRecentDirectoriesAsync().ObserveBackground();

            if (change.Scheme != _state.Scheme)
                return;

            RefreshSidebar(_state);
            switch (change.State.Value)
            {
                case FileSystemConnected:
                    var (refreshed, load) = _state.Refresh();
                    ApplyState(refreshed, load);
                    break;
                case FileSystemConnecting:
                    ApplyState(_state.WithConnecting(_state.Generation));
                    break;
                case FileSystemDisconnected disconnected:
                    ApplyState(_state.WithDisconnected(_state.Generation, disconnected.RequiresInteraction, disconnected.Reason));
                    break;
            }
        }));

        _syncing = true;
        try
        {
            FileNameInput = initialFileName;
            ShowHiddenFiles = initialShowHiddenFiles;
            IsDetailsOpen = false;
            SelectedExtensionFilter = ExtensionFilterOptions.FirstOrDefault();
            AddressInput = new ResourceUri(initialScheme, initialDir).ToString();
        }
        finally
        {
            _syncing = false;
        }

        ProjectState(previous: null, _state);
        ProbeRecentDirectoriesAsync().ObserveBackground();
        NavigateTo(initialScheme, initialDir, recordHistory: false);
    }

    public bool IsSaveMode { get; }
    public bool HasExtensionFilter { get; }
    public bool ShowBottomFormBar { get; }
    public bool HasMultipleSchemes { get; }
    public bool HasWorkspaceMounts => WorkspaceMounts.Count > 0;
    public bool HasRecentDirectories => RecentDirectories.Count > 0;
    public string OpenButtonText { get; }
    public PathPickerAttribution? Attribution { get; }
    public bool HasAttribution { get; }
    public string AttributionHeader { get; }
    public string AttributionDetails { get; }

    public ObservableCollection<PathPickerSchemeItem> Sources { get; } = [];
    public ObservableCollection<PathPickerWorkspaceMountItem> WorkspaceMounts { get; } = [];
    public ObservableCollection<PathPickerRecentDirectoryItem> RecentDirectories { get; } = [];
    public ObservableCollection<PathPickerFavoriteItem> Favorites { get; } = [];
    public ObservableCollection<PathPickerBreadcrumbItem> Breadcrumbs { get; } = [];
    public ObservableCollection<PathPickerEntryItem> Entries { get; } = [];
    public ObservableCollection<PathPickerExtensionFilterOption> ExtensionFilterOptions { get; } = [];
    public ObservableCollection<string> DetailsAttributes { get; } = [];

    public event EventHandler<object?>? RequestClose;

    public void Close() => RequestClose?.Invoke(this, null);

    partial void OnAddressInputChanged(string value)
    {
        if (!_syncing && AddressOutline != OutlineKind.None)
            ClearAddressValidation();
    }

    partial void OnNewFolderNameChanged(string value)
    {
        if (!_syncing && NewFolderOutline != OutlineKind.None)
            ClearNewFolderValidation();
    }

    partial void OnFilterTextChanged(string value)
    {
        if (_syncing)
            return;

        if (string.IsNullOrEmpty(value))
            ApplyState(_state with { FilterText = string.Empty });
        else
            _filterSubject.OnNext(value);
    }

    partial void OnFileNameInputChanged(string value)
    {
        if (_syncing)
            return;

        ApplyState(_state with { FileName = value });
    }

    partial void OnSelectedEntryChanged(PathPickerEntryItem? value)
    {
        if (_syncing)
            return;

        ApplyState(_state.WithSelection(value?.Path));
    }

    partial void OnShowHiddenFilesChanged(bool value)
    {
        if (_syncing)
            return;

        ApplyState(_state with { ShowHiddenFiles = value });
    }

    partial void OnIsDetailsOpenChanged(bool value)
    {
        if (_syncing)
            return;

        if (_state.IsDetailsOpen != value)
            ApplyState(_state with { IsDetailsOpen = value });
    }

    partial void OnSelectedExtensionFilterChanged(PathPickerExtensionFilterOption? value)
    {
        if (_syncing || value is null)
            return;

        ApplyState(_state with { UseExtensionFilter = value.UseExtensionFilter });
    }

    [RelayCommand(CanExecute = nameof(CanGoBack))]
    private void GoBack()
    {
        var (next, load) = _state.GoBack();
        ApplyState(next, load);
    }

    [RelayCommand(CanExecute = nameof(CanGoForward))]
    private void GoForward()
    {
        var (next, load) = _state.GoForward();
        ApplyState(next, load);
    }

    [RelayCommand(CanExecute = nameof(CanGoUp))]
    private void GoUp()
    {
        var (next, load) = _state.GoUp();
        ApplyState(next, load);
    }

    [RelayCommand]
    private void Refresh()
    {
        var (next, load) = _state.Refresh();
        ApplyState(next, load);
    }

    [RelayCommand]
    private void ToggleDetails() => IsDetailsOpen = !IsDetailsOpen;

    [RelayCommand]
    private void ToggleHiddenFiles() => ShowHiddenFiles = !ShowHiddenFiles;

    [RelayCommand]
    private void ClearFilter() => FilterText = string.Empty;

    [RelayCommand]
    private void BeginEditAddress()
    {
        ClearAddressValidation();
        AddressInput = new ResourceUri(_state.Scheme, _state.CurrentPath).ToString();
        IsEditingAddress = true;
    }

    [RelayCommand]
    private void CommitAddress()
    {
        if (!PathPickerPathParser.TryParseInput(AddressInput, _state.Scheme, out var scheme, out var path))
        {
            SetAddressValidation(_localization.Format(L10n.PathPickerErrorInvalidPath, ("path", AddressInput)));
            return;
        }

        if (!_allowedSchemes.Contains(scheme))
        {
            SetAddressValidation(_localization.Format(L10n.PathPickerErrorUnknownScheme, ("scheme", scheme.Value)));
            return;
        }

        ClearAddressValidation();
        IsEditingAddress = false;
        NavigateTo(scheme, path);
    }

    [RelayCommand]
    private void CancelEditAddress()
    {
        ClearAddressValidation();
        IsEditingAddress = false;
        AddressInput = new ResourceUri(_state.Scheme, _state.CurrentPath).ToString();
    }

    [RelayCommand]
    private void NavigateToScheme(PathPickerSchemeItem? item)
    {
        if (item is not null)
            NavigateTo(item.Scheme, UPath.Root);
    }

    [RelayCommand]
    private void NavigateToWorkspaceMount(PathPickerWorkspaceMountItem? item)
    {
        if (item is not null)
            NavigateTo(item.Scheme, item.Path);
    }

    [RelayCommand]
    private void NavigateToRecentDirectory(PathPickerRecentDirectoryItem? item)
    {
        if (item is not null)
            NavigateTo(item.Scheme, item.Path);
    }

    [RelayCommand]
    private void NavigateToFavorite(PathPickerFavoriteItem? item)
    {
        if (item is not null)
            NavigateTo(_state.Scheme, item.Path);
    }

    [RelayCommand]
    private void NavigateToBreadcrumb(PathPickerBreadcrumbItem? item)
    {
        if (item is not null)
            NavigateTo(_state.Scheme, item.Path);
    }

    [RelayCommand(CanExecute = nameof(CanCreateFolder))]
    private void BeginNewFolder()
    {
        ClearNewFolderValidation();
        NewFolderName = string.Empty;
        IsCreatingFolder = true;
    }

    [RelayCommand]
    private void CancelNewFolder()
    {
        ClearNewFolderValidation();
        IsCreatingFolder = false;
        NewFolderName = string.Empty;
    }

    [RelayCommand]
    private async Task CommitNewFolderAsync()
    {
        if (_state.ValidatedRoot is not { } root)
            return;

        var name = NewFolderName.Trim();
        if (string.IsNullOrEmpty(name) || name is "." or ".." || name.Contains('/') || name.Contains('\\'))
        {
            SetNewFolderValidation(_localization[L10n.PathPickerErrorInvalidFolderName]);
            return;
        }

        if (_fileSystems.TryGet(root.Scheme) is not { } fs)
        {
            SetNewFolderValidation(_localization.Format(L10n.PathPickerErrorUnknownScheme, ("scheme", root.Scheme.Value)));
            return;
        }

        var targetPath = root.Path / name;
        var (exists, errorMessage) = await Task.Run(async () =>
        {
            if (await fs.DirectoryExistsAsync(targetPath, _disposeCts.Token).ConfigureAwait(false) ||
                await fs.FileExistsAsync(targetPath, _disposeCts.Token).ConfigureAwait(false))
            {
                return (true, (string?)null);
            }

            try
            {
                await fs.CreateDirectoryAsync(targetPath, _disposeCts.Token).ConfigureAwait(false);
                return (false, (string?)null);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
            {
                return (false, ex.Message);
            }
        }, _disposeCts.Token).ConfigureAwait(true);

        if (_disposeCts.IsCancellationRequested)
            return;

        if (exists)
        {
            SetNewFolderValidation(_localization.Format(L10n.PathPickerErrorAlreadyExists, ("name", name)));
            return;
        }

        if (errorMessage is not null)
        {
            SetNewFolderValidation(errorMessage);
            return;
        }

        ClearNewFolderValidation();
        IsCreatingFolder = false;
        NewFolderName = string.Empty;
        ApplyState(_state.WithSelection(targetPath));
        Refresh();
    }

    internal void ActivateItem(PathPickerEntryItem item)
    {
        if (item.IsDirectory)
        {
            NavigateTo(_state.Scheme, item.Path);
            return;
        }

        if (_state.IsPickFileMode && !item.IsDimmed)
        {
            ApplyState(_state.WithSelection(item.Path));
            if (_state.TargetResource is { } target)
                RequestClose?.Invoke(this, target);
        }
    }

    [RelayCommand(CanExecute = nameof(CanOpen))]
    private void Open()
    {
        if (_state.TargetResource is { } target)
            RequestClose?.Invoke(this, target);
    }

    [RelayCommand]
    private void Cancel() => Close();

    private bool CanConnectScheme() => _state.Listing is PathPickerListing.Disconnected;

    [RelayCommand(CanExecute = nameof(CanConnectScheme))]
    private async Task ConnectSchemeAsync()
    {
        var scheme = _state.Scheme;
        var generation = _state.Generation;
        ApplyState(_state.WithConnecting(generation));

        var result = await _fileSystems.ConnectAsync(scheme, FileSystemConnectMode.Interactive, _disposeCts.Token);
        if (_disposeCts.IsCancellationRequested || _state.Scheme != scheme)
            return;

        if (result.Value is FileSystemConnected)
        {
            RefreshSidebar(_state);
            if (_state.Listing is not PathPickerListing.Ready && _state.Listing is not PathPickerListing.Loading)
            {
                var (refreshed, load) = _state.Refresh();
                ApplyState(refreshed, load);
            }
        }
        else if (_fileSystems.TryGetConnectionState(scheme, out var connState) &&
                 connState.Value is FileSystemDisconnected disconnected)
        {
            ApplyState(_state.WithDisconnected(_state.Generation, disconnected.RequiresInteraction, disconnected.Reason));
        }
    }

    private void NavigateTo(ResourceScheme scheme, UPath path, bool recordHistory = true)
    {
        var (next, load) = _state.Navigate(scheme, path, recordHistory);
        ApplyState(next, load);
    }

    private void ApplyState(PathPickerState next, PathPickerLoadRequest? load = null)
    {
        var previous = _state;
        _state = next;
        ProjectState(previous, _state);

        if (load is { } request)
            ExecuteLoadDirectoryAsync(request).ObserveBackground();
    }

    private async Task ExecuteLoadDirectoryAsync(PathPickerLoadRequest load)
    {
        _loadCts?.Cancel();
        _loadCts?.Dispose();
        _loadCts = CancellationTokenSource.CreateLinkedTokenSource(_disposeCts.Token);
        var ct = _loadCts.Token;

        try
        {
            if (_fileSystems.NeedsSilentConnect(load.Scheme))
            {
                await _ui.InvokeAsync(() =>
                {
                    if (!ct.IsCancellationRequested)
                        ApplyState(_state.WithConnecting(load.Generation));
                });

                await _fileSystems.ConnectAsync(load.Scheme, FileSystemConnectMode.Silent, ct);
                if (ct.IsCancellationRequested)
                    return;
            }

            if (_fileSystems.TryGetConnectionState(load.Scheme, out var connState) &&
                connState.Value is not FileSystemConnected)
            {
                await _ui.InvokeAsync(() =>
                {
                    if (ct.IsCancellationRequested)
                        return;

                    RefreshSidebar(_state);
                    ApplyState(connState.Value switch
                    {
                        FileSystemConnecting => _state.WithConnecting(load.Generation),
                        FileSystemDisconnected d => _state.WithDisconnected(load.Generation, d.RequiresInteraction, d.Reason),
                        _ => _state
                    });
                });
                return;
            }

            PathPickerReadResult readResult = await Task.Run(
                () => PathPickerDirectoryLoader.ReadListingAsync(_fileSystems, _localization, load.Scheme, load.Path, ct),
                ct);
            if (ct.IsCancellationRequested)
                return;

            await _ui.InvokeAsync(() =>
            {
                if (ct.IsCancellationRequested)
                    return;

                RefreshSidebar(_state);
                ApplyState(readResult.Value switch
                {
                    PathPickerListingLoaded ok => _state.WithListingLoaded(load.Generation, ok.Listing),
                    PathPickerListingFailed fail => _state.WithListingFailed(load.Generation, fail.Kind, fail.Message),
                    _ => _state
                });
            });
        }
        catch (OperationCanceledException)
        {
            // Superseded by a newer navigation or dialog disposal.
        }
    }

    private void ProjectState(PathPickerState? previous, PathPickerState next)
    {
        var locationChanged = previous is null || previous.Scheme != next.Scheme || previous.CurrentPath != next.CurrentPath;
        var listingChanged = previous is null || !ReferenceEquals(previous.Listing, next.Listing);
        var entriesChanged = listingChanged ||
                             !string.Equals(previous!.FilterText, next.FilterText, StringComparison.Ordinal) ||
                             previous.ShowHiddenFiles != next.ShowHiddenFiles ||
                             previous.UseExtensionFilter != next.UseExtensionFilter ||
                             previous.SortColumn != next.SortColumn ||
                             previous.SortAscending != next.SortAscending;
        var selectionChanged = previous is null || previous.SelectedPath != next.SelectedPath;
        var detailsChanged = listingChanged || selectionChanged || previous!.IsDetailsOpen != next.IsDetailsOpen;

        _syncing = true;
        try
        {
            if (locationChanged && !IsEditingAddress)
                AddressInput = new ResourceUri(next.Scheme, next.CurrentPath).ToString();

            if (previous is null || !string.Equals(previous.FilterText, next.FilterText, StringComparison.Ordinal))
            {
                if (FilterText != next.FilterText)
                    FilterText = next.FilterText;
            }

            if (FileNameInput != next.FileName)
                FileNameInput = next.FileName;

            if (ShowHiddenFiles != next.ShowHiddenFiles)
                ShowHiddenFiles = next.ShowHiddenFiles;

            if (IsDetailsOpen != next.IsDetailsOpen)
                IsDetailsOpen = next.IsDetailsOpen;

            if (locationChanged)
                RefreshSidebar(next);

            if (locationChanged || listingChanged)
                RefreshBreadcrumbs(next);

            if (entriesChanged)
                RefreshEntries(next);
            else if (selectionChanged && SelectedEntry?.Path != next.SelectedPath)
                SelectedEntry = next.SelectedPath is { } sp ? Entries.FirstOrDefault(e => e.Path == sp) : null;

            if (detailsChanged)
                RefreshDetails(next);

            OnPropertyChanged(string.Empty);
            GoBackCommand.NotifyCanExecuteChanged();
            GoForwardCommand.NotifyCanExecuteChanged();
            GoUpCommand.NotifyCanExecuteChanged();
            OpenCommand.NotifyCanExecuteChanged();
            BeginNewFolderCommand.NotifyCanExecuteChanged();
            ConnectSchemeCommand.NotifyCanExecuteChanged();
        }
        finally
        {
            _syncing = false;
        }
    }

    private async Task ProbeRecentDirectoriesAsync()
    {
        if (_recentDirectories.IsDefaultOrEmpty)
            return;

        var existing = await Task.Run(async () =>
        {
            var builder = ImmutableArray.CreateBuilder<ResourceUri>(_recentDirectories.Length);
            foreach (var recent in _recentDirectories)
            {
                if (!recent.IsInitialized || !_allowedSchemes.Contains(recent.Scheme))
                    continue;

                if (_fileSystems.IsConnected(recent.Scheme) &&
                    _fileSystems.TryGet(recent.Scheme) is { } fs &&
                    await fs.DirectoryExistsAsync(recent.Path, _disposeCts.Token).ConfigureAwait(false))
                {
                    builder.Add(recent);
                }
            }

            return builder.MoveToImmutable();
        }, _disposeCts.Token).ConfigureAwait(false);

        _ui.Post(() =>
        {
            if (_disposeCts.IsCancellationRequested)
                return;

            _existingRecentDirectories = existing;
            RefreshSidebar(_state);
        });
    }

    private void RefreshSidebar(PathPickerState state)
    {
        var desiredSources = new List<PathPickerSchemeItem>(_allowedSchemes.Length);
        foreach (var scheme in _allowedSchemes)
        {
            var (label, icon) = ResolveSchemePresentation(scheme);

            desiredSources.Add(new PathPickerSchemeItem(
                scheme,
                label,
                $"{scheme.Value}:",
                icon,
                scheme == state.Scheme));
        }
        CollectionSync.Reconcile(Sources, desiredSources);

        var desiredMounts = new List<PathPickerWorkspaceMountItem>(_mounts.Count);
        foreach (var mount in _mounts)
        {
            if (mount.Status.Value is not MountReady ready || !_allowedSchemes.Contains(ready.Root.Scheme))
                continue;

            var resolved = ready.Root;
            var name = mount.Path.GetName();
            if (string.IsNullOrEmpty(name))
                name = resolved.Path.GetName();
            if (string.IsNullOrEmpty(name))
                name = resolved.ToString();

            desiredMounts.Add(new PathPickerWorkspaceMountItem(
                name,
                resolved.Scheme,
                resolved.Path,
                resolved.ToString(),
                resolved.Scheme == state.Scheme && resolved.Path == state.CurrentPath));
        }
        CollectionSync.Reconcile(WorkspaceMounts, desiredMounts);
        OnPropertyChanged(nameof(HasWorkspaceMounts));

        var desiredRecents = new List<PathPickerRecentDirectoryItem>(_existingRecentDirectories.Length);
        foreach (var recent in _existingRecentDirectories)
        {
            var name = recent.Path.GetName();
            if (string.IsNullOrEmpty(name))
                name = recent.Path.FullName;

            var comparison = _fileSystems.IsCaseSensitive(recent.Scheme)
                ? StringComparison.Ordinal
                : StringComparison.OrdinalIgnoreCase;
            var isSelected = recent.Scheme == state.Scheme &&
                             string.Equals(recent.Path.FullName, state.CurrentPath.FullName, comparison);

            desiredRecents.Add(new PathPickerRecentDirectoryItem(
                name,
                recent.Scheme,
                recent.Path,
                recent.ToString(),
                isSelected));
        }
        CollectionSync.Reconcile(RecentDirectories, desiredRecents);
        OnPropertyChanged(nameof(HasRecentDirectories));

        var favs = _fileSystems.GetFavorites(state.Scheme);
        var desiredFavorites = new List<PathPickerFavoriteItem>(favs.Count);
        foreach (var fav in favs)
        {
            var uri = new ResourceUri(state.Scheme, fav.Path);
            desiredFavorites.Add(new PathPickerFavoriteItem(
                fav.Path,
                fav.DisplayName,
                fav.Icon.Or(ResourceIcons.Folder),
                uri.ToString(),
                fav.Path == state.CurrentPath));
        }
        CollectionSync.Reconcile(Favorites, desiredFavorites);
    }

    private void RefreshBreadcrumbs(PathPickerState state)
    {
        var crumbs = state.Listing is PathPickerListing.Ready ready
            ? ready.Value.Breadcrumbs
            : PathPickerPathParser.BuildBreadcrumbs(state.CurrentPath);

        var desired = new List<PathPickerBreadcrumbItem>(crumbs.Length);
        for (var i = 0; i < crumbs.Length; i++)
        {
            var crumb = crumbs[i];
            desired.Add(new PathPickerBreadcrumbItem(
                crumb.Path,
                crumb.Name,
                IsRoot: i == 0,
                IsLast: i == crumbs.Length - 1));
        }

        CollectionSync.Reconcile(Breadcrumbs, desired);
    }

    private void RefreshEntries(PathPickerState state)
    {
        var visible = state.GetVisibleEntries();
        var desired = new List<PathPickerEntryItem>(visible.Length);
        PathPickerEntryItem? selectedVm = null;

        foreach (var item in visible)
        {
            var uri = new ResourceUri(state.Scheme, item.Entry.Path);
            var icon = _editorResolver.ResolveEntryIcon(item.Entry.IsDirectory, uri);
            var vm = new PathPickerEntryItem(
                item.Entry,
                icon,
                FormatTimestamp(item.Entry.ModifiedAt),
                FormatSize(item.Entry.Size),
                item.IsDimmed);
            desired.Add(vm);
            if (state.SelectedPath == item.Entry.Path)
                selectedVm = vm;
        }

        CollectionSync.Reconcile(Entries, desired);
        SelectedEntry = selectedVm is not null ? Entries.FirstOrDefault(e => e.Path == selectedVm.Path) : null;
        SummaryText = _localization.Format(L10n.PathPickerItemsCount, ("count", Entries.Count));

        var isReady = state.Listing.IsReady;
        HasEntries = Entries.Count > 0;
        var hasFilter = !string.IsNullOrWhiteSpace(state.FilterText);
        IsNoMatches = isReady && Entries.Count == 0 && hasFilter;
        IsEmptyDirectory = isReady && Entries.Count == 0 && !hasFilter;
    }

    private void RefreshDetails(PathPickerState state)
    {
        DetailsAttributes.Clear();
        if (state.SelectedEntry is not { } entry)
        {
            HasDetailsSelection = false;
            DetailsIcon = IconSource.None;
            DetailsName = string.Empty;
            DetailsKind = string.Empty;
            DetailsSize = "—";
            DetailsCreated = "—";
            DetailsModified = "—";
            DetailsAccessed = "—";
            DetailsScheme = string.Empty;
            DetailsUri = string.Empty;
            return;
        }

        var uri = new ResourceUri(state.Scheme, entry.Path);
        HasDetailsSelection = true;
        DetailsIcon = _editorResolver.ResolveEntryIcon(entry.IsDirectory, uri);
        DetailsName = entry.Name;
        DetailsKind = entry.IsDirectory
            ? _localization[L10n.PathPickerDetailsKindFolder]
            : FormatFileKind(entry.Name);
        DetailsSize = FormatSize(entry.Size);
        DetailsCreated = FormatTimestamp(entry.CreatedAt);
        DetailsModified = FormatTimestamp(entry.ModifiedAt);
        DetailsAccessed = FormatTimestamp(entry.AccessedAt);
        DetailsScheme = state.IsCurrentDirectoryReadOnly
            ? _localization.Format(L10n.PathPickerSchemeReadonly, ("scheme", state.Scheme.Value))
            : $"{state.Scheme.Value}:";
        DetailsUri = uri.ToString();

        if (entry.IsReadOnly)
            DetailsAttributes.Add(_localization[L10n.PathPickerAttrReadonly]);
        if (entry.IsHidden || entry.Attributes.HasFlag(FileAttributes.Hidden))
            DetailsAttributes.Add(_localization[L10n.PathPickerAttrHidden]);
        if (entry.Attributes.HasFlag(FileAttributes.System))
            DetailsAttributes.Add(_localization[L10n.PathPickerAttrSystem]);
        if (entry.Attributes.HasFlag(FileAttributes.Archive))
            DetailsAttributes.Add(_localization[L10n.PathPickerAttrArchive]);
        if (DetailsAttributes.Count == 0)
            DetailsAttributes.Add(entry.IsDirectory
                ? _localization[L10n.PathPickerAttrDirectory]
                : _localization[L10n.PathPickerAttrNormal]);
    }

    private void SetAddressValidation(string message)
    {
        AddressValidationMessage = message;
        AddressOutline = OutlineKind.Error;
    }

    private void ClearAddressValidation()
    {
        AddressValidationMessage = null;
        AddressOutline = OutlineKind.None;
    }

    private void SetNewFolderValidation(string message)
    {
        NewFolderValidationMessage = message;
        NewFolderOutline = OutlineKind.Error;
    }

    private void ClearNewFolderValidation()
    {
        NewFolderValidationMessage = null;
        NewFolderOutline = OutlineKind.None;
    }

    private string FormatFileKind(string fileName)
    {
        var ext = Path.GetExtension(fileName);
        if (string.IsNullOrEmpty(ext))
            return _localization[L10n.PathPickerDetailsKindFile];

        return $"{ext[1..].ToUpperInvariant()} {_localization[L10n.PathPickerDetailsKindFile]}";
    }

    private ResourceUri? ResolveMostRecentValidDirectory()
    {
        foreach (var recent in _recentDirectories)
        {
            if (!recent.IsInitialized || !_allowedSchemes.Contains(recent.Scheme))
                continue;

            if (!_fileSystems.IsConnected(recent.Scheme) || _fileSystems.TryGet(recent.Scheme) is null)
                continue;

            if (recent.Scheme == ResourceScheme.File)
            {
                try
                {
                    if (recent.TryToLocalPath(out var localDir) && Directory.Exists(localDir))
                        return recent;
                }
                catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException)
                {
                }
            }
            else
            {
                return recent;
            }
        }

        return null;
    }

    private ResourceScheme ResolveInitialScheme(
        ResourceScheme? saveScheme,
        ResourceScheme? explicitInitial,
        ResourceScheme? recentScheme,
        ResourceScheme? firstMountScheme)
    {
        if (saveScheme is { IsInitialized: true } s && _allowedSchemes.Contains(s))
            return s;

        if (explicitInitial is { IsInitialized: true } i && _allowedSchemes.Contains(i))
            return i;

        if (recentScheme is { IsInitialized: true } r && _allowedSchemes.Contains(r))
            return r;

        if (firstMountScheme is { IsInitialized: true } m && _allowedSchemes.Contains(m))
            return m;

        return _allowedSchemes.FirstOrDefault() is { IsInitialized: true } first ? first : ResourceScheme.File;
    }

    private UPath ResolveInitialDirectory(
        ResourceScheme scheme,
        ResourceUri? saveTarget,
        UPath? explicitInitialDir,
        ResourceUri? recentDirectory,
        ResourceUri? firstMountSource)
    {
        if (saveTarget is { } target)
            return target.Path.GetParentOrRoot();

        if (explicitInitialDir is { IsNull: false, IsAbsolute: true } explicitDir)
            return explicitDir;

        if (recentDirectory is { } recent && recent.Scheme == scheme)
            return recent.Path;

        if (firstMountSource is { } src && src.Scheme == scheme)
            return src.Path;

        if (_fileSystems.GetFavorites(scheme).FirstOrDefault() is { } firstFav)
            return firstFav.Path;

        return UPath.Root;
    }

    private static ImmutableArray<string> NormalizeExtensions(PathPickerRequest request)
    {
        var builder = ImmutableArray.CreateBuilder<string>();
        if (!request.AllowedExtensions.IsDefaultOrEmpty)
        {
            foreach (var raw in request.AllowedExtensions)
            {
                var trimmed = raw.Trim();
                if (string.IsNullOrEmpty(trimmed) || trimmed == "*")
                    continue;

                var normalized = trimmed.StartsWith('.') ? trimmed : "." + trimmed;
                if (!builder.Contains(normalized, StringComparer.OrdinalIgnoreCase))
                    builder.Add(normalized);
            }
        }
        else if (request.Mode.Value is PickFile { ExtensionFilter: { Length: > 0 } filter } && filter != "*")
        {
            builder.Add(filter.StartsWith('.') ? filter : "." + filter);
        }

        return builder.ToImmutable();
    }

    private (string Label, IconSource Icon) ResolveSchemePresentation(ResourceScheme scheme)
    {
        if (_contributions is not null &&
            _contributions.Current.FileSystemsByScheme.TryGetValue(scheme, out var item))
        {
            var displayName = _localization[item.Entry.DisplayName];
            var icon = item.Entry.Icon.Or(IntellijIcons.Nodes.Folder);
            return (string.IsNullOrWhiteSpace(displayName) ? GetSchemeLabel(scheme) : displayName, icon);
        }

        return (GetSchemeLabel(scheme), IntellijIcons.Nodes.Folder);
    }

    private static string GetSchemeLabel(ResourceScheme scheme) => PathPickerFormatting.GetSchemeLabel(scheme);
    private string FormatTimestamp(DateTime? dt) => PathPickerFormatting.FormatTimestamp(dt, _localization.Culture.CurrentValue);
    private static string FormatSize(long? bytes) => PathPickerFormatting.FormatSize(bytes);

    public void Dispose()
    {
        _connectionSubscription.Dispose();
        _filterSubscription.Dispose();
        _filterSubject.Dispose();
        _loadCts?.Cancel();
        _loadCts?.Dispose();
        _disposeCts.Cancel();
        _disposeCts.Dispose();
    }
}
