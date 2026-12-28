using System.Collections.Immutable;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Noqaro.Workbench.Commands;
using Noqaro.Workbench.Documents;
using Noqaro.Workbench.Primitives;
using Noqaro.Workbench.Settings;
using Noqaro.Workbench.Workspace;
using Noqaro.Workbench.Chrome;
using Noqaro.Extensibility;
using Noqaro.Workbench.Features.Settings;
using Noqaro.Workbench.Shell;
using Noqaro.Workbench.Shell.Threading;
using R3;

namespace Noqaro.Workbench.Features.CommandPalette;

internal abstract record FileSearchViewState
{
    public sealed record Idle : FileSearchViewState
    {
        public static Idle Instance { get; } = new();
    }

    public sealed record NoWorkspace : FileSearchViewState
    {
        public static NoWorkspace Instance { get; } = new();
    }

    public sealed record NotSearchable : FileSearchViewState
    {
        public static NotSearchable Instance { get; } = new();
    }

    public sealed record Searching(string Query) : FileSearchViewState;

    public sealed record Ready(string Query, WorkspaceSearchCompleted Result) : FileSearchViewState;
}

internal sealed class FilePaletteProvider : IPaletteProvider
{
    private static readonly TimeSpan DebounceDelay = TimeSpan.FromMilliseconds(120);
    private const int MaxPaletteResults = 100;

    private readonly WorkspaceService _workspace;
    private readonly WorkspaceFileSearchService _searchService;
    private readonly IDocuments _documents;
    private readonly IEditors _editors;
    private readonly EditorResolver _editorResolver;
    private readonly SettingsDialogLauncher _settingsLauncher;
    private readonly ILocalization _localization;
    private readonly IUiDispatcher _ui;
    private readonly ILogger<FilePaletteProvider> _logger;
    private readonly Subject<Unit> _entriesChanged = new();
    private readonly Subject<string> _queryInput = new();
    private readonly IDisposable _searchPipeline;
    private readonly IDisposable _workspaceSubscription;
    private readonly IDisposable _documentsSubscription;
    private readonly IDisposable _excludesSubscription;
    private readonly IDisposable _limitSubscription;
    private readonly IDisposable _localeSubscription;
    private readonly IAsyncRelayCommand _openWorkspaceSettingsCommand;

    private FileSearchViewState _state = FileSearchViewState.Idle.Instance;
    private string _activeQuery = string.Empty;

    public FilePaletteProvider(
        WorkspaceService workspace,
        WorkspaceFileSearchService searchService,
        SettingsService settings,
        IDocuments documents,
        IEditors editors,
        EditorResolver editorResolver,
        SettingsDialogLauncher settingsLauncher,
        ILocalization localization,
        IUiDispatcher ui,
        ILogger<FilePaletteProvider> logger)
    {
        _workspace = workspace;
        _searchService = searchService;
        _documents = documents;
        _editors = editors;
        _editorResolver = editorResolver;
        _settingsLauncher = settingsLauncher;
        _localization = localization;
        _ui = ui;
        _logger = logger;

        _openWorkspaceSettingsCommand = new AsyncRelayCommand(() =>
            _settingsLauncher.ShowOrActivateAsync(WorkspaceSettingsSection.Id.Value));

        _searchPipeline = _queryInput
            .Debounce(DebounceDelay)
            .SubscribeAwait(ExecuteSearchAsync, AwaitOperation.Switch);

        _workspaceSubscription = workspace.HostState.Subscribe(ui.OnUi<HostWorkspaceState>(_ => RefreshSearchState()));
        _documentsSubscription = documents.OpenDocuments.Skip(1).Subscribe(
            ui.OnUi<ImmutableArray<DocumentInfo>>(_ => _entriesChanged.OnNext(Unit.Default)));
        _excludesSubscription = searchService.EffectiveExcludesChanged.Subscribe(ui.OnUi<ImmutableArray<string>>(_ => RefreshSearchState()));
        _limitSubscription = settings.Observe(WorkbenchSettings.WorkspaceSearchMaxEntries).Skip(1).Subscribe(ui.OnUi<int>(_ => RefreshSearchState()));
        _localeSubscription = _localization.Culture.Skip(1).Subscribe(
            _ => ui.Post(() => _entriesChanged.OnNext(Unit.Default)));
    }

