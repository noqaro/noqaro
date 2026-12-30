using System.Collections.Immutable;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Noqaro.Controls.Markdown;
using Noqaro.Controls.Markdown.Markdig;
using Noqaro.Extensibility;
using Noqaro.Jewel.Icons;
using Noqaro.Workbench.Runtime;
using Noqaro.Workbench.Shell.Threading;
using Noqaro.Workbench.Shell.Windowing;
using R3;

namespace Noqaro.Workbench.Features.Knowledge;

internal sealed partial class KnowledgeTocNodeVm : ObservableObject
{
    public KnowledgeTocNodeVm(
        KnowledgeTopicId id,
        string title,
        ImmutableArray<KnowledgeTocNodeVm> children,
        bool isExpanded = false)
    {
        Id = id;
        Title = title;
        Children = children;
        IsExpanded = isExpanded;
    }

    public KnowledgeTopicId Id { get; }
    public string Title { get; }
    public ImmutableArray<KnowledgeTocNodeVm> Children { get; }

    [ObservableProperty]
    public partial bool IsExpanded { get; set; }
}

internal sealed partial class KnowledgeTocGroupVm(
    ExtensionId owner,
    string displayName,
    string? version,
    ImmutableArray<KnowledgeTocNodeVm> nodes,
    Action<KnowledgeTocNodeVm?> onSelected) : ObservableObject
{
    private bool _syncing;

    public ExtensionId Owner => owner;
    public string DisplayName => displayName;
    public string? Version => version;
    public ImmutableArray<KnowledgeTocNodeVm> Nodes => nodes;
    public bool HasVersion => !string.IsNullOrWhiteSpace(version);

    [ObservableProperty]
    public partial KnowledgeTocNodeVm? SelectedNode { get; set; }

    partial void OnSelectedNodeChanged(KnowledgeTocNodeVm? value)
    {
        if (!_syncing && value is not null)
            onSelected(value);
    }

    public KnowledgeTocNodeVm? SyncSelectedTopic(KnowledgeTopicId? topicId)
    {
        KnowledgeTocNodeVm? match = null;
        if (topicId is { } id)
        {
            var ancestors = new List<KnowledgeTocNodeVm>();
            match = FindNodeWithAncestors(nodes, id, ancestors);
            if (match is not null)
            {
                foreach (KnowledgeTocNodeVm ancestor in ancestors)
                    ancestor.IsExpanded = true;
            }
        }

        if (!ReferenceEquals(SelectedNode, match))
        {
            _syncing = true;
            try
            {
                SelectedNode = match;
            }
            finally
            {
                _syncing = false;
            }
        }

        return match;
    }

    public void CollectExpandedIds(HashSet<KnowledgeTopicId> expanded) =>
        CollectExpandedIds(nodes, expanded);

    private static void CollectExpandedIds(ImmutableArray<KnowledgeTocNodeVm> list, HashSet<KnowledgeTopicId> expanded)
    {
        foreach (KnowledgeTocNodeVm node in list)
        {
            if (node.IsExpanded)
                expanded.Add(node.Id);
            if (!node.Children.IsEmpty)
                CollectExpandedIds(node.Children, expanded);
        }
    }

    private static KnowledgeTocNodeVm? FindNodeWithAncestors(
        ImmutableArray<KnowledgeTocNodeVm> list,
        KnowledgeTopicId id,
        List<KnowledgeTocNodeVm> ancestors)
    {
        foreach (KnowledgeTocNodeVm node in list)
        {
            if (node.Id == id)
                return node;

            if (!node.Children.IsEmpty)
            {
                ancestors.Add(node);
                KnowledgeTocNodeVm? child = FindNodeWithAncestors(node.Children, id, ancestors);
                if (child is not null)
                    return child;
                ancestors.RemoveAt(ancestors.Count - 1);
            }
        }
        return null;
    }
}

internal sealed record KnowledgeSearchHitVm(
    KnowledgeTopicId TopicId,
    string Title,
    string Snippet,
    string HighlightQuery);

internal sealed record KnowledgeOutlineItemVm(
    string AnchorId,
    string Title,
    int Level)
{
    public Avalonia.Thickness ItemPadding => new(Level == 2 ? 6 : 16, 3, 6, 3);
    public double FontSize => Level == 2 ? 12 : 11.5;
}

internal sealed record KnowledgeLanguageOption(string Code, string Label);

