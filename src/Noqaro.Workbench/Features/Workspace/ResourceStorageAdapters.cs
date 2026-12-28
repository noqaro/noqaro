using System.Buffers;
using System.Collections.Immutable;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Extensions.Logging;
using Noqaro.Workbench.Ports;
using Noqaro.Workbench.Runtime;
using Noqaro.Workbench.Documents;
using Noqaro.Extensibility;
using Noqaro.Workbench.FileSystem;
using R3;
using Zio;

namespace Noqaro.Workbench.Storage;

public sealed record StorageUnchanged(ContentFingerprint RefreshedFingerprint, bool IsFileReadOnly);
public sealed record StorageModified(ContentFingerprint CurrentFingerprint, bool IsFileReadOnly);

public sealed record StorageDeleted
{
    private StorageDeleted() { }
    public static StorageDeleted Instance { get; } = new();
}

public sealed record StorageUnavailable
{
    private StorageUnavailable() { }
    public static StorageUnavailable Instance { get; } = new();
}

public union StorageInspectResult(StorageUnchanged, StorageModified, StorageDeleted, StorageUnavailable);

public sealed class VfsResourceStorage(FileSystemRegistry fileSystems, ILogger<VfsResourceStorage> logger) : IDisposable
{
    private const int StreamBufferSize = 64 * 1024;
    public const long DefaultMaxHashInspectBytes = 16L * 1024 * 1024;

    private readonly Lock _locksGuard = new();
    private readonly Dictionary<ResourceUri, ResourceLockEntry> _resourceLocks = new(fileSystems.ResourceComparer);
    private readonly CancellationTokenSource _disposeCts = new();
    private int _disposed;

    internal FileSystemRegistry FileSystems => fileSystems;

    internal long MaxHashInspectBytes { get; init; } = DefaultMaxHashInspectBytes;

    internal int ActiveResourceLockCount
    {
        get
        {
            lock (_locksGuard)
                return _resourceLocks.Count;
        }
    }

    public bool IsSameResource(ResourceUri left, ResourceUri right) =>
        fileSystems.AreSameResource(left, right);

    public async ValueTask<long?> TryGetFileLengthAsync(ResourceUri resource, CancellationToken cancellationToken = default)
    {
        if (!resource.IsInitialized ||
            !fileSystems.IsConnected(resource.Scheme) ||
            fileSystems.TryGet(resource.Scheme) is not { } fs)
        {
            return null;
        }

        try
        {
            return await fs.FileExistsAsync(resource.Path, cancellationToken).ConfigureAwait(false)
                ? await fs.GetFileLengthAsync(resource.Path, cancellationToken).ConfigureAwait(false)
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return null;
        }
    }

    public async Task<(TResult Result, ContentFingerprint Fingerprint, bool IsReadOnly)> ReadStreamAsync<TResult>(
        ResourceUri resource,
        Func<Stream, CancellationToken, Task<TResult>> reader,
        Func<TResult, bool> shouldComputeFingerprint,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var fs = fileSystems.GetRequired(resource.Scheme);
        if (fileSystems.NeedsSilentConnect(resource.Scheme))
            await fileSystems.ConnectAsync(resource.Scheme, FileSystemConnectMode.Silent, cancellationToken).ConfigureAwait(false);
        if (!fileSystems.IsConnected(resource.Scheme))
            throw new IOException($"File system '{resource.Scheme}://' is not connected.");

        if (await fs.DirectoryExistsAsync(resource.Path, cancellationToken).ConfigureAwait(false))
            throw new IOException($"'{resource}' is a directory.");

        if (!await fs.FileExistsAsync(resource.Path, cancellationToken).ConfigureAwait(false))
            throw new FileNotFoundException($"Resource '{resource}' was not found.");

        var isReadOnly = fileSystems.IsReadOnly(resource.Scheme) ||
                         (await fs.GetAttributesAsync(resource.Path, cancellationToken).ConfigureAwait(false)).HasFlag(FileAttributes.ReadOnly);
        var lastWriteUtc = (await fs.GetLastWriteTimeAsync(resource.Path, cancellationToken).ConfigureAwait(false)).ToUniversalTime();

        await using var rawStream = await fs.OpenFileAsync(resource.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, cancellationToken).ConfigureAwait(false);
        using var hashingStream = new HashingReadStream(rawStream);

        var result = await reader(hashingStream, cancellationToken).ConfigureAwait(false);
        if (!shouldComputeFingerprint(result))
            return (result, ContentFingerprint.Empty, isReadOnly);

        var (length, sha256) = await hashingStream.CompleteHashAsync(cancellationToken).ConfigureAwait(false);
        return (result, new ContentFingerprint(length, lastWriteUtc, sha256), isReadOnly);
    }

