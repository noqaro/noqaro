using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using Noqaro.Extensibility;
using Noqaro.Kernel.Extensibility;
using R3;
using Zio;
using Zio.FileSystems;

namespace Noqaro.Kernel.FileSystem;

public sealed record FileSystemProviderOption(
    ExtensionId Owner,
    FileSystemDescriptor Descriptor);

public sealed record FavoritePlaceLabels(
    string Home = "Home",
    string Desktop = "Desktop",
    string Documents = "Documents",
    string Pictures = "Pictures",
    string Downloads = "Downloads")
{
    public static FavoritePlaceLabels Default { get; } = new();
}

public sealed class FileSystemRegistry : IAsyncDisposable
{
    private readonly ConcurrentDictionary<ResourceScheme, RegisteredFileSystem> _systems = new();
    private readonly Lock _providersGate = new();
    private readonly Dictionary<ResourceScheme, List<ProviderRegistration>> _providers = [];
    private readonly AsyncLock _reconcileLock = new();
    private readonly Func<ImmutableDictionary<ResourceScheme, ExtensionId>>? _preferredProvidersGetter;
    private readonly Func<ImmutableDictionary<ResourceScheme, ExtensionId>, CancellationToken, Task>? _preferredProvidersSetter;
    private readonly Func<FavoritePlaceLabels>? _placeLabelsProvider;
    private ImmutableDictionary<ResourceScheme, ExtensionId> _fallbackPreferredProviders = ImmutableDictionary<ResourceScheme, ExtensionId>.Empty;
    private readonly Subject<Unit> _changed = new();
    private readonly Subject<(ResourceScheme Scheme, FileSystemConnectionState State)> _connectionStateChanged = new();
    private IEqualityComparer<ResourceUri>? _resourceComparer;
    private int _disposed;

    public FileSystemRegistry(
        bool registerBuiltIns = true,
        Func<int>? physicalMaxSearchEntries = null,
        Func<int, string>? physicalRejectedReasonFormatter = null,
        Func<ImmutableDictionary<ResourceScheme, ExtensionId>>? preferredProvidersGetter = null,
        Func<ImmutableDictionary<ResourceScheme, ExtensionId>, CancellationToken, Task>? preferredProvidersSetter = null,
        Func<FavoritePlaceLabels>? placeLabelsProvider = null)
    {
        _preferredProvidersGetter = preferredProvidersGetter;
        _preferredProvidersSetter = preferredProvidersSetter;
        _placeLabelsProvider = placeLabelsProvider;
        if (registerBuiltIns)
        {
            var physical = new SearchablePhysicalFileSystem(
                physicalMaxSearchEntries,
                physicalRejectedReasonFormatter);
            RegisterCore(ResourceScheme.File, physical, owner: null, notify: false);
        }
    }

    public Observable<Unit> Changed => _changed;

    public Observable<(ResourceScheme Scheme, FileSystemConnectionState State)> ConnectionStateChanged => _connectionStateChanged;

    public IEqualityComparer<ResourceUri> ResourceComparer => _resourceComparer ??= new RegistryResourceUriComparer(this);

    public bool AreSameResource(ResourceUri left, ResourceUri right) => ResourceComparer.Equals(left, right);

    private sealed class RegistryResourceUriComparer(FileSystemRegistry registry) : IEqualityComparer<ResourceUri>
    {
        public bool Equals(ResourceUri x, ResourceUri y)
        {
            if (x.Scheme != y.Scheme)
                return false;

            var comparison = registry.IsCaseSensitive(x.Scheme) ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
            return string.Equals(x.Path.FullName, y.Path.FullName, comparison);
        }

        public int GetHashCode(ResourceUri obj)
        {
            var comparer = registry.IsCaseSensitive(obj.Scheme) ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;
            return HashCode.Combine(obj.Scheme, comparer.GetHashCode(obj.Path.FullName));
        }
    }

    public IFileSystemAsync? Find(ResourceScheme scheme) =>
        scheme.IsInitialized && _systems.TryGetValue(scheme, out var entry) ? entry.FileSystem : null;

    public IFileSystemAsync GetRequired(ResourceScheme scheme) =>
        Find(scheme) ?? throw new NotSupportedException($"No file system is registered for scheme '{scheme}'.");

    public bool TryToLocalPath(ResourceUri resource, [NotNullWhen(true)] out string? localPath)
    {
        if (Find(ResourceScheme.File) is not null && resource.TryToLocalPath(out localPath))
            return true;

        localPath = null;
        return false;
    }

