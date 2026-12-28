using System.Collections.Immutable;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Noqaro.Extensibility;
using Noqaro.Workbench.FileSystem;
using Noqaro.Workbench.Primitives;
using R3;
using Zio;

namespace Noqaro.Workbench.Workspace;

public sealed record WorkspaceFileSearchHit(
    ResourceUri SourceUri,
    UPath WorkspacePath,
    string FileName,
    string RelativeDisplayPath,
    string MountLabel,
    bool IsDirectory,
    double Score);

public sealed record WorkspaceMountSkipped(
    string MountLabel,
    ResourceScheme Scheme,
    string Reason);

public sealed record WorkspaceSearchNoMounts
{
    private WorkspaceSearchNoMounts() { }
    public static WorkspaceSearchNoMounts Instance { get; } = new();
}

public sealed record WorkspaceSearchCompleted(
    ImmutableArray<WorkspaceFileSearchHit> Hits,
    bool IsTruncated,
    bool IsIndexing,
    ImmutableArray<WorkspaceMountSkipped> SkippedMounts);

public union WorkspaceFileSearchResult(
    WorkspaceSearchNoMounts,
    WorkspaceSearchCompleted);

public sealed partial class WorkspaceFileSearchService : IDisposable
{
    private readonly WorkspaceService _workspace;
    private readonly FileSystemRegistry _fileSystems;
    private readonly ISettings? _settings;
    private readonly BuiltInHostSettings? _hostSettings;
    private readonly ILogger<WorkspaceFileSearchService> _logger;
    private readonly Subject<ImmutableArray<string>> _effectiveExcludesChanged = new();
    private readonly Lock _excludesLock = new();
    private readonly IDisposable? _settingsSub;
    private readonly IDisposable _workspaceSub;
    private ImmutableArray<string> _lastExcludes;
    private int _disposed;

    public WorkspaceFileSearchService(
        WorkspaceService workspace,
        FileSystemRegistry fileSystems,
        ISettings? settings = null,
        BuiltInHostSettings? hostSettings = null,
        ILogger<WorkspaceFileSearchService>? logger = null)
    {
        _workspace = workspace;
        _fileSystems = fileSystems;
        _settings = settings;
        _hostSettings = hostSettings;
        _logger = logger ?? NullLogger<WorkspaceFileSearchService>.Instance;
        _lastExcludes = ComputeEffectiveExcludes();

        if (_settings is not null && _hostSettings is not null)
        {
            _settingsSub = _settings.Observe(_hostSettings.WorkspaceExcludes).Skip(1).Subscribe(_ => PublishExcludesIfChanged());
        }

        _workspaceSub = _workspace.HostState.Skip(1).Subscribe(_ => PublishExcludesIfChanged());
    }

    public ImmutableArray<string> EffectiveExcludes => ComputeEffectiveExcludes();

    public Observable<ImmutableArray<string>> EffectiveExcludesChanged => _effectiveExcludesChanged;

    public bool HasSearchableMounts()
    {
        var origin = _workspace.Current;
        if (origin.IsEmpty)
            return false;

        foreach (var mount in origin.Mounts)
        {
            if (mount.ResolvedSource is { } resolved && _fileSystems.TryGet(resolved.Scheme) is IFileSystemSearch)
                return true;
        }

        return false;
    }

    public async Task<WorkspaceFileSearchResult> SearchAsync(
        string query,
        int maxResults = 100,
        FileSearchKinds kinds = FileSearchKinds.Files,
        bool includeIgnored = false,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var origin = _workspace.Current;
        if (origin.IsEmpty)
            return WorkspaceSearchNoMounts.Instance;

        var searchableMounts = new List<(HostWorkspaceMount Mount, IFileSystemSearch Search)>();
        foreach (var mount in origin.Mounts)
        {
            if (mount.ResolvedSource is { } resolved && _fileSystems.TryGet(resolved.Scheme) is IFileSystemSearch search)
                searchableMounts.Add((mount, search));
        }

        if (searchableMounts.Count == 0)
            return WorkspaceSearchNoMounts.Instance;

        var effectiveExcludes = ComputeEffectiveExcludes();
        var clampedMax = Math.Max(1, maxResults);

        var tasks = searchableMounts
            .Select(entry => QueryMountAsync(entry.Mount, entry.Search, query, clampedMax, kinds, effectiveExcludes, includeIgnored, ct))
            .ToArray();

        var results = await Task.WhenAll(tasks).ConfigureAwait(false);

        var hits = new List<WorkspaceFileSearchHit>();
        var skipped = ImmutableArray.CreateBuilder<WorkspaceMountSkipped>();
        var isTruncated = false;
        var isIndexing = false;

        foreach (var result in results)
        {
            hits.AddRange(result.Hits);
            isTruncated |= result.IsTruncated;
            isIndexing |= result.IsIndexing;
            if (result.Skipped is not null)
                skipped.Add(result.Skipped);
        }

        hits.Sort(static (a, b) =>
        {
            var cmp = b.Score.CompareTo(a.Score);
            return cmp != 0 ? cmp : StringComparer.OrdinalIgnoreCase.Compare(a.RelativeDisplayPath, b.RelativeDisplayPath);
        });

        if (hits.Count > clampedMax)
        {
            isTruncated = true;
            hits.RemoveRange(clampedMax, hits.Count - clampedMax);
        }

        return new WorkspaceSearchCompleted(
            [.. hits],
            isTruncated,
            isIndexing,
            skipped.ToImmutable());
    }