    public Task<StorageWriteResult> WriteStreamAsync(
        ResourceUri destination,
        Func<Stream, CancellationToken, Task> writer,
        ContentFingerprint? expectedFingerprint,
        CancellationToken cancellationToken,
        bool createParentDirectory = false,
        IProgress<long>? progress = null) =>
        EnqueueForResourceAsync(
            destination,
            ct => WriteFileCoreAsync(destination, writer, expectedFingerprint, createParentDirectory, progress, ct),
            cancellationToken);

    public Task<StorageInspectResult> InspectAsync(
        ResourceUri resource,
        ContentFingerprint expected,
        CancellationToken cancellationToken) =>
        EnqueueForResourceAsync(
            resource,
            ct => InspectCoreAsync(resource, expected, ct),
            cancellationToken);

    public Task<bool> MatchesFingerprintAsync(
        ResourceUri resource,
        ContentFingerprint expected,
        CancellationToken cancellationToken) =>
        EnqueueForResourceAsync(
            resource,
            ct => MatchesFingerprintCoreAsync(resource, expected, ct),
            cancellationToken);

    public void Dispose()
    {
        lock (_locksGuard)
        {
            if (_disposed != 0)
                return;

            _disposed = 1;
            _disposeCts.Cancel();
            _disposeCts.Dispose();
        }
    }

    private async Task<TResult> EnqueueForResourceAsync<TResult>(
        ResourceUri resource,
        Func<CancellationToken, Task<TResult>> operation,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        ResourceLockEntry entry;
        CancellationTokenSource? linked;
        CancellationToken effectiveToken;
        lock (_locksGuard)
        {
            ObjectDisposedException.ThrowIf(_disposed != 0, this);
            if (!_resourceLocks.TryGetValue(resource, out entry!))
            {
                entry = new ResourceLockEntry();
                _resourceLocks[resource] = entry;
            }

            entry.RefCount++;
            linked = cancellationToken.CanBeCanceled
                ? CancellationTokenSource.CreateLinkedTokenSource(_disposeCts.Token, cancellationToken)
                : null;
            effectiveToken = linked?.Token ?? _disposeCts.Token;
        }

        try
        {
            await entry.Gate.WaitAsync(effectiveToken).ConfigureAwait(false);
            try
            {
                ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
                return await operation(effectiveToken).ConfigureAwait(false);
            }
            finally
            {
                entry.Gate.Release();
            }
        }
        finally
        {
            linked?.Dispose();
            lock (_locksGuard)
            {
                entry.RefCount--;
                if (entry.RefCount == 0)
                {
                    _resourceLocks.Remove(resource);
                    entry.Gate.Dispose();
                }
            }
        }
    }

    private sealed class ResourceLockEntry
    {
        public SemaphoreSlim Gate { get; } = new(1, 1);
        public int RefCount;
    }