    public CommandPaletteScope Scope => CommandPaletteScope.Files;
    public string ScopeLabel => _localization[L10n.PaletteScopeFiles];
    public string PlaceholderText => _localization[L10n.PalettePlaceholderFiles];
    public bool IsLoading => _state is FileSearchViewState.Searching;
    public PaletteNotice? Notice => BuildSkippedNotice();

    public Observable<Unit> EntriesChanged => _entriesChanged;

    public void UpdateQuery(string query)
    {
        var normalized = query.Trim();
        if (string.Equals(normalized, _activeQuery, StringComparison.Ordinal))
            return;

        _activeQuery = normalized;

        if (_workspace.Current.IsEmpty)
        {
            SetState(FileSearchViewState.NoWorkspace.Instance);
            _queryInput.OnNext(string.Empty);
            return;
        }

        if (!_searchService.HasSearchableMounts())
        {
            SetState(FileSearchViewState.NotSearchable.Instance);
            _queryInput.OnNext(string.Empty);
            return;
        }

        if (normalized.Length == 0)
        {
            SetState(FileSearchViewState.Idle.Instance);
            _queryInput.OnNext(string.Empty);
            return;
        }

        SetState(new FileSearchViewState.Searching(normalized));
        _queryInput.OnNext(normalized);
    }

    public string GetEmptyText()
    {
        if (BuildSkippedNotice() is { } notice)
            return notice.Message;

        return _state switch
        {
            FileSearchViewState.Searching => _localization[L10n.PaletteFilesScanning],
            FileSearchViewState.NoWorkspace => _localization[L10n.PaletteFilesNoWorkspace],
            FileSearchViewState.NotSearchable => _localization[L10n.PaletteFilesNotSearchable],
            FileSearchViewState.Idle => _workspace.Current.IsEmpty
                ? _localization[L10n.PaletteFilesNoWorkspace]
                : !_searchService.HasSearchableMounts()
                    ? _localization[L10n.PaletteFilesNotSearchable]
                    : _localization[L10n.PaletteFilesTypeToSearch],
            _ => _localization[L10n.CommonNoMatchingResults]
        };
    }

