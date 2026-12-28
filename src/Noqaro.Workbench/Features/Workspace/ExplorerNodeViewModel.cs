using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Noqaro.Workbench.Primitives;
using Noqaro.Workbench.Runtime;
using Noqaro.Extensibility;
using Noqaro.Workbench.Shell.Collections;
using Zio;

namespace Noqaro.Workbench.Features.Workspace;

internal enum ExplorerNodeKind
{
    MountRoot,
    Directory,
    File,
    StatusPlaceholder
}

internal sealed partial class ExplorerNodeViewModel : ViewModelBase
{
    private readonly WorkspaceTreeStore _callbacks;
    private readonly List<ExplorerNodeViewModel> _allChildren = [];
    private readonly IconSource? _overrideIcon;
    private readonly string? _statusDetail;
    private bool _entryReadOnly;
    private bool _syncingExpanded;
    private bool _hasLoadedChildren;

    internal ExplorerNodeViewModel(
        WorkspaceTreeStore callbacks,
        HostWorkspaceMount mount,
        UPath workspacePath,
        ResourceUri? sourceUri,
        string name,
        ExplorerNodeKind kind,
        bool entryReadOnly = false,
        IconSource? overrideIcon = null,
        string? statusDetail = null)
    {
        _callbacks = callbacks;
        Mount = mount;
        WorkspacePath = workspacePath;
        SourceUri = sourceUri;
        Name = name;
        Kind = kind;
        _entryReadOnly = entryReadOnly;
        _overrideIcon = overrideIcon;
        _statusDetail = statusDetail;
    }

    internal static ExplorerNodeViewModel CreateStatusPlaceholder(
        WorkspaceTreeStore callbacks,
        HostWorkspaceMount mount,
        UPath parentPath,
        string label,
        string detail,
        IconSource icon) =>
        new(
            callbacks,
            mount,
            parentPath / ".status",
            sourceUri: null,
            label,
            ExplorerNodeKind.StatusPlaceholder,
            entryReadOnly: true,
            overrideIcon: icon,
            statusDetail: detail);

    public ExplorerNodeKind Kind { get; }
    public HostWorkspaceMount Mount { get; private set; }
    public UPath WorkspacePath { get; }
    public ResourceUri? SourceUri { get; private set; }

    [ObservableProperty]
    public partial string Name { get; private set; }

    public bool IsMountRoot => Kind == ExplorerNodeKind.MountRoot;
    public bool IsDirectory => Kind is ExplorerNodeKind.MountRoot or ExplorerNodeKind.Directory;
    public bool IsPlaceholder => Kind == ExplorerNodeKind.StatusPlaceholder;
    public bool IsDegraded => IsMountRoot && !Mount.IsReady;
    public bool IsReadOnly => Mount.IsReadOnly || _entryReadOnly;
    public bool IsWritableDirectory => IsDirectory && !IsDegraded && !IsReadOnly;
    public bool CanMutateNode => Kind is ExplorerNodeKind.Directory or ExplorerNodeKind.File && !IsReadOnly;
    public bool CanOpenFile => Kind == ExplorerNodeKind.File;
    public bool HasChildren => IsDirectory && !IsDegraded;
    public bool ShowModeTag => IsMountRoot && Mount.IsReady && Mount.IsReadOnly;
    public bool ShowDegradedTag => IsMountRoot && !Mount.IsReady && !Mount.IsConnecting;
    public bool CanConnectMount => IsMountRoot && Mount.Resolution.Value is HostMountConnectionRequired { State.Value: FileSystemDisconnected };
    public bool CanRetryMount => IsDegraded && !Mount.IsConnecting && !CanConnectMount;
    public bool IsBusy => IsLoading || (IsMountRoot && Mount.IsConnecting);
    public bool ShowReadOnlyIcon => !IsMountRoot && !IsPlaceholder && IsReadOnly;
    public double RowOpacity => IsPlaceholder ? 0.58 : 1.0;

    public IconSource Icon => _overrideIcon ?? _callbacks.ResolveNodeIcon(IsDirectory, SourceUri);

    internal void NotifyIconChanged()
    {
        if (Kind == ExplorerNodeKind.File)
            OnPropertyChanged(nameof(Icon));
    }

    internal void NotifyLocaleChanged()
    {
        OnPropertyChanged(nameof(DegradedLabel));
        OnPropertyChanged(nameof(ToolTipText));
    }

    public string DegradedLabel => Mount.Resolution.Value switch
    {
        HostMountConnectionRequired { State.Value: FileSystemDisconnected { RequiresInteraction: true } } =>
            _callbacks.FormatText(L10n.Keys.FsInteractionRequiredBadge),
        HostMountConnectionRequired =>
            _callbacks.FormatText(L10n.Keys.FsDisconnectedTitle),
        HostMountUnresolvedVariables missingVars => string.Join(", ", missingVars.VariableNames.Select(static v => $"${{{v}}}")),
        HostMountMissingFileSystem missing => missing.ProviderExtensionId is { } extId && missing.IsExtensionInstalledDisabled
            ? _callbacks.FormatText(L10n.Keys.ExplorerDegradedDisabled, ("id", extId.Value))
            : _callbacks.FormatText(L10n.Keys.ExplorerDegradedMissingScheme, ("scheme", missing.Scheme.Value)),
        HostMountAmbiguousFileSystem => _callbacks.FormatText(L10n.Keys.FsAmbiguousBadge),
        HostMountTargetUnavailable => _callbacks.FormatText(L10n.Keys.ExplorerDegradedUnavailable),
        HostMountConflict => _callbacks.FormatText(L10n.Keys.ExplorerDegradedConflict),
        _ => string.Empty
    };