    private async Task<StorageInspectResult> InspectCoreAsync(
        ResourceUri resource,
        ContentFingerprint expected,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (fileSystems.TryGet(resource.Scheme) is not { } fs ||
            !fileSystems.IsConnected(resource.Scheme))
        {
            return StorageUnavailable.Instance;
        }

        try
        {
            if (await fs.DirectoryExistsAsync(resource.Path, cancellationToken).ConfigureAwait(false) ||
                !await fs.FileExistsAsync(resource.Path, cancellationToken).ConfigureAwait(false))
            {
                return fileSystems.IsConnected(resource.Scheme)
                    ? StorageDeleted.Instance
                    : StorageUnavailable.Instance;
            }

            var isReadOnly = fileSystems.IsReadOnly(resource.Scheme) ||
                             (await fs.GetAttributesAsync(resource.Path, cancellationToken).ConfigureAwait(false)).HasFlag(FileAttributes.ReadOnly);
            var length = await fs.GetFileLengthAsync(resource.Path, cancellationToken).ConfigureAwait(false);
            var lastWriteUtc = (await fs.GetLastWriteTimeAsync(resource.Path, cancellationToken).ConfigureAwait(false)).ToUniversalTime();

            var skipHashForLargeFile = length > MaxHashInspectBytes;
            if ((expected.HasHash || (skipHashForLargeFile && expected.LastWriteUtc != default)) &&
                expected.MatchesMetadata(length, lastWriteUtc))
            {
                return new StorageUnchanged(expected, isReadOnly);
            }

            if (skipHashForLargeFile)
            {
                var metadataOnlyFp = new ContentFingerprint(length, lastWriteUtc, []);
                return new StorageModified(metadataOnlyFp, isReadOnly);
            }

            await using var stream = await fs.OpenFileAsync(resource.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, cancellationToken).ConfigureAwait(false);
            var sha256Bytes = await ComputeSha256Async(stream, cancellationToken).ConfigureAwait(false);
            var currentFp = new ContentFingerprint(length, lastWriteUtc, ImmutableCollectionsMarshal.AsImmutableArray(sha256Bytes));

            return expected.MatchesHash(sha256Bytes)
                ? new StorageUnchanged(currentFp, isReadOnly)
                : new StorageModified(currentFp, isReadOnly);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return fileSystems.IsConnected(resource.Scheme)
                ? StorageDeleted.Instance
                : StorageUnavailable.Instance;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ObjectDisposedException)
        {
            return StorageUnavailable.Instance;
        }
    }

    private async Task<bool> MatchesFingerprintCoreAsync(
        ResourceUri resource,
        ContentFingerprint expected,
        CancellationToken cancellationToken) =>
        (await InspectCoreAsync(resource, expected, cancellationToken).ConfigureAwait(false)).Value is StorageUnchanged;

