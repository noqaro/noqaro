using System.Collections.Immutable;
using System.Text;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Noqaro.Extensibility;
using Noqaro.Kernel.FileSystem;
using Noqaro.Kernel.Settings;
using R3;
using Zio;

namespace Noqaro.Kernel.Workspaces;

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

public sealed partial class WorkspaceSearchService : IDisposable
{
    private readonly WorkspaceService _workspace;
    private readonly FileSystemRegistry _fileSystems;
    private readonly ISettings? _settings;
    private readonly ILogger<WorkspaceSearchService> _logger;
    private readonly Subject<ImmutableArray<string>> _effectiveExcludesChanged = new();
    private readonly Lock _excludesLock = new();
    private readonly LifetimeDefinition _lifetime = new();
    private ImmutableArray<string> _lastExcludes;
    private int _disposed;

    public WorkspaceSearchService(
        WorkspaceService workspace,
        FileSystemRegistry fileSystems,
        ISettings? settings = null,
        ILogger<WorkspaceSearchService>? logger = null)
    {
        _workspace = workspace;
        _fileSystems = fileSystems;
        _settings = settings;
        _logger = logger ?? NullLogger<WorkspaceSearchService>.Instance;
        _lastExcludes = ComputeEffectiveExcludes();

        _settings?.Observe(KernelSettings.WorkspaceExcludes).Skip(1)
            .Subscribe(_ => PublishExcludesIfChanged())
            .AttachTo(_lifetime.Lifetime);

        _workspace.HostState.Skip(1)
            .Subscribe(_ => PublishExcludesIfChanged())
            .AttachTo(_lifetime.Lifetime);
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
            if (mount.ResolvedSource is { } resolved && _fileSystems.Find(resolved.Scheme) is IFileSystemSearch)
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
            if (mount.ResolvedSource is { } resolved && _fileSystems.Find(resolved.Scheme) is IFileSystemSearch search)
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
        var globalExcludes = _settings is not null
            ? _settings.Get(KernelSettings.WorkspaceExcludes)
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
            return result switch
            {
                FileSearchCompleted completed => BuildMountHits(mount, resolved, completed, query),
                FileSearchUnavailable unavailable => new MountSearchResult([], false, false, new WorkspaceMountSkipped(mount.Label, resolved.Scheme, unavailable.Reason))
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

        _lifetime.Dispose();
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

public static class WorkspaceManifestFile
{
    public static WorkspaceManifest BuildExportManifest(ManagedWorkspaceRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        var hints = ImmutableDictionary.CreateBuilder<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var mount in record.Mounts)
        {
            foreach (var varName in mount.Source.Variables)
            {
                if (!hints.ContainsKey(varName) &&
                    record.VariableHints.TryGetValue(varName, out var existingHint) &&
                    !string.IsNullOrWhiteSpace(existingHint))
                {
                    hints[varName] = existingHint;
                }
            }
        }

        return new WorkspaceManifest(
            WorkspaceContract.CurrentManifestVersion,
            record.Name,
            hints.ToImmutable(),
            record.Mounts,
            record.Excludes);
    }

    public static async Task<WorkspaceManifest> ReadAsync(
        FileSystemRegistry fileSystems,
        ResourceUri manifestUri,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(fileSystems);
        if (fileSystems.Find(manifestUri.Scheme) is not { } fs)
            throw new FileNotFoundException($"No filesystem registered for scheme '{manifestUri.Scheme}'.");

        if (!await fs.FileExistsAsync(manifestUri.Path, ct).ConfigureAwait(false))
            throw new FileNotFoundException($"Workspace manifest '{manifestUri}' was not found.");

        var json = await fs.ReadAllTextAsync(manifestUri.Path, Encoding.UTF8, ct).ConfigureAwait(false);
        return WorkspaceManifestCodec.Parse(json, manifestUri.Path.GetNameWithoutExtension());
    }

    public static async Task WriteAsync(
        FileSystemRegistry fileSystems,
        ResourceUri manifestUri,
        WorkspaceManifest manifest,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(fileSystems);
        ArgumentNullException.ThrowIfNull(manifest);
        ct.ThrowIfCancellationRequested();

        var fs = fileSystems.GetRequired(manifestUri.Scheme);
        var dir = manifestUri.Path.GetParentOrRoot();
        if (dir != UPath.Root)
            await fs.CreateDirectoryAsync(dir, ct).ConfigureAwait(false);

        await fs.WriteAllTextAsync(manifestUri.Path, WorkspaceManifestCodec.Serialize(manifest), Encoding.UTF8, ct).ConfigureAwait(false);
    }
}
