using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.IO.Enumeration;
using Noqaro.Extensibility;
using Zio;
using Zio.FileSystems;

namespace Noqaro.Kernel.FileSystem;

public static class PathExcludeMatcher
{
    public static bool IsExcluded(string pathOrName, ImmutableArray<string> excludes)
    {
        if (string.IsNullOrEmpty(pathOrName))
            return true;

        var normalizedPath = pathOrName.Replace('\\', '/').Trim('/');
        if (string.IsNullOrEmpty(normalizedPath))
            return true;

        if (excludes.IsDefaultOrEmpty)
            return false;

        var segments = normalizedPath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        foreach (var rawPattern in excludes)
        {
            if (string.IsNullOrWhiteSpace(rawPattern))
                continue;

            var pattern = rawPattern.Replace('\\', '/').Trim().Trim('/');
            var hasRecursivePrefix = pattern.StartsWith("**/", StringComparison.Ordinal);
            if (hasRecursivePrefix)
                pattern = pattern[3..];

            if (pattern.Contains('/'))
            {
                if (FileSystemName.MatchesSimpleExpression(pattern, normalizedPath, ignoreCase: true) ||
                    (hasRecursivePrefix && FileSystemName.MatchesSimpleExpression("*/" + pattern, normalizedPath, ignoreCase: true)))
                {
                    return true;
                }
                continue;
            }

            foreach (var segment in segments)
            {
                if (FileSystemName.MatchesSimpleExpression(pattern, segment, ignoreCase: true))
                    return true;
            }
        }

        return false;
    }
}

