using System.Collections.ObjectModel;
using Avalonia;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.Logging;
using Noqaro.Extensibility;
using Noqaro.Workbench.Extensibility;
using Noqaro.Workbench.Runtime;
using Noqaro.Workbench.Settings;
using Noqaro.Workbench.Shell;
using Noqaro.Workbench.Shell.Threading;
using R3;

namespace Noqaro.Workbench.Features.Settings;

internal sealed record SettingsMessageBody(string Message);

internal sealed class WorkbenchSettingsPageContext(
    SettingsPageId id,
    CancellationToken closed) : ISettingsPageContext
{
    public SettingsPageId Id { get; } = id;
    public CancellationToken Closed { get; } = closed;
}

internal sealed class SettingsNavNode
{
    public required string Key { get; init; }
    public required string Title { get; init; }
    public string GroupTitle { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;
    public bool IsGroupHeader { get; init; }
    public bool IsFullHeight { get; init; }
    public SettingsPageEntry? Page { get; init; }
    public List<SettingsNavNode> Children { get; } = [];

    public bool Matches(string query) =>
        Title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
        Description.Contains(query, StringComparison.OrdinalIgnoreCase);
}

internal sealed partial class SettingsViewModel : ViewModelBase, IDisposable
{
    private static readonly ExtensionId WorkbenchOwner = HostContract.WorkbenchOwner;
    private static readonly ExtensionId ApplicationOwner = HostContract.ApplicationOwner;

    private readonly SettingsCatalog _catalog;
    private readonly ExtensionStateStore _manifests;
    private readonly ContributionRegistry _contributions;
    private readonly ILocalization _localization;
    private readonly IUiDispatcher _ui;
    private readonly ProductIdentity _product;
    private readonly ILogger? _logger;
    private readonly List<SettingsNavNode> _allRootNodes = [];
    private ViewLifecycleSlot? _activePageSlot;
    private SettingsNavNode? _activeLeafNode;
    private bool _suppressSelectionGuard;
    private bool _disposed;
    private DisposableBag _subscriptions;
    private string? _selectedKey;

    internal SettingsViewModel(
        SettingsCatalog catalog,
        ExtensionStateStore manifests,
        ContributionRegistry contributions,
        ILocalization localization,
        IUiDispatcher ui,
        ProductIdentity product,
        ILogger? logger = null)
        : base(localization, ui)
    {
        _catalog = catalog;
        _manifests = manifests;
        _contributions = contributions;
        _localization = localization;
        _ui = ui;
        _product = product;
        _logger = logger;

        SearchPlaceholder = _localization[L10n.SettingsSearchPlaceholder];
        RebuildNavigation();

        _subscriptions.Add(_contributions.Subscribe(
            _ => _ui.Post(RebuildNavigation),
            emitCurrent: false));
    }

    public ObservableCollection<SettingsNavNode> FilteredRootNodes { get; } = [];