    public ResourceUri FromLocalPath(string localPath)
    {
        _ = GetRequired(ResourceScheme.File);
        return ResourceUri.FromLocalPath(localPath);
    }

    public bool TryGetConnectionState(ResourceScheme scheme, out FileSystemConnectionState state)
    {
        if (scheme.IsInitialized && _systems.TryGetValue(scheme, out var entry))
        {
            state = entry.Connection.State.CurrentValue;
            return true;
        }

        state = default;
        return false;
    }

    public bool IsConnected(ResourceScheme scheme) =>
        TryGetConnectionState(scheme, out var state) && state.Value is FileSystemConnected;

    public bool NeedsSilentConnect(ResourceScheme scheme) =>
        scheme.IsInitialized &&
        _systems.TryGetValue(scheme, out var entry) &&
        !entry.SilentConnectAttempted &&
        entry.Connection.State.CurrentValue.Value is FileSystemDisconnected { RequiresInteraction: false };

    public async Task<FileSystemConnectResult> ConnectAsync(
        ResourceScheme scheme,
        FileSystemConnectMode mode,
        CancellationToken cancellationToken = default)
    {
        if (!scheme.IsInitialized || !_systems.TryGetValue(scheme, out var entry))
            return new FileSystemDisconnected($"No file system is registered for scheme '{scheme}'.");

        if (entry.Connection.State.CurrentValue.Value is FileSystemConnected)
            return FileSystemConnected.Instance;

        using (await entry.ConnectLock.AcquireAsync(cancellationToken).ConfigureAwait(false))
        {
            var current = entry.Connection.State.CurrentValue;
            if (current.Value is FileSystemConnected)
                return FileSystemConnected.Instance;

            if (mode == FileSystemConnectMode.Silent)
            {
                if (entry.SilentConnectAttempted ||
                    current.Value is FileSystemDisconnected { RequiresInteraction: true })
                {
                    return current.Value is FileSystemDisconnected existing
                        ? existing
                        : new FileSystemDisconnected();
                }

                entry.SilentConnectAttempted = true;
            }

            return await entry.Connection.ConnectAsync(mode, cancellationToken).ConfigureAwait(false);
        }
    }

    public bool Register(ResourceScheme scheme, IFileSystemAsync fileSystem, ExtensionId? owner = null, bool? isCaseSensitive = null)
    {
        ArgumentNullException.ThrowIfNull(fileSystem);
        if (!scheme.IsInitialized)
            throw new ArgumentException("ResourceScheme must be initialized.", nameof(scheme));

        return RegisterCore(scheme, fileSystem, owner, notify: true, isCaseSensitive);
    }

    private bool RegisterCore(ResourceScheme scheme, IFileSystemAsync fileSystem, ExtensionId? owner, bool notify, bool? isCaseSensitive = null)
    {
        var connection = fileSystem as IFileSystemConnection ?? AlwaysConnectedAdapter.Instance;
        var next = new RegisteredFileSystem
        {
            Scheme = scheme,
            FileSystem = fileSystem,
            Connection = connection,
            Owner = owner,
            IsCaseSensitive = isCaseSensitive ?? DetectCaseSensitivity(fileSystem),
        };

        next.StateSubscription = connection.State.Skip(1).Subscribe(state =>
        {
            if (Volatile.Read(ref _disposed) != 0)
                return;

            _connectionStateChanged.OnNext((scheme, state));
            _changed.OnNext(Unit.Default);
        });

        var added = true;
        RegisteredFileSystem? replaced = null;
        _systems.AddOrUpdate(
            scheme,
            next,
            (_, previous) =>
            {
                added = false;
                replaced = previous;
                return next;
            });

        if (replaced is not null)
            DisposeEntrySafely(replaced);

        if (notify && Volatile.Read(ref _disposed) == 0)
        {
            _connectionStateChanged.OnNext((scheme, connection.State.CurrentValue));
            _changed.OnNext(Unit.Default);
        }

        return added;
    }

    public bool Unregister(ResourceScheme scheme)
    {
        if (!scheme.IsInitialized || scheme == ResourceScheme.File)
            return false;

        if (!_systems.TryRemove(scheme, out var removed))
            return false;

        DisposeEntrySafely(removed);

        if (Volatile.Read(ref _disposed) == 0)
            _changed.OnNext(Unit.Default);

        return true;
    }