    private ImmutableArray<string> ComputeEffectiveExcludes()
    {
        var globalExcludes = _settings is not null && _hostSettings is not null
            ? _settings.Get(_hostSettings.WorkspaceExcludes)
            : WorkspaceContract.DefaultExcludes;

        return WorkspacePathRules.MergeExcludes(globalExcludes, _workspace.Current.Excludes);
    }

    private void PublishExcludesIfChanged()
    {
        if (Volatile.Read(ref _disposed) != 0)
            return;

        var next = ComputeEffectiveExcludes();
        bool changed;
        lock (_excludesLock)
        {
            changed = !_lastExcludes.SequenceEqual(next, StringComparer.OrdinalIgnoreCase);
            if (changed)
                _lastExcludes = next;
        }

        if (changed && Volatile.Read(ref _disposed) == 0)
            _effectiveExcludesChanged.OnNext(next);
    }

    private async Task<MountSearchResult> QueryMountAsync(
        HostWorkspaceMount mount,
        IFileSystemSearch search,
        string query,
        int maxResults,
        FileSearchKinds kinds,
        ImmutableArray<string> excludes,
        bool includeIgnored,
        CancellationToken ct)
    {
        if (mount.ResolvedSource is not { } resolved)
            return MountSearchResult.Empty;

        try
        {
            var fsQuery = new FileSearchQuery(
                resolved.Path,
                query,
                maxResults,
                kinds,
                excludes,
                includeIgnored);

            var result = await search.SearchAsync(fsQuery, ct).ConfigureAwait(false);
            return result.Value switch
            {
                FileSearchCompleted completed => BuildMountHits(mount, resolved, completed, query),
                FileSearchUnavailable unavailable => new MountSearchResult([], false, false, new WorkspaceMountSkipped(mount.Label, resolved.Scheme, unavailable.Reason)),
                _ => MountSearchResult.Empty
            };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            LogMountSearchFailed(_logger, resolved.ToString(), ex);
            return new MountSearchResult([], false, false, new WorkspaceMountSkipped(mount.Label, resolved.Scheme, ex.Message));
        }
    }

    private static MountSearchResult BuildMountHits(
        HostWorkspaceMount mount,
        ResourceUri resolved,
        FileSearchCompleted completed,
        string query)
    {
        var list = new List<WorkspaceFileSearchHit>(completed.Matches.Length);
        foreach (var match in completed.Matches)
        {
            var sourceUri = new ResourceUri(resolved.Scheme, match.Path);
            if (!mount.TryMapFromSource(sourceUri, out var wsPath))
                continue;

            var name = match.Path.GetName();
            var relDisplay = wsPath.FullName;
            var score = match.Score ?? SearchablePhysicalFileSystem.ScoreMatch(relDisplay.TrimStart('/'), name, query);
            list.Add(new WorkspaceFileSearchHit(
                sourceUri,
                wsPath,
                name,
                relDisplay,
                mount.Label,
                match.IsDirectory,
                score));
        }

        return new MountSearchResult(list, completed.IsTruncated, completed.IsIndexing, null);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        _settingsSub?.Dispose();
        _workspaceSub.Dispose();
        _effectiveExcludesChanged.OnCompleted();
        _effectiveExcludesChanged.Dispose();
    }

    private sealed record MountSearchResult(
        List<WorkspaceFileSearchHit> Hits,
        bool IsTruncated,
        bool IsIndexing,
        WorkspaceMountSkipped? Skipped)
    {
        public static MountSearchResult Empty { get; } = new([], false, false, null);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "File search failed for mount '{MountSource}'.")]
    private static partial void LogMountSearchFailed(ILogger logger, string mountSource, Exception ex);
}
