using System.Collections.Immutable;
using System.Collections.ObjectModel;
using Microsoft.Extensions.Logging;
using Noqaro.Workbench.Documents;
using Noqaro.Workbench.Extensibility;
using Noqaro.Workbench.Primitives;
using Noqaro.Workbench.Runtime;
using Noqaro.Workbench.Workspace;
using Noqaro.Extensibility;
using Noqaro.Workbench.Storage;
using Noqaro.Workbench.Shell;
using Noqaro.Workbench.Shell.Threading;
using R3;
using Zio;

namespace Noqaro.Workbench.Features.Workspace;

internal sealed class WorkspaceTreeStore : IDisposable
{
    private readonly WorkspaceService _workspace;
    private readonly WorkspaceFileService _fileService;
    private readonly EditorResolver _editorResolver;
    private readonly ILocalization _localization;
    private readonly IUiDispatcher _ui;
    private readonly ILogger _logger;
    private readonly Subject<Unit> _stateChanges = new();
    private readonly SerialQueue _stateQueue = new();
    private readonly CancellationTokenSource _disposeCts = new();
    private readonly IDisposable _watcherSubscription;
    private readonly IDisposable _workspaceSubscription;
    private readonly IDisposable _associationsSubscription;
    private readonly IDisposable _contributionsSubscription;
    private readonly IDisposable _localeSubscription;
    private readonly Dictionary<UPath, ExplorerNodeViewModel> _nodesByWorkspacePath = [];

    private WorkspaceId? _loadedWorkspaceId;
    private HashSet<string> _expandedPaths = new(StringComparer.OrdinalIgnoreCase);
    private CancellationTokenSource? _rebuildCts;
    private string _filterText = string.Empty;
    private int _disposed;

    public WorkspaceTreeStore(
        WorkspaceService workspace,
        WorkspaceFileService fileService,
        EditorResolver editorResolver,
        EditorAssociations associations,
        ContributionRegistry contributions,
        VfsResourceWatcher watcher,
        ILocalization localization,
        IUiDispatcher ui,
        ILogger logger)
    {
        _workspace = workspace;
        _fileService = fileService;
        _editorResolver = editorResolver;
        _localization = localization;
        _ui = ui;
        _logger = logger;

        _watcherSubscription = watcher.DirectoriesChanged.Subscribe(OnDirectoriesChanged);
        _workspaceSubscription = _workspace.HostState.Subscribe(state =>
        {
            _stateQueue.EnqueueAsync(
                _ => _ui.CheckAccess()
                    ? OnWorkspaceStateChangedAsync(state)
                    : _ui.InvokeAsync(() => OnWorkspaceStateChangedAsync(state)),
                _disposeCts.Token).ObserveBackground();
        });
        _associationsSubscription = associations.Subscribe(RefreshNodeIcons);
        _contributionsSubscription = contributions.Subscribe(_ => RefreshNodeIcons(), emitCurrent: false);
        _localeSubscription = _localization.Culture.Skip(1).Subscribe(_ =>
        {
            if (Volatile.Read(ref _disposed) != 0)
                return;

            _ui.Post(() =>
            {
                UpdateDegradedMountsMessage(_workspace.Current);
                foreach (var node in _nodesByWorkspacePath.Values)
                    node.NotifyLocaleChanged();
                _stateChanges.OnNext(Unit.Default);
            });
        });
    }

    public string FormatText(LocalizationKey key, params ReadOnlySpan<(string Name, FluentArg Value)> args) =>
        _localization.Format(key, args);

    public ObservableCollection<ExplorerNodeViewModel> Roots { get; } = [];
    public bool HasWorkspace { get; private set; }
    public bool HasDegradedMounts { get; private set; }
    public string DegradedMountsMessage { get; private set; } = string.Empty;
    internal CancellationToken DisposalToken =>
        Volatile.Read(ref _disposed) != 0 ? new CancellationToken(canceled: true) : _disposeCts.Token;

    public Observable<Unit> StateChanges => _stateChanges;

    public void ApplyFilter(string? filterText)
    {
        _filterText = filterText ?? string.Empty;
        foreach (var root in Roots)
            root.ApplyFilter(_filterText);
    }