    public int UnregisterOwner(ExtensionId owner)
    {
        if (!owner.IsInitialized)
            return 0;

        var affectedSchemes = new HashSet<ResourceScheme>();
        lock (_providersGate)
        {
            foreach (var (scheme, list) in _providers)
            {
                if (list.RemoveAll(p => p.Owner == owner) > 0)
                    affectedSchemes.Add(scheme);
            }

            foreach (var emptyScheme in _providers.Where(static kv => kv.Value.Count == 0).Select(static kv => kv.Key).ToArray())
                _providers.Remove(emptyScheme);
        }

        var removedCount = 0;
        foreach (var (scheme, entry) in _systems)
        {
            if (entry.Owner != owner || scheme == ResourceScheme.File)
                continue;

            if (_systems.TryRemove(scheme, out var removed))
            {
                removedCount++;
                DisposeEntrySafely(removed);
            }
        }

        if ((removedCount > 0 || affectedSchemes.Count > 0) && Volatile.Read(ref _disposed) == 0)
            _changed.OnNext(Unit.Default);

        return removedCount;
    }

    public ImmutableArray<ResourceScheme> GetProviderSchemes()
    {
        lock (_providersGate)
        {
            return [.. _providers
                .Where(static kv => kv.Value.Count > 0)
                .Select(static kv => kv.Key)
                .OrderBy(static s => s.Value, StringComparer.Ordinal)];
        }
    }

    public ImmutableArray<FileSystemProviderOption> GetProviders(ResourceScheme scheme)
    {
        if (!scheme.IsInitialized)
            return [];

        lock (_providersGate)
        {
            if (!_providers.TryGetValue(scheme, out var list) || list.Count == 0)
                return [];

            return [.. list
                .OrderBy(static p => p.Owner.Value, StringComparer.Ordinal)
                .Select(static p => new FileSystemProviderOption(p.Owner, p.Descriptor))];
        }
    }

    public bool IsAmbiguous(ResourceScheme scheme)
    {
        if (!scheme.IsInitialized || scheme.IsReserved)
            return false;

        var providers = GetProviders(scheme);
        if (providers.Length < 2)
            return false;

        var preferred = GetPreferredProviders();
        return !preferred.TryGetValue(scheme, out var chosen) ||
               !providers.Any(p => p.Owner == chosen);
    }

    public ExtensionId? GetActiveProviderOwner(ResourceScheme scheme) =>
        scheme.IsInitialized && _systems.TryGetValue(scheme, out var entry) ? entry.Owner : null;