    public string ToolTipText => IsPlaceholder
        ? _statusDetail ?? Name
        : FormatMountTooltip(Mount, IsMountRoot, WorkspacePath, _callbacks);

    internal static string FormatMountTooltip(
        HostWorkspaceMount mount,
        bool isMountRoot,
        UPath workspacePath,
        WorkspaceTreeStore callbacks) =>
        mount.Resolution.Value switch
        {
            HostMountReady ready => isMountRoot ? $"{mount.Source} → {ready.ResolvedSource} ({mount.Mode})" : workspacePath.FullName,
            HostMountConnectionRequired conn => conn.State.Value switch
            {
                FileSystemConnecting => callbacks.FormatText(L10n.Keys.FsConnecting),
                FileSystemDisconnected { Reason: { Length: > 0 } reason } => reason,
                FileSystemDisconnected { RequiresInteraction: true } => callbacks.FormatText(L10n.Keys.FsInteractionRequiredDescription, ("scheme", conn.Target.Scheme.Value)),
                _ => callbacks.FormatText(L10n.Keys.FsDisconnectedDescription, ("scheme", conn.Target.Scheme.Value))
            },
            HostMountUnresolvedVariables missingVars => callbacks.FormatText(
                L10n.Keys.ExplorerTooltipUnresolvedVariable,
                ("name", string.Join(", ", missingVars.VariableNames))),
            HostMountMissingFileSystem missing => missing.ProviderExtensionId is { } extId && missing.IsExtensionInstalledDisabled
                ? callbacks.FormatText(L10n.Keys.ExplorerTooltipEnableExtension, ("id", extId.Value), ("scheme", missing.Scheme.Value), ("source", mount.Source.ToString()))
                : callbacks.FormatText(L10n.Keys.ExplorerTooltipInstallExtension, ("scheme", missing.Scheme.Value), ("source", mount.Source.ToString())),
            HostMountAmbiguousFileSystem amb => callbacks.FormatText(L10n.Keys.FsAmbiguousDescription, ("scheme", amb.Target.Scheme.Value)),
            HostMountTargetUnavailable unavailable => unavailable.Reason,
            HostMountConflict conflict => conflict.Reason,
            _ => workspacePath.GetName()
        };

    [ObservableProperty]
    public partial bool IsExpanded { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBusy))]
    public partial bool IsLoading { get; internal set; }

    public ObservableCollection<ExplorerNodeViewModel> Children { get; } = [];

    internal IReadOnlyList<ExplorerNodeViewModel> AllChildren => _allChildren;
    internal bool HasLoadedChildren => _hasLoadedChildren;

    internal void UpdateMount(HostWorkspaceMount mount, bool? entryReadOnly = null)
    {
        Mount = mount;
        if (entryReadOnly is { } ro)
            _entryReadOnly = ro;
        if (IsMountRoot)
            SourceUri = mount.ResolvedSource;

        OnPropertyChanged(nameof(IsDegraded));
        OnPropertyChanged(nameof(IsReadOnly));
        OnPropertyChanged(nameof(IsWritableDirectory));
        OnPropertyChanged(nameof(CanMutateNode));
        OnPropertyChanged(nameof(CanOpenFile));
        OnPropertyChanged(nameof(HasChildren));
        OnPropertyChanged(nameof(ShowModeTag));
        OnPropertyChanged(nameof(ShowDegradedTag));
        OnPropertyChanged(nameof(CanConnectMount));
        OnPropertyChanged(nameof(CanRetryMount));
        OnPropertyChanged(nameof(IsBusy));
        OnPropertyChanged(nameof(ShowReadOnlyIcon));
        OnPropertyChanged(nameof(DegradedLabel));
        OnPropertyChanged(nameof(ToolTipText));
    }

    partial void OnIsExpandedChanged(bool value)
    {
        if (_syncingExpanded || !IsDirectory || IsDegraded)
            return;

        if (value)
            _callbacks.OnNodeExpandedAsync(this).ObserveBackground();
        else
            _callbacks.OnNodeCollapsed(this);
    }

    internal void SetExpandedSilently(bool value)
    {
        _syncingExpanded = true;
        try
        {
            IsExpanded = value;
        }
        finally
        {
            _syncingExpanded = false;
        }
    }

    internal void SetAllChildren(IReadOnlyList<ExplorerNodeViewModel> children, string? filterText)
    {
        _hasLoadedChildren = true;
        _allChildren.Clear();
        _allChildren.AddRange(children);
        ApplyFilter(filterText);
    }

    internal bool ApplyFilter(string? filterText)
    {
        if (string.IsNullOrWhiteSpace(filterText))
        {
            CollectionSync.Reconcile(Children, _allChildren);
            return true;
        }

        if (IsPlaceholder)
            return false;

        var selfMatches = Name.Contains(filterText, StringComparison.OrdinalIgnoreCase);
        var visible = new List<ExplorerNodeViewModel>(_allChildren.Count);
        foreach (var child in _allChildren)
        {
            if (child.ApplyFilter(filterText))
                visible.Add(child);
        }

        CollectionSync.Reconcile(Children, visible);
        if (visible.Count > 0 && IsDirectory && !IsExpanded)
            SetExpandedSilently(true);

        return selfMatches || visible.Count > 0;
    }

    internal void ResetLoaded() => _hasLoadedChildren = false;
}