    public bool TryGetNode(UPath path, out ExplorerNodeViewModel node) =>
        _nodesByWorkspacePath.TryGetValue(path, out node!);

    public ExplorerNodeViewModel? ResolveTargetWritableDirectory(ExplorerNodeViewModel? selected)
    {
        if (selected is not null)
        {
            if (selected.IsWritableDirectory)
                return selected;

            var parentPath = selected.WorkspacePath.GetParentOrRoot();
            if (_nodesByWorkspacePath.TryGetValue(parentPath, out var parent) && parent.IsWritableDirectory)
                return parent;
        }

        return Roots.FirstOrDefault(r => r.IsWritableDirectory);
    }

    public async Task RefreshAsync()
    {
        foreach (var root in Roots.ToArray())
        {
            if (root.IsDegraded)
                continue;

            if (root.IsExpanded || root.HasLoadedChildren)
                await LoadChildrenCoreAsync(root, recursiveRestore: true, _disposeCts.Token);
        }
    }

    public void CollapseAll()
    {
        var changed = false;
        foreach (var node in _nodesByWorkspacePath.Values)
        {
            if (node.IsDirectory && node.IsExpanded && !node.IsMountRoot)
            {
                node.SetExpandedSilently(false);
                _expandedPaths.Remove(node.WorkspacePath.FullName);
                changed = true;
            }
        }

        if (changed)
            PersistExpandedPaths();
    }

    public Task<ExplorerNodeViewModel?> LocateByResourceAsync(ResourceUri resource) =>
        Volatile.Read(ref _disposed) != 0 || !_workspace.TryResolveWorkspacePath(resource, out var targetPath)
            ? Task.FromResult<ExplorerNodeViewModel?>(null)
            : LocateByWorkspacePathAsync(targetPath);

    public async Task<ExplorerNodeViewModel?> LocateByWorkspacePathAsync(UPath targetPath)
    {
        if (Volatile.Read(ref _disposed) != 0)
            return null;

        var ancestors = new Stack<UPath>();
        var cursor = targetPath.GetParentOrRoot();
        while (cursor != UPath.Root)
        {
            ancestors.Push(cursor);
            cursor = cursor.GetParentOrRoot();
        }

        while (ancestors.Count > 0)
        {
            var dirPath = ancestors.Pop();
            if (!_nodesByWorkspacePath.TryGetValue(dirPath, out var dirNode) || !dirNode.IsDirectory || dirNode.IsDegraded)
                continue;

            MarkExpanded(dirNode);
            if (!dirNode.HasLoadedChildren && !dirNode.IsLoading)
                await LoadChildrenCoreAsync(dirNode, recursiveRestore: false, _disposeCts.Token);
        }

        if (!_nodesByWorkspacePath.TryGetValue(targetPath, out var located))
            return null;

        if (located.IsDirectory && !located.IsDegraded)
        {
            MarkExpanded(located);
            if (!located.HasLoadedChildren && !located.IsLoading)
                await LoadChildrenCoreAsync(located, recursiveRestore: false, _disposeCts.Token);
        }

        return located;
    }

    internal void MarkExpanded(ExplorerNodeViewModel folder)
    {
        if (!folder.IsExpanded)
        {
            folder.SetExpandedSilently(true);
            _expandedPaths.Add(folder.WorkspacePath.FullName);
            PersistExpandedPaths();
        }
    }

    internal Task ReloadFolderAsync(ExplorerNodeViewModel folder, bool recursiveRestore = false) =>
        LoadChildrenCoreAsync(folder, recursiveRestore, _disposeCts.Token);

    public async Task OnNodeExpandedAsync(ExplorerNodeViewModel node)
    {
        if (_loadedWorkspaceId is not null)
        {
            _expandedPaths.Add(node.WorkspacePath.FullName);
            PersistExpandedPaths();
        }

        if (!node.HasLoadedChildren && !node.IsLoading)
            await LoadChildrenCoreAsync(node, recursiveRestore: true, _disposeCts.Token);
    }

    public void OnNodeCollapsed(ExplorerNodeViewModel node)
    {
        _expandedPaths.Remove(node.WorkspacePath.FullName);
        PersistExpandedPaths();
    }

