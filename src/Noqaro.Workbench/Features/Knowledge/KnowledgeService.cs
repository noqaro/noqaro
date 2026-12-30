using System.Collections.Immutable;
using Microsoft.Extensions.Logging;
using Noqaro.Extensibility;
using Noqaro.Workbench.Commands;
using Noqaro.Workbench.Extensibility;
using Noqaro.Workbench.Localization;
using Noqaro.Workbench.Settings;
using R3;

namespace Noqaro.Workbench.Features.Knowledge;

public static class KnowledgeSettings
{
    public static readonly Setting<string> PreferredLanguage = new(
        HostContract.WorkbenchOwner,
        "knowledge.preferred-language",
        string.Empty);
}

public sealed record KnowledgeNavigationState(
    KnowledgeTopicId? CurrentTopicId,
    string? CurrentAnchor,
    KnowledgeTopicId? MissingTopicId,
    bool CanGoBack,
    bool CanGoForward)
{
    public static KnowledgeNavigationState Empty { get; } = new(null, null, null, false, false);
}

internal sealed class KnowledgeNavigationHistory
{
    public const int MaxHistoryDepth = 64;

    private readonly List<(KnowledgeTopicId TopicId, string? Anchor)> _back = [];
    private readonly List<(KnowledgeTopicId TopicId, string? Anchor)> _forward = [];
    private KnowledgeTopicId? _currentTopicId;
    private string? _currentAnchor;
    private KnowledgeTopicId? _missingTopicId;

    public KnowledgeNavigationState Snapshot => new(
        _currentTopicId,
        _currentAnchor,
        _missingTopicId,
        _back.Count > 0,
        _forward.Count > 0);

    public int BackCount => _back.Count;

    public string? NavigateTopic(KnowledgeTopicId topicId, string? anchor = null)
    {
        string? normalizedAnchor = string.IsNullOrWhiteSpace(anchor) ? null : anchor.Trim();
        if (_missingTopicId is null &&
            _currentTopicId == topicId &&
            string.Equals(_currentAnchor, normalizedAnchor, StringComparison.OrdinalIgnoreCase))
        {
            return normalizedAnchor;
        }

        if (_currentTopicId is { } prev && _missingTopicId is null)
            Push(_back, (prev, _currentAnchor));

        _currentTopicId = topicId;
        _currentAnchor = normalizedAnchor;
        _missingTopicId = null;
        _forward.Clear();
        return null;
    }

    public string? NavigateAnchor(string anchor)
    {
        if (_currentTopicId is not { } current || _missingTopicId is not null)
            return null;

        string normalized = anchor.Trim();
        if (normalized.Length == 0)
            return null;

        if (!string.Equals(_currentAnchor, normalized, StringComparison.OrdinalIgnoreCase))
        {
            Push(_back, (current, _currentAnchor));
            _currentAnchor = normalized;
            _forward.Clear();
        }

        return normalized;
    }

    public void NavigateMissing(KnowledgeTopicId missingTopicId)
    {
        if (_currentTopicId is { } prev && _missingTopicId is null)
            Push(_back, (prev, _currentAnchor));

        _currentTopicId = null;
        _currentAnchor = null;
        _missingTopicId = missingTopicId;
        _forward.Clear();
    }

    public bool GoBack()
    {
        if (_back.Count == 0)
            return false;

        var target = _back[^1];
        _back.RemoveAt(_back.Count - 1);

        if (_currentTopicId is { } current && _missingTopicId is null)
            Push(_forward, (current, _currentAnchor));

        _currentTopicId = target.TopicId;
        _currentAnchor = target.Anchor;
        _missingTopicId = null;
        return true;
    }

    public bool GoForward()
    {
        if (_forward.Count == 0)
            return false;

        var target = _forward[^1];
        _forward.RemoveAt(_forward.Count - 1);

        if (_currentTopicId is { } current && _missingTopicId is null)
            Push(_back, (current, _currentAnchor));

        _currentTopicId = target.TopicId;
        _currentAnchor = target.Anchor;
        _missingTopicId = null;
        return true;
    }

    private static void Push(List<(KnowledgeTopicId TopicId, string? Anchor)> stack, (KnowledgeTopicId TopicId, string? Anchor) entry)
    {
        if (stack.Count >= MaxHistoryDepth)
            stack.RemoveAt(0);
        stack.Add(entry);
    }
}

