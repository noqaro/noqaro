using System.Collections.Immutable;
using System.Threading.Channels;
using Noqaro.Extensibility;
using Noqaro.Workbench.Documents;
using Noqaro.Workbench.FileSystem;
using Noqaro.Workbench.Runtime;
using Noqaro.Workbench.Storage;
using R3;
using Zio;

namespace Noqaro.Workbench.Workspace;

internal static class WorkspaceFileWatchPipeline
{
    private static readonly string[] DefaultExcludedSegments =
    [
        "bin", "obj", ".git", ".vs", "node_modules", "artifacts", "TestResults"
    ];

    public static Observable<WorkspaceFileEvent> Create(
        WorkspaceService workspace,
        VfsResourceWatcher sharedWatcher,
        FileSystemRegistry fileSystems,
        WorkspaceFileWatchOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var globs = options.Patterns.Select(static p => new DocumentGlob(p)).ToArray();

        return Observable.Create<WorkspaceFileEvent>(observer =>
        {
            var gate = new Lock();
            var pending = new Dictionary<ResourceUri, WorkspaceFileChange>(fileSystems.ResourceComparer);
            var previousSnapshots = new Dictionary<ResourceUri, Dictionary<ResourceUri, DateTimeOffset>>(fileSystems.ResourceComparer);
            var workChannel = Channel.CreateUnbounded<(ResourceUri Dir, bool IsInitialSnapshot)>(new UnboundedChannelOptions
            {
                SingleReader = true,
                SingleWriter = false
            });
            var cts = new CancellationTokenSource();
            bool overflowed = false;
            ResourceUri overflowRoot = default;
            Timer? flushTimer = null;
            int disposed = 0;

            void Flush(object? _)
            {
                WorkspaceFileEvent? evt = null;
                lock (gate)
                {
                    if (Volatile.Read(ref disposed) != 0)
                        return;

                    if (overflowed)
                    {
                        evt = new WorkspaceFilesOverflowed(overflowRoot);
                        overflowed = false;
                        overflowRoot = default;
                        pending.Clear();
                    }
                    else if (pending.Count > 0)
                    {
                        evt = new WorkspaceFileBatch([.. pending.Values]);
                        pending.Clear();
                    }
                }

                if (evt is { } toEmit)
                    observer.OnNext(toEmit);
            }

            void ScheduleFlushLocked()
            {
                int dueMs = Math.Max(10, (int)options.Debounce.TotalMilliseconds);
                flushTimer ??= new Timer(Flush, null, Timeout.Infinite, Timeout.Infinite);
                flushTimer.Change(dueMs, Timeout.Infinite);
            }

            void RecordChangeLocked(ResourceUri fileUri, WorkspaceFileChangeKind kind, ResourceUri rootDir)
            {
                if (overflowed)
                    return;

                if (pending.TryGetValue(fileUri, out var existing))
                {
                    var merged = (existing.Kind, kind) switch
                    {
                        (WorkspaceFileChangeKind.Created, WorkspaceFileChangeKind.Modified) => WorkspaceFileChangeKind.Created,
                        _ => kind
                    };
                    pending[fileUri] = new WorkspaceFileChange(fileUri, merged);
                }
                else
                {
                    if (pending.Count >= options.MaxBatchSize)
                    {
                        overflowed = true;
                        overflowRoot = rootDir;
                        pending.Clear();
                        return;
                    }
                    pending[fileUri] = new WorkspaceFileChange(fileUri, kind);
                }
            }

            async Task<Dictionary<ResourceUri, DateTimeOffset>?> ReadDirectorySnapshotAsync(ResourceUri dirUri, CancellationToken ct)
            {
                if (fileSystems.TryGet(dirUri.Scheme) is not { } fs)
                    return null;

                var files = new Dictionary<ResourceUri, DateTimeOffset>(fileSystems.ResourceComparer);
                try
                {
                    if (!await fs.DirectoryExistsAsync(dirUri.Path, ct).ConfigureAwait(false))
                        return files;

                    await foreach (var item in fs.EnumerateItemsAsync(dirUri.Path, SearchOption.TopDirectoryOnly, cancellationToken: ct).ConfigureAwait(false))
                    {
                        if (item.IsDirectory)
                            continue;

                        var fileUri = new ResourceUri(dirUri.Scheme, item.Path);
                        if (MatchesFilter(fileUri, workspace, globs, options.RespectWorkspaceExcludes))
                            files[fileUri] = item.LastWriteTime;
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    return null;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    return null;
                }

                return files;
            }

            async Task ProcessLoopAsync(CancellationToken ct)
            {
                try
                {
                    await foreach (var (dirUri, isInitialSnapshot) in workChannel.Reader.ReadAllAsync(ct).ConfigureAwait(false))
                    {
                        if (Volatile.Read(ref disposed) != 0)
                            break;

                        var current = await ReadDirectorySnapshotAsync(dirUri, ct).ConfigureAwait(false);
                        if (current is null)
                            continue;

                        lock (gate)
                        {
                            if (Volatile.Read(ref disposed) != 0)
                                break;

                            if (isInitialSnapshot)
                            {
                                previousSnapshots[dirUri] = current;
                                continue;
                            }

                            if (!previousSnapshots.TryGetValue(dirUri, out var prior))
                            {
                                foreach (var fileUri in current.Keys)
                                    RecordChangeLocked(fileUri, WorkspaceFileChangeKind.Modified, dirUri);
                            }
                            else
                            {
                                foreach (var (fileUri, mtime) in current)
                                {
                                    if (!prior.TryGetValue(fileUri, out var prevMtime))
                                        RecordChangeLocked(fileUri, WorkspaceFileChangeKind.Created, dirUri);
                                    else if (mtime != prevMtime)
                                        RecordChangeLocked(fileUri, WorkspaceFileChangeKind.Modified, dirUri);
                                }

                                foreach (var oldUri in prior.Keys)
                                {
                                    if (!current.ContainsKey(oldUri))
                                        RecordChangeLocked(oldUri, WorkspaceFileChangeKind.Deleted, dirUri);
                                }
                            }

                            previousSnapshots[dirUri] = current;
                            if (overflowed || pending.Count > 0)
                                ScheduleFlushLocked();
                        }
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                }
            }

            foreach (var mount in workspace.Mounts)
            {
                if (mount.ResolvedSource is { } root)
                    workChannel.Writer.TryWrite((root, IsInitialSnapshot: true));
            }

            var sub = sharedWatcher.DirectoriesChanged.Subscribe(changedDirs =>
            {
                if (Volatile.Read(ref disposed) != 0)
                    return;

                foreach (var dirUri in changedDirs)
                    workChannel.Writer.TryWrite((dirUri, IsInitialSnapshot: false));
            });

            Task.Run(() => ProcessLoopAsync(cts.Token), CancellationToken.None).ObserveBackground();

            return Disposable.Create(() =>
            {
                Interlocked.Exchange(ref disposed, 1);
                sub.Dispose();
                workChannel.Writer.TryComplete();
                cts.Cancel();
                cts.Dispose();
                lock (gate)
                {
                    flushTimer?.Dispose();
                    flushTimer = null;
                    pending.Clear();
                    previousSnapshots.Clear();
                }
            });
        });
    }

    private static bool MatchesFilter(
        ResourceUri fileUri,
        WorkspaceService workspace,
        DocumentGlob[] globs,
        bool respectExcludes)
    {
        if (respectExcludes)
        {
            foreach (var seg in fileUri.Path.Split())
            {
                if (DefaultExcludedSegments.Contains(seg, StringComparer.OrdinalIgnoreCase))
                    return false;
            }
        }

        UPath? wsRel = workspace.TryResolveWorkspacePath(fileUri, out var resolved) ? resolved : (UPath?)null;
        foreach (var glob in globs)
        {
            if (glob.Matches(fileUri.Path, wsRel))
                return true;
        }
        return false;
    }
}