    public async Task RegisterProviderAsync(
        ExtensionId owner,
        FileSystemDescriptor descriptor,
        Func<CancellationToken, Task<IFileSystemAsync>> factory,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        ArgumentNullException.ThrowIfNull(factory);
        if (!owner.IsInitialized)
            throw new ArgumentException("Provider owner must be initialized.", nameof(owner));
        if (!descriptor.Scheme.IsInitialized || descriptor.Scheme.IsReserved)
            throw new ArgumentException($"Resource scheme '{descriptor.Scheme}' cannot be registered by an extension.", nameof(descriptor));

        lock (_providersGate)
        {
            if (!_providers.TryGetValue(descriptor.Scheme, out var list))
            {
                list = [];
                _providers[descriptor.Scheme] = list;
            }

            list.RemoveAll(p => p.Owner == owner);
            list.Add(new ProviderRegistration(owner, descriptor, factory));
        }

        await ReconcileSchemeAsync(descriptor.Scheme, cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> SelectProviderAsync(
        ResourceScheme scheme,
        ExtensionId owner,
        CancellationToken cancellationToken = default)
    {
        if (!scheme.IsInitialized || !owner.IsInitialized)
            return false;

        var providers = GetProviders(scheme);
        if (!providers.Any(p => p.Owner == owner))
            return false;

        var current = GetPreferredProviders();
        var updated = current.SetItem(scheme, owner);
        if (_preferredProvidersSetter is not null)
            await _preferredProvidersSetter(updated, cancellationToken).ConfigureAwait(false);
        else
            _fallbackPreferredProviders = updated;

        await ReconcileSchemeAsync(scheme, cancellationToken).ConfigureAwait(false);
        return _systems.TryGetValue(scheme, out var active) && active.Owner == owner;
    }

    public async Task ReconcileSchemeAsync(ResourceScheme scheme, CancellationToken cancellationToken = default)
    {
        if (!scheme.IsInitialized || scheme.IsReserved || Volatile.Read(ref _disposed) != 0)
            return;

        using (await _reconcileLock.AcquireAsync(cancellationToken).ConfigureAwait(false))
        {
            ProviderRegistration[] snapshot;
            lock (_providersGate)
            {
                snapshot = _providers.TryGetValue(scheme, out var list)
                    ? [.. list.OrderBy(static p => p.Owner.Value, StringComparer.Ordinal)]
                    : [];
            }

            ProviderRegistration? winner = null;
            if (snapshot.Length == 1)
            {
                winner = snapshot[0];
            }
            else if (snapshot.Length >= 2)
            {
                var preferred = GetPreferredProviders();
                if (preferred.TryGetValue(scheme, out var chosen))
                    winner = snapshot.FirstOrDefault(p => p.Owner == chosen);
            }

            if (winner is null)
            {
                if (_systems.TryRemove(scheme, out var removed))
                {
                    DisposeEntrySafely(removed);
                    if (Volatile.Read(ref _disposed) == 0)
                        _changed.OnNext(Unit.Default);
                }

                return;
            }

            if (_systems.TryGetValue(scheme, out var existing) && existing.Owner == winner.Owner)
                return;

            var fs = await winner.Factory(cancellationToken).ConfigureAwait(false);
            RegisterCore(scheme, fs, winner.Owner, notify: true);
        }
    }

    private ImmutableDictionary<ResourceScheme, ExtensionId> GetPreferredProviders()
    {
        if (_preferredProvidersGetter is null)
            return _fallbackPreferredProviders;

        try
        {
            return _preferredProvidersGetter() ?? ImmutableDictionary<ResourceScheme, ExtensionId>.Empty;
        }
        catch
        {
            return _fallbackPreferredProviders;
        }
    }

    public ImmutableArray<ResourceScheme> GetSchemes() =>
        [.. _systems.Keys.OrderBy(s => s.Value, StringComparer.Ordinal)];

    public bool IsCaseSensitive(ResourceScheme scheme) =>
        scheme.IsInitialized && _systems.TryGetValue(scheme, out var entry)
            ? entry.IsCaseSensitive
            : OperatingSystem.IsLinux();

    private static bool DetectCaseSensitivity(IFileSystemAsync fs)
    {
        while (fs is ComposeFileSystemAsync { Fallback: { } inner })
            fs = inner;

        return fs switch
        {
            MemoryFileSystemAsync => true,
            PhysicalFileSystemAsync => OperatingSystem.IsLinux(),
            _ => OperatingSystem.IsLinux()
        };
    }

    public bool IsReadOnly(ResourceScheme scheme) =>
        Find(scheme) is ReadOnlyFileSystemAsync;

    public IReadOnlyList<FileSystemFavorite> GetFavorites()
    {
        var results = new List<FileSystemFavorite>();
        foreach (var (scheme, entry) in _systems.OrderBy(kv => kv.Key.Value, StringComparer.Ordinal))
        {
            if (entry.Connection.State.CurrentValue.Value is FileSystemConnected)
                AppendFavorites(scheme, entry.FileSystem, results);
        }
        return results;
    }

    public IReadOnlyList<FileSystemFavorite> GetFavorites(ResourceScheme scheme)
    {
        if (!_systems.TryGetValue(scheme, out var entry) ||
            entry.Connection.State.CurrentValue.Value is not FileSystemConnected)
        {
            return [];
        }

        var results = new List<FileSystemFavorite>();
        AppendFavorites(scheme, entry.FileSystem, results);
        return results;
    }

    private void AppendFavorites(ResourceScheme scheme, IFileSystemAsync fs, List<FileSystemFavorite> results)
    {
        if (fs is IFileSystemFavorites favs)
            results.AddRange(favs.GetFavorites());
        else if (scheme == ResourceScheme.File)
            AddPhysicalFavorites(results);
        else
            results.Add(new FileSystemFavorite(UPath.Root, "/", IntellijIcons.Nodes.Folder));
    }

    private void AddPhysicalFavorites(List<FileSystemFavorite> results)
    {
        var labels = _placeLabelsProvider?.Invoke() ?? FavoritePlaceLabels.Default;
        TryAddPhysicalFolder(Environment.SpecialFolder.UserProfile, labels.Home, IntellijIcons.General.Home, results);
        TryAddPhysicalFolder(Environment.SpecialFolder.DesktopDirectory, labels.Desktop, IntellijIcons.Nodes.Desktop, results);
        TryAddPhysicalFolder(Environment.SpecialFolder.MyDocuments, labels.Documents, IntellijIcons.Nodes.Folder, results);
        TryAddPhysicalFolder(Environment.SpecialFolder.MyPictures, labels.Pictures, IntellijIcons.FileTypes.Image, results);

        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(userProfile))
            TryAddPhysicalPath(Path.Combine(userProfile, "Downloads"), labels.Downloads, IntellijIcons.General.Download, results);

        if (OperatingSystem.IsWindows())
        {
            foreach (var drive in DriveInfo.GetDrives())
            {
                if (!drive.IsReady)
                    continue;

                try
                {
                    var upath = ResourceUri.FromLocalPath(drive.Name).Path;
                    if (!results.Any(f => f.Path == upath))
                        results.Add(new FileSystemFavorite(upath, upath.FullName, IntellijIcons.Nodes.Folder));
                }
                catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
                {
                }
            }
        }
        else if (!results.Any(f => f.Path == UPath.Root))
        {
            results.Add(new FileSystemFavorite(UPath.Root, "/", IntellijIcons.Nodes.Folder));
        }
    }

    private static void TryAddPhysicalFolder(
        Environment.SpecialFolder folder,
        string displayName,
        IconSource icon,
        List<FileSystemFavorite> results) =>
        TryAddPhysicalPath(Environment.GetFolderPath(folder), displayName, icon, results);

    private static void TryAddPhysicalPath(
        string? path,
        string displayName,
        IconSource icon,
        List<FileSystemFavorite> results)
    {
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
            return;

        try
        {
            var upath = ResourceUri.FromLocalPath(path).Path;
            if (!results.Any(f => f.Path == upath))
                results.Add(new FileSystemFavorite(upath, displayName, icon));
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        _connectionStateChanged.OnCompleted();
        _connectionStateChanged.Dispose();
        _changed.OnCompleted();
        _changed.Dispose();

        foreach (var (_, entry) in _systems)
            await entry.DisposeAsync().ConfigureAwait(false);
        _systems.Clear();
        lock (_providersGate)
            _providers.Clear();
        _reconcileLock.Dispose();
    }

    private sealed record ProviderRegistration(
        ExtensionId Owner,
        FileSystemDescriptor Descriptor,
        Func<CancellationToken, Task<IFileSystemAsync>> Factory);

    private static void DisposeEntrySafely(RegisteredFileSystem entry)
    {
        var task = entry.DisposeAsync();
        if (!task.IsCompletedSuccessfully)
            _ = task.AsTask().ContinueWith(static t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
    }

    private sealed class RegisteredFileSystem : IAsyncDisposable
    {
        public required ResourceScheme Scheme { get; init; }
        public required IFileSystemAsync FileSystem { get; init; }
        public required IFileSystemConnection Connection { get; init; }
        public required ExtensionId? Owner { get; init; }
        public required bool IsCaseSensitive { get; init; }
        public AsyncLock ConnectLock { get; } = new();
        public IDisposable? StateSubscription { get; set; }
        public bool SilentConnectAttempted { get; set; }

        public async ValueTask DisposeAsync()
        {
            StateSubscription?.Dispose();
            ConnectLock.Dispose();
            await FileSystem.DisposeAsync().ConfigureAwait(false);
        }
    }

    private sealed class AlwaysConnectedAdapter : IFileSystemConnection
    {
        private static readonly Task<FileSystemConnectResult> Completed =
            Task.FromResult<FileSystemConnectResult>(FileSystemConnected.Instance);

        public static AlwaysConnectedAdapter Instance { get; } = new();

        public ReadOnlyReactiveProperty<FileSystemConnectionState> State { get; } = new AlwaysConnectedProperty();

        public Task<FileSystemConnectResult> ConnectAsync(
            FileSystemConnectMode mode,
            CancellationToken cancellationToken = default) =>
            Completed;

        private sealed class AlwaysConnectedProperty : ReadOnlyReactiveProperty<FileSystemConnectionState>
        {
            public override FileSystemConnectionState CurrentValue => FileSystemConnected.Instance;

            protected override IDisposable SubscribeCore(Observer<FileSystemConnectionState> observer)
            {
                observer.OnNext(FileSystemConnected.Instance);
                return Disposable.Empty;
            }

            public override void Dispose()
            {
            }
        }
    }
}