    public IEnumerable<PaletteEntry> GetEntries()
    {
        var seenUris = new HashSet<ResourceUri>();
        var kindLabel = _localization[L10n.PaletteKindFile];

        if (_state is FileSearchViewState.Ready ready && !ready.Result.Hits.IsDefaultOrEmpty)
        {
            var multiMount = _workspace.Mounts.Length > 1;
            foreach (var hit in ready.Result.Hits)
            {
                seenUris.Add(hit.SourceUri);
                var trimmed = hit.RelativeDisplayPath.TrimStart('/');
                var subtitle = multiMount
                    ? trimmed
                    : trimmed.Split('/', 2) is [_, var rest] ? rest : trimmed;

                yield return new PaletteEntry(
                    Key: $"file:{hit.SourceUri}",
                    Scope: CommandPaletteScope.Files,
                    KindLabel: kindLabel,
                    Title: hit.FileName,
                    Subtitle: subtitle,
                    ShortcutGesture: null,
                    Icon: _editorResolver.ResolveFileOrDefaultIcon(hit.SourceUri),
                    ExecuteAsync: () => _editors.OpenAsync(hit.SourceUri));
            }
        }

        // Also surface open documents (covers single-file mode and external files outside workspace mounts).
        var query = _activeQuery;
        var hasWorkspaceSearch = !_workspace.Current.IsEmpty && _searchService.HasSearchableMounts();
        if (hasWorkspaceSearch && query.Length == 0)
            yield break;

        foreach (var doc in _documents.OpenDocuments.CurrentValue)
        {
            if (seenUris.Contains(doc.Resource))
                continue;

            var subtitle = doc.Resource.ToString();
            if (query.Length > 0 &&
                !doc.Title.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                !subtitle.Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            yield return new PaletteEntry(
                Key: $"open:{doc.Resource}",
                Scope: CommandPaletteScope.Files,
                KindLabel: kindLabel,
                Title: doc.Title,
                Subtitle: subtitle,
                ShortcutGesture: null,
                Icon: _editorResolver.ResolveFileOrDefaultIcon(doc.Resource),
                ExecuteAsync: () => _editors.OpenAsync(doc.Resource));
        }
    }

    private PaletteNotice? BuildSkippedNotice()
    {
        if (_state is not FileSearchViewState.Ready ready || ready.Result.SkippedMounts.IsDefaultOrEmpty)
            return null;

        var skipped = ready.Result.SkippedMounts;
        var hasLocalSkipped = skipped.Any(static s => s.Scheme == ResourceScheme.File);
        var actionLabel = hasLocalSkipped ? _localization[L10n.PaletteFilesConfigureExcludes] : null;
        var actionCommand = hasLocalSkipped ? _openWorkspaceSettingsCommand : null;

        if (skipped.Length == 1)
        {
            var single = skipped[0];
            var msg = _localization.Format(
                L10n.PaletteFilesRejectedSingle,
                ("mount", single.MountLabel),
                ("reason", single.Reason));
            return new PaletteNotice(msg, single.Reason, actionLabel, actionCommand);
        }

        var mountsText = string.Join(", ", skipped.Select(static s => s.MountLabel));
        var summary = _localization.Format(
            L10n.PaletteFilesRejectedMany,
            ("count", skipped.Length),
            ("mounts", mountsText));
        var tooltip = string.Join(
            Environment.NewLine,
            skipped.Select(static s => $"• {s.MountLabel}: {s.Reason}"));
        return new PaletteNotice(summary, tooltip, actionLabel, actionCommand);
    }

    private async ValueTask ExecuteSearchAsync(string query, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(query))
            return;

        try
        {
            var result = await _searchService.SearchAsync(
                query,
                MaxPaletteResults,
                FileSearchKinds.Files,
                includeIgnored: false,
                ct).ConfigureAwait(false);

            if (ct.IsCancellationRequested)
                return;

            var nextState = result.Value switch
            {
                WorkspaceSearchCompleted completed => (FileSearchViewState)new FileSearchViewState.Ready(query, completed),
                _ => FileSearchViewState.NotSearchable.Instance
            };

            _ui.Post(() =>
            {
                if (!ct.IsCancellationRequested && string.Equals(_activeQuery, query, StringComparison.Ordinal))
                    SetState(nextState);
            });
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Workspace file search failed.");
            _ui.Post(() =>
            {
                if (!ct.IsCancellationRequested && string.Equals(_activeQuery, query, StringComparison.Ordinal))
                    SetState(FileSearchViewState.Idle.Instance);
            });
        }
    }

    private void RefreshSearchState()
    {
        var pending = _activeQuery;
        _activeQuery = string.Empty;
        if (pending.Length > 0)
            UpdateQuery(pending);
        else
            SetState(_workspace.Current.IsEmpty
                ? FileSearchViewState.NoWorkspace.Instance
                : _searchService.HasSearchableMounts()
                    ? FileSearchViewState.Idle.Instance
                    : FileSearchViewState.NotSearchable.Instance);
    }

    private void SetState(FileSearchViewState next)
    {
        _state = next;
        _entriesChanged.OnNext(Unit.Default);
    }

    public void Dispose()
    {
        _localeSubscription.Dispose();
        _limitSubscription.Dispose();
        _excludesSubscription.Dispose();
        _documentsSubscription.Dispose();
        _workspaceSubscription.Dispose();
        _searchPipeline.Dispose();
        _queryInput.OnCompleted();
        _queryInput.Dispose();
        _entriesChanged.OnCompleted();
        _entriesChanged.Dispose();
    }
}