internal sealed partial class KnowledgeBaseViewModel : ViewModelBase, IViewTab
{
    private readonly KnowledgeService _knowledgeService;
    private readonly ILocalization _localization;
    private readonly IWorkbenchNavigator _navigator;
    private readonly IUiDispatcher _ui;
    private readonly IClipboard? _clipboard;
    private readonly CompositeDisposable _subscriptions = [];
    private readonly Dictionary<(KnowledgeTopicId TopicId, string Locale), MdDocument> _docCache = [];
    private readonly Subject<string> _scrollToAnchor = new();
    private readonly Subject<KnowledgeTocNodeVm> _revealTocNode = new();
    private readonly HashSet<KnowledgeTopicId> _expandedTopicIds = [];
    private CancellationTokenSource? _copyResetCts;
    private string? _activeMarkdownBody;

    private bool _syncingOutline;
    private bool _syncingLanguage;
    private KnowledgeTopicId? _activeTopicId;
    private string? _activeRelativePath;
    private ExtensionId? _activeOwner;
    private ExtensionId? _missingOwner;

    public Observable<string> ScrollToAnchorRequested => _scrollToAnchor;
    public Observable<KnowledgeTocNodeVm> RevealTocNodeRequested => _revealTocNode;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CopyMarkdownIcon))]
    [NotifyPropertyChangedFor(nameof(CopyMarkdownTooltip))]
    public partial bool IsMarkdownCopied { get; private set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CopyMarkdownCommand))]
    public partial bool CanCopyMarkdown { get; private set; }

    public IconKey CopyMarkdownIcon => IsMarkdownCopied ? AllIconsKeys.General.GreenCheckmark : AllIconsKeys.General.Copy;

    public string CopyMarkdownTooltip => _localization[IsMarkdownCopied ? L10n.KbCopiedMarkdownTooltip : L10n.KbCopyMarkdownTooltip];

    [RelayCommand(CanExecute = nameof(CanCopyMarkdown))]
    private async Task CopyMarkdownAsync()
    {
        if (string.IsNullOrEmpty(_activeMarkdownBody))
            return;

        if (_clipboard is not null)
            await _clipboard.WriteTextAsync(_activeMarkdownBody);

        ResetCopyFeedback();
        IsMarkdownCopied = true;

        var cts = new CancellationTokenSource();
        _copyResetCts = cts;
        try
        {
            await Task.Delay(1500, cts.Token);
            if (!cts.IsCancellationRequested)
                IsMarkdownCopied = false;
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void ResetCopyFeedback()
    {
        _copyResetCts?.Cancel();
        _copyResetCts?.Dispose();
        _copyResetCts = null;
        IsMarkdownCopied = false;
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ContentMaxWidth))]
    [NotifyPropertyChangedFor(nameof(ContentWidthLabel))]
    public partial int SelectedWidthIndex { get; set; } = 1;

    public double ContentMaxWidth => SelectedWidthIndex switch
    {
        0 => 580,
        1 => 760,
        2 => 980,
        _ => double.PositiveInfinity,
    };

    public string ContentWidthLabel => SelectedWidthIndex switch
    {
        0 => "580 px",
        1 => "760 px",
        2 => "980 px",
        _ => "100%",
    };

    [ObservableProperty]
    public partial bool IsSidebarVisible { get; set; } = true;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(GoBackCommand))]
    public partial bool CanGoBack { get; private set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(GoForwardCommand))]
    public partial bool CanGoForward { get; private set; }

    [ObservableProperty]
    public partial string BreadcrumbOwner { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string BreadcrumbTopic { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsLocaleFallback { get; private set; }

    [ObservableProperty]
    public partial string FallbackBannerText { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string SearchQuery { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsSearching { get; private set; }

    [ObservableProperty]
    public partial bool IsSearchEmpty { get; private set; }

    [ObservableProperty]
    public partial string SearchEmptyText { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsFindBarOpen { get; set; }

    [ObservableProperty]
    public partial string FindQuery { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsMissingTopic { get; private set; }

    [ObservableProperty]
    public partial string MissingDescription { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial MdDocument? Document { get; private set; }

    [ObservableProperty]
    public partial IReadOnlyList<string> Keywords { get; private set; } = [];

    [ObservableProperty]
    public partial bool HasKeywords { get; private set; }

    public System.Collections.ObjectModel.ObservableCollection<KnowledgeLanguageOption> LanguageOptions { get; } = [];

    [ObservableProperty]
    public partial KnowledgeLanguageOption? SelectedLanguageOption { get; set; }

    [ObservableProperty]
    public partial KnowledgeTocNode? PreviousTopic { get; private set; }

    [ObservableProperty]
    public partial KnowledgeTocNode? NextTopic { get; private set; }

    [ObservableProperty]
    public partial bool HasPreviousTopic { get; private set; }

    [ObservableProperty]
    public partial bool HasNextTopic { get; private set; }

    [ObservableProperty]
    public partial bool HasAdjacentTopics { get; private set; }

    [ObservableProperty]
    public partial bool HasOutline { get; private set; }

    [ObservableProperty]
    public partial IReadOnlyList<KnowledgeTocGroupVm> TocGroups { get; private set; } = [];

    [ObservableProperty]
    public partial IReadOnlyList<KnowledgeSearchHitVm> SearchHits { get; private set; } = [];

    [ObservableProperty]
    public partial IReadOnlyList<KnowledgeOutlineItemVm> OutlineItems { get; private set; } = [];

    [ObservableProperty]
    public partial KnowledgeSearchHitVm? SelectedSearchHit { get; set; }

    [ObservableProperty]
    public partial KnowledgeOutlineItemVm? SelectedOutlineItem { get; set; }

    public KnowledgeBaseViewModel(
        KnowledgeService knowledgeService,
        ILocalization localization,
        IWorkbenchNavigator navigator,
        IUiDispatcher ui,
        IClipboard? clipboard = null)
    {
        _knowledgeService = knowledgeService;
        _localization = localization;
        _navigator = navigator;
        _ui = ui;
        _clipboard = clipboard;

        _knowledgeService.Catalog.Snapshot
            .Subscribe(_ => _ui.Post(RefreshSidebar))
            .AddTo(_subscriptions);

        _knowledgeService.EffectiveLocaleChanged
            .Subscribe(_ => _ui.Post(() =>
            {
                _docCache.Clear();
                SyncLanguageOptions();
        OnPropertyChanged(nameof(CopyMarkdownTooltip));
                RefreshSidebar();
                ApplyNavigationState(_knowledgeService.NavigationState.CurrentValue);
            }))
            .AddTo(_subscriptions);

        SyncLanguageOptions();
        OnPropertyChanged(nameof(CopyMarkdownTooltip));

        _knowledgeService.NavigationState
            .Subscribe(state => _ui.Post(() => ApplyNavigationState(state)))
            .AddTo(_subscriptions);

        _knowledgeService.ScrollToAnchor
            .Subscribe(anchor => _ui.Post(() =>
            {
                SyncOutlineSelection(anchor);
                _scrollToAnchor.OnNext(anchor);
            }))
            .AddTo(_subscriptions);

        RefreshSidebar();
        if (_knowledgeService.NavigationState.CurrentValue.CurrentTopicId is null &&
            _knowledgeService.NavigationState.CurrentValue.MissingTopicId is null)
        {
            _knowledgeService.NavigateToTopic(KnowledgeService.HomeTopicId);
        }
        else
        {
            ApplyNavigationState(_knowledgeService.NavigationState.CurrentValue);
        }
    }

    partial void OnSearchQueryChanged(string value) => RefreshSidebar();

    partial void OnIsFindBarOpenChanged(bool value)
    {
        if (!value)
            FindQuery = string.Empty;
    }

    partial void OnSelectedSearchHitChanged(KnowledgeSearchHitVm? value)
    {
        if (value is not null && value.TopicId != _activeTopicId)
            _knowledgeService.NavigateToTopic(value.TopicId);
    }

    partial void OnSelectedOutlineItemChanged(KnowledgeOutlineItemVm? value)
    {
        if (!_syncingOutline && value is not null)
            _scrollToAnchor.OnNext(value.AnchorId);
    }

    [RelayCommand(CanExecute = nameof(CanGoBack))]
    private void GoBack() => _knowledgeService.GoBack();

    [RelayCommand(CanExecute = nameof(CanGoForward))]
    private void GoForward() => _knowledgeService.GoForward();

    [RelayCommand]
    private void GoHome() => _knowledgeService.NavigateToTopic(KnowledgeService.HomeTopicId);

    [RelayCommand]
    private void CloseFindBar() => IsFindBarOpen = false;

    [RelayCommand]
    private void NavigatePrevious()
    {
        if (PreviousTopic is { } prev)
            _knowledgeService.NavigateToTopic(prev.Id);
    }

    [RelayCommand]
    private void NavigateNext()
    {
        if (NextTopic is { } next)
            _knowledgeService.NavigateToTopic(next.Id);
    }

    [RelayCommand]
    private void FilterByKeyword(string? keyword)
    {
        if (string.IsNullOrWhiteSpace(keyword))
            return;

        IsSidebarVisible = true;
        SearchQuery = keyword;
    }

    [RelayCommand]
    private void OpenMissingExtensions()
    {
        if (_missingOwner is { } owner)
            _navigator.ShowExtensionsAsync(owner).ObserveBackground();
    }

    public void SelectTocNode(KnowledgeTocNodeVm? node)
    {
        if (node is not null && node.Id != _activeTopicId)
            _knowledgeService.NavigateToTopic(node.Id);
    }

    public void ActivateLink(string url)
    {
        if (_activeTopicId is not { } sourceTopic)
            return;

        _knowledgeService.DispatchLinkAsync(url, sourceTopic, _activeRelativePath).ObserveBackground();
    }

    public Stream? TryOpenActiveAsset(string cleanPath) =>
        _activeOwner is { } owner ? _knowledgeService.TryOpenAsset(owner, cleanPath) : null;

    private void ApplyNavigationState(KnowledgeNavigationState state)
    {
        CanGoBack = state.CanGoBack;
        CanGoForward = state.CanGoForward;

        if (state.MissingTopicId is { } missingId)
        {
            _activeTopicId = null;
            _activeRelativePath = null;
            _activeOwner = null;
            _activeMarkdownBody = null;
            CanCopyMarkdown = false;
            ResetCopyFeedback();
            _missingOwner = missingId.Owner;
            IsMissingTopic = true;
            IsLocaleFallback = false;
            Document = null;
            Keywords = [];
            HasKeywords = false;
            PreviousTopic = null;
            NextTopic = null;
            HasPreviousTopic = false;
            HasNextTopic = false;
            HasAdjacentTopics = false;
            OutlineItems = [];
            HasOutline = false;
            BreadcrumbOwner = missingId.Owner.Value;
            BreadcrumbTopic = missingId.LocalName;
            MissingDescription = _localization.Format(
                L10n.KbMissingDescription,
                ("topicId", missingId.Value),
                ("owner", missingId.Owner.Value));
            SyncTocSelection(null);
            return;
        }

        if (state.CurrentTopicId is not { } topicId)
            return;

        ResolvedKnowledgeTopicContent? resolved = _knowledgeService.ResolveTopicContent(topicId, state.CurrentAnchor);
        if (resolved is null)
            return;

        IsMissingTopic = false;
        _activeTopicId = resolved.TopicId;
        _activeRelativePath = resolved.RelativeMarkdownPath;
        _activeOwner = resolved.Owner;
        _activeMarkdownBody = resolved.MarkdownBody.Trim();
        CanCopyMarkdown = !string.IsNullOrEmpty(_activeMarkdownBody);
        ResetCopyFeedback();

        BreadcrumbOwner = resolved.OwnerDisplayName;
        BreadcrumbTopic = resolved.Title;

        IsLocaleFallback = resolved.IsLocaleFallback;
        FallbackBannerText = resolved.IsLocaleFallback
            ? _localization.Format(
                L10n.KbLocaleFallbackBanner,
                ("requested", SupportedLanguages.GetDisplayName(_knowledgeService.EffectiveLocale)),
                ("resolved", SupportedLanguages.GetDisplayName(resolved.ResolvedLocale)))
            : string.Empty;

        Keywords = resolved.Keywords;
        HasKeywords = !resolved.Keywords.IsEmpty;
        PreviousTopic = resolved.PreviousTopic;
        NextTopic = resolved.NextTopic;
        HasPreviousTopic = resolved.PreviousTopic is not null;
        HasNextTopic = resolved.NextTopic is not null;
        HasAdjacentTopics = HasPreviousTopic || HasNextTopic;

        var cacheKey = (resolved.TopicId, resolved.ResolvedLocale);
        if (!_docCache.TryGetValue(cacheKey, out MdDocument? doc))
        {
            doc = MarkdigMarkdownParser.Parse(resolved.MarkdownBody);
            if (_docCache.Count >= 64)
                _docCache.Clear();
            _docCache[cacheKey] = doc;
        }

        Document = doc;

        var outline = new List<KnowledgeOutlineItemVm>();
        foreach (MdBlock block in doc.Blocks)
        {
            if (block is MdHeadingBlock h && h.Level is >= 2 and <= 3)
                outline.Add(new KnowledgeOutlineItemVm(h.AnchorId, h.Text.PlainText, h.Level));
        }

        OutlineItems = outline;
        HasOutline = outline.Count > 0;
        SyncTocSelection(resolved.TopicId);
        SyncOutlineSelection(resolved.Anchor);

        if (!string.IsNullOrWhiteSpace(resolved.Anchor))
            _scrollToAnchor.OnNext(resolved.Anchor);
    }

    private void SyncTocSelection(KnowledgeTopicId? topicId)
    {
        KnowledgeTocNodeVm? matched = null;
        foreach (KnowledgeTocGroupVm group in TocGroups)
        {
            if (group.SyncSelectedTopic(topicId) is { } found)
                matched = found;
        }

        if (matched is not null)
            _revealTocNode.OnNext(matched);
    }

    private void SyncOutlineSelection(string? anchor)
    {
        KnowledgeOutlineItemVm? target = null;
        if (!string.IsNullOrWhiteSpace(anchor))
        {
            target = OutlineItems.FirstOrDefault(
                o => string.Equals(o.AnchorId, anchor, StringComparison.OrdinalIgnoreCase));
        }

        target ??= OutlineItems.Count > 0 ? OutlineItems[0] : null;
        if (ReferenceEquals(SelectedOutlineItem, target))
            return;

        _syncingOutline = true;
        SelectedOutlineItem = target;
        _syncingOutline = false;
    }

    private void CaptureExpandedState()
    {
        if (TocGroups.Count == 0)
            return;

        _expandedTopicIds.Clear();
        foreach (KnowledgeTocGroupVm group in TocGroups)
            group.CollectExpandedIds(_expandedTopicIds);
    }

    private void RefreshSidebar()
    {
        CaptureExpandedState();

        string query = SearchQuery.Trim();
        if (query.Length > 0)
        {
            IsSearching = true;
            ImmutableArray<KnowledgeSearchHit> hits = _knowledgeService.Search(query);
            SearchHits = hits.Select(h => new KnowledgeSearchHitVm(h.TopicId, h.Title, h.Snippet, query)).ToArray();
            IsSearchEmpty = hits.IsEmpty;
            SearchEmptyText = hits.IsEmpty
                ? _localization.Format(L10n.KbSearchNoResults, ("query", query))
                : string.Empty;
            return;
        }

        IsSearching = false;
        IsSearchEmpty = false;
        SearchHits = [];

        ImmutableArray<KnowledgeOwnerTocGroup> groups = _knowledgeService.Catalog.Current.BuildTocGroups(
            _knowledgeService.EffectiveLocale,
            _knowledgeService.UiLocale);
        TocGroups = groups
            .Select(g => new KnowledgeTocGroupVm(
                g.Owner,
                g.DisplayNameKey is { IsInitialized: true } key ? _localization[key] : g.DisplayName,
                g.Version,
                [.. g.Nodes.Select(n => MapNode(n, _expandedTopicIds))],
                SelectTocNode))
            .OrderBy(static g => g.Owner == HostContract.WorkbenchOwner ? 0 : 1)
            .ThenBy(static g => g.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .ToArray();

        SyncTocSelection(_activeTopicId);
    }

    private static KnowledgeTocNodeVm MapNode(KnowledgeTocNode node, HashSet<KnowledgeTopicId> expandedIds) =>
        new(
            node.Id,
            node.Title,
            [.. node.Children.Select(child => MapNode(child, expandedIds))],
            isExpanded: expandedIds.Contains(node.Id));

    partial void OnSelectedLanguageOptionChanged(KnowledgeLanguageOption? value)
    {
        if (_syncingLanguage || value is null)
            return;

        _knowledgeService.SetPreferredLanguageAsync(value.Code).ObserveBackground();
    }

    private void SyncLanguageOptions()
    {
        _syncingLanguage = true;
        try
        {
            LanguageOptions.Clear();
            var followUi = new KnowledgeLanguageOption(string.Empty, _localization[L10n.KbLanguageFollowUi]);
            LanguageOptions.Add(followUi);

            var preferred = _knowledgeService.PreferredLanguage;
            KnowledgeLanguageOption selected = followUi;

            foreach (var lang in SupportedLanguages.All)
            {
                var option = new KnowledgeLanguageOption(lang.Code, lang.DisplayName);
                LanguageOptions.Add(option);
                if (string.Equals(lang.Code, preferred, StringComparison.OrdinalIgnoreCase))
                    selected = option;
            }

            SelectedLanguageOption = selected;
        }
        finally
        {
            _syncingLanguage = false;
        }
    }

    public ValueTask DisposeAsync()
    {
        ResetCopyFeedback();
        _scrollToAnchor.Dispose();
        _revealTocNode.Dispose();
        _subscriptions.Dispose();
        return ValueTask.CompletedTask;
    }
}