public sealed class SearchablePhysicalFileSystem(
    Func<int>? maxEntriesProvider = null,
    Func<int, string>? rejectedReasonFormatter = null)
    : PhysicalFileSystemAsync, IFileSystemSearch
{
    public const int DefaultMaxEntries = 50_000;
    public const int MinMaxEntries = 1_000;
    public const int MaxMaxEntries = 500_000;

    private readonly ConcurrentDictionary<string, RootCache> _caches = new(StringComparer.OrdinalIgnoreCase);

    internal int CachedRootCount => _caches.Count;
    internal int ActiveWatcherCount => _caches.Values.Count(static c => c.HasActiveWatcher);

    public async Task<FileSearchResult> SearchAsync(
        FileSearchQuery query,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!await DirectoryExistsAsync(query.Root, cancellationToken).ConfigureAwait(false))
            return new FileSearchCompleted([]);

        var entryLimit = ResolveEntryLimit();
        var maxResults = Math.Max(1, query.MaxResults);
        var rootKey = query.Root.FullName;
        var cacheKey = BuildCacheKey(query.Excludes, query.IncludeIgnored, entryLimit);
        var cache = _caches.GetOrAdd(rootKey, _ => new RootCache(() => CreateWatcher(query.Root)));

        var state = await cache.GetOrBuildAsync(
            cacheKey,
            () => ScanRootAsync(query.Root, cacheKey, query.Excludes, query.IncludeIgnored, entryLimit, cancellationToken),
            cancellationToken).ConfigureAwait(false);

        if (state is RootIndexState.Rejected rejected)
        {
            var reason = rejectedReasonFormatter?.Invoke(rejected.EntryLimit)
                         ?? $"File count exceeds the {rejected.EntryLimit:N0} limit.";
            return new FileSearchUnavailable(reason);
        }

        var ready = (RootIndexState.Ready)state;
        var needle = query.Query.Trim();
        var scored = new List<(UPath Path, bool IsDir, double Score)>();

        foreach (var entry in ready.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (entry.IsDirectory && !query.Kinds.HasFlag(FileSearchKinds.Directories))
                continue;
            if (!entry.IsDirectory && !query.Kinds.HasFlag(FileSearchKinds.Files))
                continue;

            var score = ScoreMatch(entry.RelativePath, entry.Name, needle);
            if (score <= 0)
                continue;

            scored.Add((entry.FullPath, entry.IsDirectory, score));
        }

        scored.Sort(static (a, b) =>
        {
            var cmp = b.Score.CompareTo(a.Score);
            return cmp != 0 ? cmp : StringComparer.OrdinalIgnoreCase.Compare(a.Path.FullName, b.Path.FullName);
        });

        var truncated = scored.Count > maxResults;
        if (truncated)
            scored.RemoveRange(maxResults, scored.Count - maxResults);

        var matches = ImmutableArray.CreateBuilder<FileSearchMatch>(scored.Count);
        foreach (var (path, isDir, score) in scored)
            matches.Add(new FileSearchMatch(path, isDir, score));

        return new FileSearchCompleted(matches.MoveToImmutable(), IsTruncated: truncated);
    }

    private int ResolveEntryLimit() =>
        Math.Clamp(maxEntriesProvider?.Invoke() ?? DefaultMaxEntries, MinMaxEntries, MaxMaxEntries);

    private System.IO.FileSystemWatcher? CreateWatcher(UPath root)
    {
        try
        {
            if (!ResourceUri.File(root).TryToLocalPath(out var physical) || !Directory.Exists(physical))
                return null;

            return new System.IO.FileSystemWatcher(physical)
            {
                IncludeSubdirectories = true,
                NotifyFilter = System.IO.NotifyFilters.FileName | System.IO.NotifyFilters.DirectoryName,
                EnableRaisingEvents = true
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            return null;
        }
    }

    private async Task<RootIndexState> ScanRootAsync(
        UPath root,
        string cacheKey,
        ImmutableArray<string> excludes,
        bool includeIgnored,
        int entryLimit,
        CancellationToken ct)
    {
        var entries = ImmutableArray.CreateBuilder<IndexedEntry>();
        var queue = new Queue<(UPath Full, string RelPrefix)>();
        queue.Enqueue((root, string.Empty));

        while (queue.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var (dir, relPrefix) = queue.Dequeue();

            try
            {
                await foreach (var item in EnumerateItemsAsync(dir, SearchOption.TopDirectoryOnly, cancellationToken: ct).ConfigureAwait(false))
                {
                    ct.ThrowIfCancellationRequested();
                    var name = item.GetName();
                    var relPath = relPrefix.Length == 0 ? name : $"{relPrefix}/{name}";

                    if (!includeIgnored && PathExcludeMatcher.IsExcluded(relPath, excludes))
                        continue;

                    if (entries.Count >= entryLimit)
                        return new RootIndexState.Rejected(cacheKey, entryLimit);

                    var fullPath = dir / name;
                    if (item.IsDirectory)
                        queue.Enqueue((fullPath, relPath));

                    entries.Add(new IndexedEntry(fullPath, relPath, name, item.IsDirectory));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }

        return new RootIndexState.Ready(cacheKey, entries.ToImmutable());
    }

    internal static double ScoreMatch(string relativePath, string fileName, string query)
    {
        if (string.IsNullOrEmpty(query))
            return 1.0;

        if (string.Equals(fileName, query, StringComparison.OrdinalIgnoreCase))
            return 100.0;

        if (fileName.StartsWith(query, StringComparison.OrdinalIgnoreCase))
            return 85.0 - Math.Min(fileName.Length * 0.05, 10.0);

        var nameIdx = fileName.IndexOf(query, StringComparison.OrdinalIgnoreCase);
        if (nameIdx >= 0)
            return 70.0 - Math.Min(nameIdx * 0.2 + fileName.Length * 0.03, 15.0);

        var pathIdx = relativePath.IndexOf(query, StringComparison.OrdinalIgnoreCase);
        if (pathIdx >= 0)
            return 50.0 - Math.Min(relativePath.Length * 0.02, 15.0);

        var qi = 0;
        var consecutive = 0;
        var bonus = 0.0;
        for (var i = 0; i < relativePath.Length && qi < query.Length; i++)
        {
            if (char.ToUpperInvariant(relativePath[i]) == char.ToUpperInvariant(query[qi]))
            {
                qi++;
                consecutive++;
                bonus += consecutive * 1.5;
                if (i == 0 || relativePath[i - 1] is '/' or '\\' or '-' or '_' or '.')
                    bonus += 3.0;
            }
            else
            {
                consecutive = 0;
            }
        }

        return qi == query.Length ? Math.Max(1.0, 20.0 + Math.Min(bonus, 25.0) - relativePath.Length * 0.02) : 0.0;
    }

    private static string BuildCacheKey(ImmutableArray<string> excludes, bool includeIgnored, int entryLimit)
    {
        var ex = excludes.IsDefaultOrEmpty
            ? string.Empty
            : string.Join('|', excludes.OrderBy(static e => e, StringComparer.OrdinalIgnoreCase));
        return $"{entryLimit}\0{(includeIgnored ? '1' : '0')}\0{ex}";
    }

    protected override async ValueTask DisposeAsync(bool disposing)
    {
        if (disposing)
        {
            foreach (var cache in _caches.Values)
                cache.Dispose();
            _caches.Clear();
        }

        await base.DisposeAsync(disposing).ConfigureAwait(false);
    }

    private sealed record IndexedEntry(UPath FullPath, string RelativePath, string Name, bool IsDirectory);

    private abstract record RootIndexState(string CacheKey)
    {
        public sealed record Ready(string CacheKey, ImmutableArray<IndexedEntry> Entries) : RootIndexState(CacheKey);
        public sealed record Rejected(string CacheKey, int EntryLimit) : RootIndexState(CacheKey);
    }

    private sealed class RootCache(Func<System.IO.FileSystemWatcher?> watcherFactory) : IDisposable
    {
        private readonly Lock _gate = new();
        private System.IO.FileSystemWatcher? _watcher;
        private RootIndexState? _state;
        private long _version;
        private bool _disposed;

        public bool HasActiveWatcher
        {
            get
            {
                lock (_gate)
                    return _watcher is not null;
            }
        }

        public async Task<RootIndexState> GetOrBuildAsync(
            string cacheKey,
            Func<Task<RootIndexState>> scan,
            CancellationToken ct)
        {
            long capturedVersion;
            lock (_gate)
            {
                if (_state is { } current && string.Equals(current.CacheKey, cacheKey, StringComparison.Ordinal))
                    return current;

                capturedVersion = _version;
            }

            var built = await Task.Run(scan, ct).ConfigureAwait(false);

            System.IO.FileSystemWatcher? watcherToDispose = null;
            RootIndexState result;
            lock (_gate)
            {
                if (_disposed)
                    return built;

                if (_version == capturedVersion)
                {
                    _state = built;
                    if (built is RootIndexState.Ready)
                        EnsureWatcherLocked();
                    else
                        watcherToDispose = DetachWatcherLocked();
                }

                result = _state is { } latest && string.Equals(latest.CacheKey, cacheKey, StringComparison.Ordinal)
                    ? latest
                    : built;
            }

            watcherToDispose?.Dispose();
            return result;
        }

        private void EnsureWatcherLocked()
        {
            if (_watcher is not null || _disposed)
                return;

            var watcher = watcherFactory();
            if (watcher is null)
                return;

            watcher.Created += OnFsChanged;
            watcher.Deleted += OnFsChanged;
            watcher.Renamed += OnFsChanged;
            _watcher = watcher;
        }

        private System.IO.FileSystemWatcher? DetachWatcherLocked()
        {
            var watcher = _watcher;
            if (watcher is null)
                return null;

            watcher.Created -= OnFsChanged;
            watcher.Deleted -= OnFsChanged;
            watcher.Renamed -= OnFsChanged;
            _watcher = null;
            return watcher;
        }

        private void OnFsChanged(object sender, FileSystemEventArgs e)
        {
            lock (_gate)
            {
                _version++;
                _state = null;
            }
        }

        public void Dispose()
        {
            System.IO.FileSystemWatcher? watcher;
            lock (_gate)
            {
                _disposed = true;
                watcher = DetachWatcherLocked();
            }

            watcher?.Dispose();
        }
    }
}