internal static partial class KnowledgeLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "Rejected knowledge link '{RawHref}': {Reason}")]
    public static partial void LinkRejected(ILogger logger, string rawHref, string reason);

    [LoggerMessage(Level = LogLevel.Information, Message = "Dispatched knowledge link from {SourceTopic} -> {TargetKind} ({Outcome})")]
    public static partial void LinkDispatched(ILogger logger, KnowledgeTopicId sourceTopic, string targetKind, string outcome);
}

public sealed record ResolvedKnowledgeTopicContent(
    KnowledgeTopicId TopicId,
    ExtensionId Owner,
    string OwnerDisplayName,
    string Title,
    string? Summary,
    ImmutableArray<string> Keywords,
    string MarkdownBody,
    string RelativeMarkdownPath,
    string ResolvedLocale,
    bool IsLocaleFallback,
    string? Anchor,
    KnowledgeTocNode? PreviousTopic,
    KnowledgeTocNode? NextTopic);

internal sealed class KnowledgeService(
    KnowledgeCatalog catalog,
    LocalizationService localization,
    SettingsService settings,
    CommandService commands,
    ContributionRegistry contributions,
    KnowledgeWorkbenchActions actions,
    ProductIdentity product,
    ILogger<KnowledgeService> logger) : IKnowledgeBase, IDisposable
{
    private readonly Lock _navGate = new();
    private readonly KnowledgeNavigationHistory _history = new();
    private readonly ReactiveProperty<KnowledgeNavigationState> _navigationState = new(KnowledgeNavigationState.Empty);
    private readonly Subject<string> _scrollToAnchor = new();

    public KnowledgeCatalog Catalog => catalog;
    public ReadOnlyReactiveProperty<KnowledgeNavigationState> NavigationState => _navigationState;
    public Observable<string> ScrollToAnchor => _scrollToAnchor;

    public string PreferredLanguage => settings.Get(KnowledgeSettings.PreferredLanguage);

    public string EffectiveLocale
    {
        get
        {
            var preferred = PreferredLanguage;
            return SupportedLanguages.IsSupported(preferred)
                ? preferred.Trim()
                : localization.Locale.CurrentValue;
        }
    }

    public string UiLocale => localization.Locale.CurrentValue;

    public Observable<string> EffectiveLocaleChanged =>
        localization.Locale.AsObservable()
            .Merge(settings.Observe(KnowledgeSettings.PreferredLanguage).Skip(1))
            .Select(_ => EffectiveLocale);

    public Task SetPreferredLanguageAsync(string locale, CancellationToken ct = default)
    {
        var normalized = SupportedLanguages.IsSupported(locale) ? locale.Trim() : string.Empty;
        return settings.SetAsync(KnowledgeSettings.PreferredLanguage, normalized, ct);
    }

    public static KnowledgeTopicId HomeTopicId { get; } = new(HostContract.WorkbenchOwner, "index");

    public async Task<KnowledgeOpenResult> OpenAsync(
        KnowledgeTopicId topicId,
        string? anchor = null)
    {
        if (!catalog.Current.TryGetTopic(topicId, out _))
        {
            UpdateHistory(h => { h.NavigateMissing(topicId); return null; });
            await actions.OpenKnowledgeBaseAsync().ConfigureAwait(false);
            return new KnowledgeTopicNotFound(topicId);
        }

        UpdateHistory(h => h.NavigateTopic(topicId, anchor));
        await actions.OpenKnowledgeBaseAsync().ConfigureAwait(false);
        return new KnowledgeOpened(topicId, anchor);
    }

    public Task<KnowledgeOpenResult> OpenHomeAsync() =>
        OpenAsync(HomeTopicId, null);

    public void NavigateToTopic(KnowledgeTopicId topicId, string? anchor = null)
    {
        if (!catalog.Current.TryGetTopic(topicId, out _))
        {
            UpdateHistory(h => { h.NavigateMissing(topicId); return null; });
            return;
        }

        UpdateHistory(h => h.NavigateTopic(topicId, anchor));
    }

    public void GoBack() => UpdateHistory(static h => { h.GoBack(); return null; });

    public void GoForward() => UpdateHistory(static h => { h.GoForward(); return null; });

    public ResolvedKnowledgeTopicContent? ResolveTopicContent(KnowledgeTopicId topicId, string? anchor = null)
    {
        if (!catalog.Current.TryGetTopic(topicId, out KnowledgeTopicRecord? record) || record is null)
            return null;

        string locale = EffectiveLocale;
        string uiLocale = UiLocale;
        KnowledgeTopicVariant? variant = record.ResolveVariant(locale, out bool isFallback, uiLocale);
        if (variant is null)
            return null;

        (KnowledgeTocNode? prev, KnowledgeTocNode? next) = catalog.Current.FindAdjacentTopics(topicId, locale, uiLocale);

        var ownerDisplayName = record.OwnerDisplayNameKey is { IsInitialized: true } key
            ? localization[key]
            : record.OwnerDisplayName;

        return new ResolvedKnowledgeTopicContent(
            record.Id,
            record.Owner,
            ownerDisplayName,
            variant.Meta.DerivedTitle,
            variant.Meta.FrontMatter.Summary,
            variant.Meta.FrontMatter.Keywords,
            variant.Meta.BodyWithoutFrontMatter,
            variant.RelativeMarkdownPath,
            variant.Locale,
            isFallback,
            anchor,
            prev,
            next);
    }

    public Stream? TryOpenAsset(ExtensionId owner, string relativeAssetPath) =>
        catalog.Current.TryOpenAsset(owner, relativeAssetPath);

    public ImmutableArray<KnowledgeSearchHit> Search(string? query, int maxResults = 20) =>
        KnowledgeSearchEngine.Search(catalog.Current, EffectiveLocale, query, maxResults, UiLocale);

    public async Task<KnowledgeLinkDispatchResult> DispatchLinkAsync(
        string rawHref,
        KnowledgeTopicId sourceTopicId,
        string? sourceRelativeMarkdownPath,
        CancellationToken ct = default)
    {
        KnowledgeLinkTarget target = KnowledgeLinkParser.Parse(rawHref, sourceTopicId, sourceRelativeMarkdownPath, product.UriScheme);

        KnowledgeLinkDispatchResult result = target switch
        {
            KnowledgeAnchorLink anchor => HandleAnchor(anchor),
            KnowledgeTopicLink topic => HandleTopic(topic),
            KnowledgeSettingsLink settingsLink => await HandleSettingsAsync(settingsLink, ct).ConfigureAwait(false),
            KnowledgeToolWindowLink tw => await HandleToolWindowAsync(tw, ct).ConfigureAwait(false),
            KnowledgeExtensionsLink ext => await HandleExtensionsAsync(ext, ct).ConfigureAwait(false),
            KnowledgeCommandLink cmd => await HandleCommandAsync(cmd, sourceTopicId, ct).ConfigureAwait(false),
            KnowledgeExternalLink external => await HandleExternalAsync(external, ct).ConfigureAwait(false),
            KnowledgeRejectedLink rejected => HandleRejected(rejected),
            _ => new KnowledgeLinkRejected("Unsupported knowledge link target.")
        };

        string outcome = result.Value?.GetType().Name ?? "Unknown";
        KnowledgeLog.LinkDispatched(logger, sourceTopicId, target.GetType().Name, outcome);
        return result;
    }

    private KnowledgeLinkDispatchResult HandleAnchor(KnowledgeAnchorLink link)
    {
        UpdateHistory(h => h.NavigateAnchor(link.Anchor));
        return KnowledgeLinkHandled.Instance;
    }

    private KnowledgeLinkDispatchResult HandleTopic(KnowledgeTopicLink link)
    {
        if (!catalog.Current.TryGetTopic(link.TopicId, out _))
        {
            UpdateHistory(h => { h.NavigateMissing(link.TopicId); return null; });
            return new KnowledgeLinkTargetUnavailable($"Knowledge topic '{link.TopicId}' is not available.");
        }

        UpdateHistory(h => h.NavigateTopic(link.TopicId, link.Anchor));
        return KnowledgeLinkHandled.Instance;
    }

    private async Task<KnowledgeLinkDispatchResult> HandleSettingsAsync(KnowledgeSettingsLink link, CancellationToken ct)
    {
        bool opened = await actions.OpenSettingsAsync(link.PageId, link.SettingId, ct).ConfigureAwait(false);
        if (!opened)
        {
            string reason = $"Settings page '{link.PageId}' is not available.";
            actions.ShowNotice("Settings Unavailable", reason, MessageKind.Warning);
            return new KnowledgeLinkTargetUnavailable(reason);
        }

        return KnowledgeLinkHandled.Instance;
    }

    private async Task<KnowledgeLinkDispatchResult> HandleToolWindowAsync(KnowledgeToolWindowLink link, CancellationToken ct)
    {
        bool opened = await actions.OpenToolWindowAsync(link.ToolWindowId, ct).ConfigureAwait(false);
        if (!opened)
        {
            string reason = $"Tool window '{link.ToolWindowId}' is not available.";
            actions.ShowNotice("Tool Window Unavailable", reason, MessageKind.Warning);
            return new KnowledgeLinkTargetUnavailable(reason);
        }

        return KnowledgeLinkHandled.Instance;
    }

    private async Task<KnowledgeLinkDispatchResult> HandleExtensionsAsync(KnowledgeExtensionsLink link, CancellationToken ct)
    {
        await actions.OpenExtensionsAsync(link.FocusExtensionId, ct).ConfigureAwait(false);
        return KnowledgeLinkHandled.Instance;
    }

    private async Task<KnowledgeLinkDispatchResult> HandleCommandAsync(
        KnowledgeCommandLink link,
        KnowledgeTopicId sourceTopicId,
        CancellationToken ct)
    {
        if (!contributions.Current.TryGetCommand(link.CommandId, out var item))
        {
            string reason = $"Command '{link.CommandId}' is not registered.";
            actions.ShowNotice("Command Unavailable", reason, MessageKind.Warning);
            return new KnowledgeLinkTargetUnavailable(reason);
        }

        if (!commands.CanExecute(link.CommandId))
        {
            string reason = $"Command '{link.CommandId}' cannot be executed in the current context.";
            actions.ShowNotice("Command Unavailable", reason, MessageKind.Information);
            return new KnowledgeLinkTargetUnavailable(reason);
        }

        KnowledgeCommandGateDecision decision = KnowledgeCommandPolicy.Evaluate(
            sourceTopicId.Owner,
            link.CommandId,
            HostContract.WorkbenchOwner);

        if (decision is RequireKnowledgeCommandConfirmation confirm)
        {
            string title = ResolveCommandTitle(item);
            bool allowed = await actions.ConfirmCommandExecutionAsync(
                link.CommandId,
                title,
                sourceTopicId,
                confirm.IsCrossOwner,
                ct).ConfigureAwait(false);

            if (!allowed)
                return KnowledgeLinkCanceled.Instance;
        }

        CommandResult cmdResult = await commands.ExecuteAsync(link.CommandId, ct).ConfigureAwait(false);
        return cmdResult.Value switch
        {
            CommandSucceeded => KnowledgeLinkHandled.Instance,
            CommandCanceled => KnowledgeLinkCanceled.Instance,
            CommandUnknown u => new KnowledgeLinkTargetUnavailable($"Command '{u.Id}' is unknown."),
            CommandUnavailable u => new KnowledgeLinkTargetUnavailable($"Command '{u.Id}' is unavailable."),
            CommandFailed f => new KnowledgeLinkRejected(f.ErrorMessage),
            _ => KnowledgeLinkHandled.Instance
        };
    }

    private async Task<KnowledgeLinkDispatchResult> HandleExternalAsync(
        KnowledgeExternalLink link,
        CancellationToken ct)
    {
        bool confirmed = await actions.ConfirmExternalLinkAsync(
            link.Url,
            link.DisplayHost,
            link.IsHttps,
            ct).ConfigureAwait(false);

        if (!confirmed)
            return KnowledgeLinkCanceled.Instance;

        await actions.OpenExternalUrlAsync(link.Url, ct).ConfigureAwait(false);
        return KnowledgeLinkHandled.Instance;
    }

    private KnowledgeLinkDispatchResult HandleRejected(KnowledgeRejectedLink link)
    {
        KnowledgeLog.LinkRejected(logger, link.RawHref, link.Reason);
        actions.ShowNotice("Link Blocked", link.Reason, MessageKind.Warning);
        return new KnowledgeLinkRejected(link.Reason);
    }

    private string ResolveCommandTitle(CommandContributionItem item)
    {
        if (item.Descriptor.Title.IsInitialized)
        {
            string localized = localization[item.Descriptor.Title];
            if (!string.IsNullOrWhiteSpace(localized))
                return localized;
        }
        return item.Descriptor.Id.LocalName;
    }

    private void UpdateHistory(Func<KnowledgeNavigationHistory, string?> mutate)
    {
        string? scrollAnchor;
        lock (_navGate)
        {
            scrollAnchor = mutate(_history);
            _navigationState.Value = _history.Snapshot;
        }

        if (!string.IsNullOrWhiteSpace(scrollAnchor))
            _scrollToAnchor.OnNext(scrollAnchor);
    }

    public void Dispose()
    {
        _scrollToAnchor.Dispose();
        _navigationState.Dispose();
    }
}