    [ObservableProperty]
    public partial string SearchQuery { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string SearchPlaceholder { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial SettingsNavNode? SelectedNode { get; set; }

    [ObservableProperty]
    public partial string SelectedGroupTitle { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string SelectedPageTitle { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string SelectedPageDescription { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial bool HasDescription { get; private set; }

    [ObservableProperty]
    public partial bool IsFullHeightPage { get; private set; }

    [ObservableProperty]
    public partial object? ActivePageBody { get; private set; }

    public bool IsScrollablePage => !IsFullHeightPage;
    public object? FullHeightPageBody => IsFullHeightPage ? ActivePageBody : null;
    public object? ScrollablePageBody => IsFullHeightPage ? null : ActivePageBody;

    partial void OnSearchQueryChanged(string value) => ApplyFilter();

    partial void OnIsFullHeightPageChanged(bool value)
    {
        OnPropertyChanged(nameof(IsScrollablePage));
        OnPropertyChanged(nameof(FullHeightPageBody));
        OnPropertyChanged(nameof(ScrollablePageBody));
    }

    partial void OnActivePageBodyChanged(object? value)
    {
        OnPropertyChanged(nameof(FullHeightPageBody));
        OnPropertyChanged(nameof(ScrollablePageBody));
    }

    partial void OnSelectedNodeChanged(SettingsNavNode? value)
    {
        if (value is null || _suppressSelectionGuard)
            return;

        if (value.IsGroupHeader)
        {
            var firstChild = value.Children.FirstOrDefault();
            if (firstChild is not null)
                SelectedNode = firstChild;
            return;
        }

        if (ReferenceEquals(value, _activeLeafNode) && ActivePageBody is not null)
            return;

        if (_activePageSlot is { } currentSlot)
        {
            var canCloseTask = currentSlot.CanCloseAsync();
            if (canCloseTask.IsCompletedSuccessfully)
            {
                if (!canCloseTask.Result)
                {
                    RevertSelectionToActiveLeaf();
                    return;
                }
            }
            else
            {
                RevertSelectionToActiveLeaf();
                AwaitGuardAndSwitchAsync(currentSlot, canCloseTask, value).ObserveBackground();
                return;
            }
        }

        ActivateLeafNode(value);
    }

    internal Task<bool> CanCloseAsync() =>
        _activePageSlot is { } slot ? slot.CanCloseAsync() : Task.FromResult(true);

    private void RevertSelectionToActiveLeaf()
    {
        var previous = _activeLeafNode;
        _ui.Post(() =>
        {
            _suppressSelectionGuard = true;
            try
            {
                SelectedNode = previous;
            }
            finally
            {
                _suppressSelectionGuard = false;
            }
        });
    }

    private async Task AwaitGuardAndSwitchAsync(
        ViewLifecycleSlot guardedSlot,
        Task<bool> guardTask,
        SettingsNavNode targetNode)
    {
        bool allowed;
        try
        {
            allowed = await guardTask.ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            allowed = false;
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Settings navigation close guard faulted.");
            allowed = false;
        }

        if (!allowed || _disposed || !ReferenceEquals(_activePageSlot, guardedSlot))
            return;

        _suppressSelectionGuard = true;
        try
        {
            SelectedNode = targetNode;
        }
        finally
        {
            _suppressSelectionGuard = false;
        }

        ActivateLeafNode(targetNode);
    }

    private void ActivateLeafNode(SettingsNavNode value)
    {
        // Detach the previous page before disposing or switching layout containers,
        // preventing both ContentControls from transiently parenting the same Control.
        ActivePageBody = null;
        DisposeActivePage();

        _activeLeafNode = value;
        _selectedKey = value.Key;
        SelectedGroupTitle = value.GroupTitle;
        SelectedPageTitle = value.Title;
        SelectedPageDescription = value.Description;
        HasDescription = !string.IsNullOrWhiteSpace(value.Description);
        IsFullHeightPage = value.IsFullHeight;

        ActivePageBody = value.Page is { } page ? ActivateSettingsPageBody(page) : null;
    }

    protected override void OnLocaleChanged()
    {
        SearchPlaceholder = _localization[L10n.SettingsSearchPlaceholder];
        RebuildNavigation();
    }

    internal void SelectTarget(string? targetKey)
    {
        if (string.IsNullOrWhiteSpace(targetKey))
            return;

        _selectedKey = targetKey;
        var sectionKey = targetKey.StartsWith("section:", StringComparison.Ordinal)
            ? targetKey
            : $"section:{targetKey}";

        foreach (var group in FilteredRootNodes)
        {
            foreach (var child in group.Children)
            {
                if (string.Equals(child.Key, targetKey, StringComparison.Ordinal) ||
                    string.Equals(child.Key, sectionKey, StringComparison.Ordinal))
                {
                    _selectedKey = child.Key;
                    SelectedNode = child;
                    return;
                }
            }
        }
    }

    private void RebuildNavigation()
    {
        if (_disposed)
            return;

        ActivePageBody = null;
        DisposeActivePage();
        _activeLeafNode = null;
        _allRootNodes.Clear();

        var builtInPages = _catalog.Pages
            .Where(static s => IsBuiltInOwner(s.Id.Owner))
            .OrderBy(static s => s.Order)
            .ThenBy(static s => s.Title, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (builtInPages.Length > 0)
        {
            var rootNode = new SettingsNavNode
            {
                Key = $"group:{_product.Slug}",
                Title = _product.DisplayName,
                IsGroupHeader = true,
            };
            foreach (var page in builtInPages)
                rootNode.Children.Add(CreatePageNode(_product.DisplayName, page));
            _allRootNodes.Add(rootNode);
        }

        foreach (var (owner, displayName, pages) in BuildExtensionGroups())
        {
            var extNode = new SettingsNavNode
            {
                Key = $"group:{owner.Value}",
                Title = displayName,
                IsGroupHeader = true,
            };

            foreach (var page in pages)
                extNode.Children.Add(CreatePageNode(displayName, page));

            if (extNode.Children.Count > 0)
                _allRootNodes.Add(extNode);
        }

        ApplyFilter();
    }

    private void ApplyFilter()
    {
        var query = SearchQuery.Trim();
        SettingsNavNode? firstLeaf = null;
        SettingsNavNode? restoredLeaf = null;

        FilteredRootNodes.Clear();
        foreach (var group in _allRootNodes)
        {
            var matchingChildren = string.IsNullOrEmpty(query)
                ? group.Children
                : group.Children.Where(c => c.Matches(query)
                                            || group.Title.Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();

            if (matchingChildren.Count == 0)
                continue;

            var filteredGroup = new SettingsNavNode
            {
                Key = group.Key,
                Title = group.Title,
                IsGroupHeader = true,
            };

            foreach (var child in matchingChildren)
            {
                firstLeaf ??= child;
                if (string.Equals(child.Key, _selectedKey, StringComparison.Ordinal))
                    restoredLeaf = child;
                filteredGroup.Children.Add(child);
            }

            FilteredRootNodes.Add(filteredGroup);
        }

        var target = restoredLeaf ?? firstLeaf;
        if (target is not null)
        {
            if (ReferenceEquals(SelectedNode, target))
                ActivateLeafNode(target);
            else
                SelectedNode = target;
        }
    }

    private List<(ExtensionId Owner, string DisplayName, SettingsPageEntry[] Pages)> BuildExtensionGroups() =>
        _catalog.Pages
            .Where(static s => !IsBuiltInOwner(s.Id.Owner))
            .GroupBy(static s => s.Id.Owner)
            .Select(g => (
                Owner: g.Key,
                DisplayName: ResolveExtensionDisplayName(g.Key),
                Pages: g.OrderBy(static s => s.Order).ThenBy(static s => s.Title, StringComparer.OrdinalIgnoreCase).ToArray()))
            .OrderBy(static entry => entry.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(static entry => entry.Owner.Value, StringComparer.Ordinal)
            .ToList();

    private string ResolveExtensionDisplayName(ExtensionId owner) =>
        _manifests.TryGetRecord(owner)?.Manifest.DisplayName is { Length: > 0 } displayName && !string.IsNullOrWhiteSpace(displayName)
            ? _localization[displayName]
            : owner.Value;

    private static bool IsBuiltInOwner(ExtensionId owner) =>
        owner == WorkbenchOwner || owner == ApplicationOwner;

    private SettingsNavNode CreatePageNode(string groupTitle, SettingsPageEntry page) =>
        new()
        {
            Key = $"section:{page.Id.Value}",
            Title = _localization[page.Title],
            GroupTitle = groupTitle,
            Description = _localization[page.Description],
            IsFullHeight = page.Layout == SettingsPageLayout.Fill,
            Page = page,
        };

    private object ActivateSettingsPageBody(SettingsPageEntry page)
    {
        if (!_contributions.Current.TryGetSettingsPage(page.Id, out var contributionItem))
            return new SettingsMessageBody(_localization[L10n.SettingsPageUnavailable]);

        var pageCts = new CancellationTokenSource();
        try
        {
            var context = new WorkbenchSettingsPageContext(page.Id, pageCts.Token);
            var activation = _contributions.Activate(contributionItem.ViewFactory, context);
            var spinnerMargin = page.Layout == SettingsPageLayout.Fill ? default : new Thickness(0, 48);
            ViewLifecycleSlot? createdSlot = null;
            createdSlot = new ViewLifecycleSlot(
                activation,
                ownedCts: pageCts,
                closedToken: pageCts.Token,
                ui: _ui,
                onViewChanged: nextView =>
                {
                    if (ReferenceEquals(_activePageSlot, createdSlot))
                        ActivePageBody = nextView;
                },
                slotId: page.Id.Value,
                logger: _logger,
                spinnerMargin: spinnerMargin);
            _activePageSlot = createdSlot;
            return createdSlot.CurrentView;
        }
        catch (Exception ex)
        {
            pageCts.Cancel();
            pageCts.Dispose();
            return new SettingsMessageBody(_localization.Format(L10n.SettingsPageLoadFailed, ("message", ex.Message)));
        }
    }

    private void DisposeActivePage()
    {
        if (_activePageSlot is { } slot)
        {
            _activePageSlot = null;
            var task = slot.DisposeAsync();
            if (!task.IsCompleted)
                task.AsTask().ObserveBackground();
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _subscriptions.Dispose();
        DisposeActivePage();
    }
}