    private async Task<StorageWriteResult> WriteFileCoreAsync(
        ResourceUri destination,
        Func<Stream, CancellationToken, Task> writer,
        ContentFingerprint? expectedFingerprint,
        bool createParentDirectory,
        IProgress<long>? progress,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var fs = fileSystems.GetRequired(destination.Scheme);
        if (!fileSystems.IsConnected(destination.Scheme))
            throw new IOException($"File system '{destination.Scheme}://' is not connected.");

        var parent = destination.Path.GetParentOrRoot();

        if (!await fs.DirectoryExistsAsync(parent, cancellationToken).ConfigureAwait(false))
        {
            if (createParentDirectory && !fileSystems.IsReadOnly(destination.Scheme))
                await fs.CreateDirectoryAsync(parent, cancellationToken).ConfigureAwait(false);
            else
                throw new DirectoryNotFoundException($"The directory '{parent}' does not exist.");
        }

        if (expectedFingerprint is { } expected)
        {
            var inspect = await InspectCoreAsync(destination, expected, cancellationToken).ConfigureAwait(false);
            if (inspect.Value is StorageUnavailable)
                throw new IOException($"File system '{destination.Scheme}://' is not connected.");
            if (inspect.Value is not StorageUnchanged)
            {
                return new StorageWriteConflict(
                    $"'{destination.Path}' was modified or deleted externally.");
            }
        }

        if (await fs.FileExistsAsync(destination.Path, cancellationToken).ConfigureAwait(false) &&
            (fileSystems.IsReadOnly(destination.Scheme) || (await fs.GetAttributesAsync(destination.Path, cancellationToken).ConfigureAwait(false)).HasFlag(FileAttributes.ReadOnly)))
        {
            throw new UnauthorizedAccessException($"The file '{destination}' is read-only.");
        }

        var tempPath = parent / $".tmp_{Guid.NewGuid():N}_{destination.Path.GetName()}";
        try
        {
            long writtenLength;
            ImmutableArray<byte> sha256;
            await using (var rawStream = await fs.OpenFileAsync(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, cancellationToken).ConfigureAwait(false))
            using (var hashingStream = new HashingWriteStream(rawStream, progress))
            {
                await writer(hashingStream, cancellationToken).ConfigureAwait(false);
                await hashingStream.FlushAsync(cancellationToken).ConfigureAwait(false);
                writtenLength = hashingStream.BytesWritten;
                sha256 = hashingStream.GetHash();
            }

            if (await fs.FileExistsAsync(destination.Path, cancellationToken).ConfigureAwait(false))
            {
                var backupPath = parent / $".bak_{Guid.NewGuid():N}_{destination.Path.GetName()}";
                await fs.ReplaceFileAsync(tempPath, destination.Path, backupPath, ignoreMetadataErrors: true, cancellationToken).ConfigureAwait(false);
                if (await fs.FileExistsAsync(backupPath, cancellationToken).ConfigureAwait(false))
                    await fs.DeleteFileAsync(backupPath, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await fs.MoveFileAsync(tempPath, destination.Path, cancellationToken).ConfigureAwait(false);
            }

            var lastWriteUtc = (await fs.GetLastWriteTimeAsync(destination.Path, cancellationToken).ConfigureAwait(false)).ToUniversalTime();
            return new StorageWritten(new ContentFingerprint(writtenLength, lastWriteUtc, sha256));
        }
        catch (OperationCanceledException)
        {
            await TryDeleteTempFileAsync(fs, tempPath).ConfigureAwait(false);
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            await TryDeleteTempFileAsync(fs, tempPath).ConfigureAwait(false);
            logger.LogWarning(ex, "Write failed for {Resource}", destination);
            throw;
        }
    }

    private static async Task<byte[]> ComputeSha256Async(Stream stream, CancellationToken ct)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = ArrayPool<byte>.Shared.Rent(StreamBufferSize);
        try
        {
            int read;
            while ((read = await stream.ReadAsync(buffer.AsMemory(0, StreamBufferSize), ct).ConfigureAwait(false)) > 0)
                hash.AppendData(buffer, 0, read);

            return hash.GetHashAndReset();
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static async Task TryDeleteTempFileAsync(IFileSystemAsync fs, UPath tempPath)
    {
        try
        {
            if (await fs.FileExistsAsync(tempPath).ConfigureAwait(false))
                await fs.DeleteFileAsync(tempPath).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private sealed class HashingReadStream(Stream inner) : Stream
    {
        private readonly IncrementalHash _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        private long _hashedBytes;
        private bool _hashInvalidated;

        public override bool CanRead => inner.CanRead;
        public override bool CanSeek => inner.CanSeek;
        public override bool CanWrite => false;
        public override long Length => inner.Length;
        public override long Position
        {
            get => inner.Position;
            set
            {
                if (value != inner.Position)
                    _hashInvalidated = true;
                inner.Position = value;
            }
        }

        public override void Flush() => inner.Flush();

        public override int Read(byte[] buffer, int offset, int count)
        {
            var read = inner.Read(buffer, offset, count);
            if (read > 0 && !_hashInvalidated)
            {
                _hash.AppendData(buffer, offset, read);
                _hashedBytes += read;
            }
            return read;
        }

        public override int Read(Span<byte> buffer)
        {
            var read = inner.Read(buffer);
            if (read > 0 && !_hashInvalidated)
            {
                _hash.AppendData(buffer[..read]);
                _hashedBytes += read;
            }
            return read;
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var read = await inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (read > 0 && !_hashInvalidated)
            {
                _hash.AppendData(buffer.Span[..read]);
                _hashedBytes += read;
            }
            return read;
        }

        public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            await ReadAsync(buffer.AsMemory(offset, count), cancellationToken).ConfigureAwait(false);

        public override long Seek(long offset, SeekOrigin origin)
        {
            var next = inner.Seek(offset, origin);
            if (next != _hashedBytes)
                _hashInvalidated = true;
            return next;
        }

        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public async Task<(long Length, ImmutableArray<byte> Sha256)> CompleteHashAsync(CancellationToken ct)
        {
            if (_hashInvalidated && inner.CanSeek)
            {
                inner.Position = 0;
                var recomputed = await ComputeSha256Async(inner, ct).ConfigureAwait(false);
                return (inner.Length, ImmutableCollectionsMarshal.AsImmutableArray(recomputed));
            }

            var buffer = ArrayPool<byte>.Shared.Rent(StreamBufferSize);
            try
            {
                int read;
                while ((read = await inner.ReadAsync(buffer.AsMemory(0, StreamBufferSize), ct).ConfigureAwait(false)) > 0)
                {
                    _hash.AppendData(buffer, 0, read);
                    _hashedBytes += read;
                }

                var digest = _hash.GetHashAndReset();
                return (_hashedBytes, ImmutableCollectionsMarshal.AsImmutableArray(digest));
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                _hash.Dispose();
            base.Dispose(disposing);
        }
    }

    private sealed class HashingWriteStream(Stream inner, IProgress<long>? progress) : Stream
    {
        private readonly IncrementalHash _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        public long BytesWritten { get; private set; }

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => inner.CanWrite;
        public override long Length => BytesWritten;
        public override long Position
        {
            get => BytesWritten;
            set => throw new NotSupportedException();
        }

        public override void Flush() => inner.Flush();
        public override Task FlushAsync(CancellationToken cancellationToken) => inner.FlushAsync(cancellationToken);
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count)
        {
            inner.Write(buffer, offset, count);
            if (count > 0)
            {
                _hash.AppendData(buffer, offset, count);
                BytesWritten += count;
                progress?.Report(BytesWritten);
            }
        }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            inner.Write(buffer);
            if (!buffer.IsEmpty)
            {
                _hash.AppendData(buffer);
                BytesWritten += buffer.Length;
                progress?.Report(BytesWritten);
            }
        }

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await inner.WriteAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (!buffer.IsEmpty)
            {
                _hash.AppendData(buffer.Span);
                BytesWritten += buffer.Length;
                progress?.Report(BytesWritten);
            }
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public ImmutableArray<byte> GetHash() =>
            ImmutableCollectionsMarshal.AsImmutableArray(_hash.GetHashAndReset());

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                _hash.Dispose();
            base.Dispose(disposing);
        }
    }
}

public sealed class VfsResourceWatcher : IDisposable
{
    private readonly FileSystemRegistry _fileSystems;
    private readonly ILogger<VfsResourceWatcher>? _logger;
    private readonly Lock _lock = new();
    private readonly Dictionary<ResourceUri, IFileSystemWatcherAsync> _watchers = [];
    private readonly HashSet<ResourceUri> _workspaceDirectories = [];
    private readonly HashSet<ResourceUri> _documentDirectories = [];
    private readonly HashSet<ResourceUri> _pendingDirectories = [];
    private readonly Subject<ImmutableArray<ResourceUri>> _directoriesChanged = new();
    private readonly AsyncDebouncer _flushDebouncer;
    private readonly IDisposable _connectionSub;
    private int _disposed;

    public VfsResourceWatcher(
        FileSystemRegistry fileSystems,
        ILogger<VfsResourceWatcher>? logger = null,
        TimeProvider? timeProvider = null)
    {
        _fileSystems = fileSystems;
        _logger = logger;
        _flushDebouncer = new AsyncDebouncer(
            TimeSpan.FromMilliseconds(150),
            FlushPending,
            ex => _logger?.LogWarning(ex, "Failed to flush watched directory changes."),
            timeProvider);
        _connectionSub = _fileSystems.ConnectionStateChanged.Subscribe(e => OnSchemeConnectionChanged(e.Scheme, e.State));
    }

    public Observable<ImmutableArray<ResourceUri>> DirectoriesChanged => _directoriesChanged;

    internal int ActiveWatcherCount
    {
        get
        {
            lock (_lock)
                return _watchers.Count;
        }
    }

    public void SyncDocumentDirectories(IEnumerable<ResourceUri> directories) =>
        SyncDirectoriesCore(directories, _documentDirectories, _workspaceDirectories, includeSubdirectories: false);

    public void SyncWorkspaceDirectories(IEnumerable<ResourceUri> directories) =>
        SyncDirectoriesCore(directories, _workspaceDirectories, _documentDirectories, includeSubdirectories: true);

    private void SyncDirectoriesCore(
        IEnumerable<ResourceUri> directories,
        HashSet<ResourceUri> targetSet,
        HashSet<ResourceUri> otherSet,
        bool includeSubdirectories)
    {
        if (Volatile.Read(ref _disposed) != 0)
            return;

        var desired = new HashSet<ResourceUri>(directories);
        List<IFileSystemWatcherAsync>? toDispose = null;
        List<(ResourceUri Dir, bool IncludeSubdirs)>? toStart = null;

        lock (_lock)
        {
            if (_disposed != 0)
                return;

            foreach (var previous in targetSet.ToArray())
            {
                if (!desired.Contains(previous))
                {
                    targetSet.Remove(previous);
                    if (!otherSet.Contains(previous))
                    {
                        if (_watchers.Remove(previous, out var removed))
                        {
                            toDispose ??= [];
                            toDispose.Add(removed);
                        }
                    }
                    else if (_watchers.TryGetValue(previous, out var existing))
                    {
                        existing.IncludeSubdirectories = _workspaceDirectories.Contains(previous);
                    }
                }
            }

            foreach (var dir in desired)
            {
                targetSet.Add(dir);
                if (_watchers.TryGetValue(dir, out var existing))
                {
                    if (includeSubdirectories && !existing.IncludeSubdirectories)
                        existing.IncludeSubdirectories = true;
                }
                else
                {
                    toStart ??= [];
                    toStart.Add((dir, includeSubdirectories || _workspaceDirectories.Contains(dir)));
                }
            }
        }

        if (toDispose is not null)
        {
            foreach (var w in toDispose)
                w.Dispose();
        }

        if (toStart is not null)
        {
            foreach (var (dir, includeSubdirs) in toStart)
                EnsureWatcherAsync(dir, includeSubdirs).ObserveBackground();
        }
    }

    private async Task EnsureWatcherAsync(ResourceUri directoryResource, bool includeSubdirectories)
    {
        if (Volatile.Read(ref _disposed) != 0 ||
            !_fileSystems.IsConnected(directoryResource.Scheme) ||
            _fileSystems.TryGet(directoryResource.Scheme) is not { } fs)
        {
            return;
        }

        IFileSystemWatcherAsync? watcher = null;
        try
        {
            if (!await fs.DirectoryExistsAsync(directoryResource.Path).ConfigureAwait(false) ||
                !await fs.CanWatchAsync(directoryResource.Path).ConfigureAwait(false))
            {
                return;
            }

            watcher = await fs.WatchAsync(directoryResource.Path).ConfigureAwait(false);
            watcher.IncludeSubdirectories = includeSubdirectories;
            watcher.NotifyFilter = Zio.NotifyFilters.FileName | Zio.NotifyFilters.DirectoryName | Zio.NotifyFilters.LastWrite | Zio.NotifyFilters.Size;
            watcher.Created += (_, args) => QueueDirectory(directoryResource.Scheme, args.FullPath.GetParentOrRoot());
            watcher.Changed += (_, args) => QueueDirectory(directoryResource.Scheme, args.FullPath.GetParentOrRoot());
            watcher.Deleted += (_, args) => QueueDirectory(directoryResource.Scheme, args.FullPath.GetParentOrRoot());
            watcher.Renamed += (_, args) =>
            {
                QueueDirectory(directoryResource.Scheme, args.OldFullPath.GetParentOrRoot());
                QueueDirectory(directoryResource.Scheme, args.FullPath.GetParentOrRoot());
            };
            watcher.Error += (_, args) =>
            {
                _logger?.LogDebug(args.Exception, "Watcher error for directory '{Directory}'.", directoryResource);
                QueueDirectory(directoryResource.Scheme, directoryResource.Path);
            };

            bool installed = false;
            lock (_lock)
            {
                bool stillDesired = _disposed == 0 &&
                    (_documentDirectories.Contains(directoryResource) || _workspaceDirectories.Contains(directoryResource));
                if (stillDesired && !_watchers.ContainsKey(directoryResource))
                {
                    watcher.IncludeSubdirectories = includeSubdirectories || _workspaceDirectories.Contains(directoryResource);
                    watcher.EnableRaisingEvents = true;
                    _watchers[directoryResource] = watcher;
                    installed = true;
                }
            }

            if (!installed)
                watcher.Dispose();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ObjectDisposedException)
        {
            watcher?.Dispose();
            _logger?.LogDebug(ex, "Stopped watching directory '{Directory}'.", directoryResource);
        }
    }

    private void QueueDirectory(ResourceScheme scheme, UPath parentDir)
    {
        var dirUri = new ResourceUri(scheme, parentDir);
        lock (_lock)
        {
            if (_disposed != 0)
                return;

            _pendingDirectories.Add(dirUri);
        }

        _flushDebouncer.Trigger();
    }

    private void FlushPending()
    {
        ImmutableArray<ResourceUri> batch;
        lock (_lock)
        {
            if (_disposed != 0 || _pendingDirectories.Count == 0)
                return;

            batch = [.. _pendingDirectories];
            _pendingDirectories.Clear();
        }

        if (Volatile.Read(ref _disposed) == 0)
            _directoriesChanged.OnNext(batch);
    }

    private void OnSchemeConnectionChanged(ResourceScheme scheme, FileSystemConnectionState state)
    {
        if (Volatile.Read(ref _disposed) != 0)
            return;

        List<IFileSystemWatcherAsync>? toDispose = null;
        List<(ResourceUri Dir, bool IncludeSubdirs)>? toStart = null;
        lock (_lock)
        {
            if (_disposed != 0)
                return;

            if (state.Value is FileSystemConnected)
            {
                foreach (var dir in _workspaceDirectories)
                {
                    if (dir.Scheme == scheme && !_watchers.ContainsKey(dir))
                    {
                        toStart ??= [];
                        toStart.Add((dir, true));
                    }
                }

                foreach (var dir in _documentDirectories)
                {
                    if (dir.Scheme == scheme && !_watchers.ContainsKey(dir))
                    {
                        toStart ??= [];
                        toStart.Add((dir, _workspaceDirectories.Contains(dir)));
                    }
                }
            }
            else
            {
                foreach (var (dir, watcher) in _watchers.ToArray())
                {
                    if (dir.Scheme == scheme && _watchers.Remove(dir))
                    {
                        toDispose ??= [];
                        toDispose.Add(watcher);
                    }
                }
            }
        }

        if (toDispose is not null)
        {
            foreach (var watcher in toDispose)
                watcher.Dispose();
        }

        if (toStart is not null)
        {
            foreach (var (dir, includeSubdirs) in toStart)
                EnsureWatcherAsync(dir, includeSubdirs).ObserveBackground();
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        _connectionSub.Dispose();

        IFileSystemWatcherAsync[] watchers;
        lock (_lock)
        {
            watchers = [.. _watchers.Values];
            _watchers.Clear();
            _pendingDirectories.Clear();
        }

        _flushDebouncer.Dispose();
        _directoriesChanged.OnCompleted();
        _directoriesChanged.Dispose();
        foreach (var watcher in watchers)
            watcher.Dispose();
    }
}