    public IconSource ResolveNodeIcon(bool isDirectory, ResourceUri? resource) =>
        _editorResolver.ResolveEntryIcon(isDirectory, resource);

    private void RefreshNodeIcons()
    {
        if (Volatile.Read(ref _disposed) != 0)
            return;

        _ui.Post(() =>
        {
            foreach (var node in _nodesByWorkspacePath.Values)
                node.NotifyIconChanged();
        });
    }

    private async Task OnWorkspaceStateChangedAsync(HostWorkspaceState state)
    {
        if (Volatile.Read(ref _disposed) != 0)
            return;

        HasWorkspace = !state.IsEmpty;

        UpdateDegradedMountsMessage(state);

        if (_loadedWorkspaceId != state.Id)
        {
            _loadedWorkspaceId = state.Id;
            _expandedPaths = state.Id is not null
                ? new HashSet<string>(await _workspace.LoadExpandedPathsAsync(), StringComparer.OrdinalIgnoreCase)
                : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }

        await RebuildTreeAsync(state);
        _stateChanges.OnNext(Unit.Default);
    }

    private void UpdateDegradedMountsMessage(HostWorkspaceState state)
    {
        var degraded = state.Mounts.Where(m => !m.IsReady && !m.IsConnecting).ToList();
        HasDegradedMounts = degraded.Count > 0;
        DegradedMountsMessage = degraded.Count switch
        {
            0 => string.Empty,
            1 => $"{degraded[0].Label}: {ExplorerNodeViewModel.FormatMountTooltip(degraded[0], isMountRoot: true, degraded[0].MountPath, this)}",
            _ => _localization.Format(L10n.ExplorerDegradedSummary, ("count", degraded.Count))
        };
    }

    private async Task RebuildTreeAsync(HostWorkspaceState state)
    {
        _rebuildCts?.Cancel();
        _rebuildCts?.Dispose();
        _rebuildCts = CancellationTokenSource.CreateLinkedTokenSource(_disposeCts.Token);
        var ct = _rebuildCts.Token;

        Roots.Clear();
        _nodesByWorkspacePath.Clear();

        if (state.IsEmpty)
            return;

        foreach (var mount in state.Mounts)
        {
            if (ct.IsCancellationRequested)
                return;

            var rootNode = new ExplorerNodeViewModel(
                this,
                mount,
                mount.MountPath,
                mount.ResolvedSource,
                mount.MountPath.GetName(),
                ExplorerNodeKind.MountRoot);

            _nodesByWorkspacePath[rootNode.WorkspacePath] = rootNode;
            Roots.Add(rootNode);

            var shouldExpand = mount.IsReady &&
                (state.Mounts.Length == 1 || _expandedPaths.Contains(rootNode.WorkspacePath.FullName));
            if (shouldExpand)
            {
                rootNode.SetExpandedSilently(true);
                await LoadChildrenCoreAsync(rootNode, recursiveRestore: true, ct);
            }
        }
    }

    private async Task LoadChildrenCoreAsync(
        ExplorerNodeViewModel parent,
        bool recursiveRestore,
        CancellationToken ct)
    {
        if (ct.IsCancellationRequested || !parent.IsDirectory || parent.IsDegraded)
            return;

        parent.IsLoading = true;
        try
        {
            var result = await _fileService.EnumerateChildrenAsync(parent.WorkspacePath, ct);

            if (ct.IsCancellationRequested || !_nodesByWorkspacePath.ContainsKey(parent.WorkspacePath))
                return;

            if (result.Value is not DirectoryListed listed)
            {
                var (label, detail, icon) = result.Value switch
                {
                    DirectoryAccessDenied denied => (
                        _localization[L10n.ExplorerErrorAccessDenied],
                        denied.Reason,
                        (IconSource)IntellijIcons.General.Locked),
                    DirectoryNotFound missing => (
                        _localization[L10n.ExplorerErrorNotFound],
                        missing.Reason,
                        (IconSource)IntellijIcons.General.WarningDialog),
                    DirectoryReadFailed failed => (
                        _localization[L10n.ExplorerErrorReadFailed],
                        failed.Reason,
                        (IconSource)IntellijIcons.General.WarningDialog),
                    _ => (_localization[L10n.ExplorerErrorReadFailed], string.Empty, (IconSource)IntellijIcons.General.WarningDialog)
                };

                await _ui.InvokeAsync(() =>
                {
                    foreach (var old in parent.AllChildren)
                    {
                        if (!old.IsPlaceholder)
                            _nodesByWorkspacePath.Remove(old.WorkspacePath);
                    }

                    var placeholder = ExplorerNodeViewModel.CreateStatusPlaceholder(
                        this,
                        parent.Mount,
                        parent.WorkspacePath,
                        label,
                        detail,
                        icon);
                    parent.SetAllChildren([placeholder], _filterText);
                    parent.IsLoading = false;
                });
                return;
            }

            var entries = listed.Items;
            await _ui.InvokeAsync(() =>
            {
                var existingByPath = parent.AllChildren
                    .Where(static n => !n.IsPlaceholder)
                    .ToDictionary(n => n.WorkspacePath);
                var nextChildren = new List<ExplorerNodeViewModel>(entries.Length);

                foreach (var old in parent.AllChildren)
                {
                    if (!old.IsPlaceholder)
                        _nodesByWorkspacePath.Remove(old.WorkspacePath);
                }

                foreach (var entry in entries)
                {
                    var kind = entry.IsDirectory ? ExplorerNodeKind.Directory : ExplorerNodeKind.File;
                    ExplorerNodeViewModel child;
                    if (existingByPath.TryGetValue(entry.WorkspacePath, out var existing) &&
                        existing.Kind == kind)
                    {
                        existing.UpdateMount(parent.Mount, entry.IsReadOnly);
                        child = existing;
                    }
                    else
                    {
                        child = new ExplorerNodeViewModel(
                            this,
                            parent.Mount,
                            entry.WorkspacePath,
                            entry.SourceUri,
                            entry.Name,
                            kind,
                            entry.IsReadOnly);
                    }

                    _nodesByWorkspacePath[child.WorkspacePath] = child;
                    nextChildren.Add(child);
                }

                parent.SetAllChildren(nextChildren, _filterText);
                parent.IsLoading = false;
            });

            if (recursiveRestore)
            {
                foreach (var child in parent.AllChildren)
                {
                    if (child.IsDirectory && _expandedPaths.Contains(child.WorkspacePath.FullName))
                    {
                        child.SetExpandedSilently(true);
                        await LoadChildrenCoreAsync(child, recursiveRestore: true, ct);
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            await _ui.InvokeAsync(() => parent.IsLoading = false);
        }
    }

    private void OnDirectoriesChanged(ImmutableArray<ResourceUri> directories)
    {
        if (directories.Length == 0 || Volatile.Read(ref _disposed) != 0)
            return;

        _ui.InvokeAsync(() =>
        {
            if (Volatile.Read(ref _disposed) != 0 || Roots.Count == 0)
                return;

            foreach (var dirSource in directories)
            {
                if (!_workspace.TryResolveWorkspacePath(dirSource, out var wsPath))
                    continue;

                if (_nodesByWorkspacePath.TryGetValue(wsPath, out var node) &&
                    node.IsDirectory &&
                    node.HasLoadedChildren &&
                    !node.IsDegraded)
                {
                    LoadChildrenCoreAsync(node, recursiveRestore: true, _disposeCts.Token).ObserveBackground();
                }
            }
        }).ObserveBackground();
    }

    private void PersistExpandedPaths()
    {
        if (_loadedWorkspaceId is not null)
            _workspace.SaveExpandedPathsAsync([.. _expandedPaths]).ObserveBackground();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        _watcherSubscription.Dispose();
        _localeSubscription.Dispose();
        _workspaceSubscription.Dispose();
        _associationsSubscription.Dispose();
        _contributionsSubscription.Dispose();
        _stateChanges.OnCompleted();
        _stateChanges.Dispose();
        _rebuildCts?.Cancel();
        _rebuildCts?.Dispose();
        _disposeCts.Cancel();
        _stateQueue.Dispose();
        _disposeCts.Dispose();
    }
}
