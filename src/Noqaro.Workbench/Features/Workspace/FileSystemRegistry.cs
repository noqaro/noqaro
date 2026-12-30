using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using Noqaro.Extensibility;
using R3;
using Zio;
using Zio.FileSystems;

namespace Noqaro.Workbench.FileSystem;

public sealed record FileSystemProviderOption(
    ExtensionId Owner,
    Primitives.FileSystemEntry Entry);

public sealed class FileSystemRegistry : IAsyncDisposable
{
    private readonly ConcurrentDictionary<ResourceScheme, RegisteredFileSystem> _systems = new();
    private readonly Lock _providersGate = new();
    private readonly Dictionary<ResourceScheme, List<ProviderRegistration>> _providers = [];
    private readonly SemaphoreSlim _reconcileGate = new(1, 1);
    private readonly Func<ImmutableDictionary<ResourceScheme, ExtensionId>>? _preferredProvidersGetter;
    private readonly Func<ImmutableDictionary<ResourceScheme, ExtensionId>, CancellationToken, Task>? _preferredProvidersSetter;
    private readonly ILocalization? _localization;
    private ImmutableDictionary<ResourceScheme, ExtensionId> _fallbackPreferredProviders = ImmutableDictionary<ResourceScheme, ExtensionId>.Empty;
    private readonly Subject<Unit> _changed = new();
    private readonly Subject<(ResourceScheme Scheme, FileSystemConnectionState State)> _connectionStateChanged = new();
    private int _disposed;

    public FileSystemRegistry(
        bool registerBuiltIns = true,
        Func<int>? physicalMaxSearchEntries = null,
        Func<int, string>? physicalRejectedReasonFormatter = null,
        Func<ImmutableDictionary<ResourceScheme, ExtensionId>>? preferredProvidersGetter = null,
        Func<ImmutableDictionary<ResourceScheme, ExtensionId>, CancellationToken, Task>? preferredProvidersSetter = null,
        ILocalization? localization = null)
    {
        _preferredProvidersGetter = preferredProvidersGetter;
        _preferredProvidersSetter = preferredProvidersSetter;
        _localization = localization;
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
    private IEqualityComparer<ResourceUri>? _resourceComparer;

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

    public IFileSystemAsync? TryGet(ResourceScheme scheme) =>
        scheme.IsInitialized && _systems.TryGetValue(scheme, out var entry) ? entry.FileSystem : null;

    public IFileSystemAsync GetRequired(ResourceScheme scheme) =>
        TryGet(scheme) ?? throw new NotSupportedException($"No file system is registered for scheme '{scheme}'.");

    public bool TryToLocalPath(ResourceUri resource, [NotNullWhen(true)] out string? localPath)
    {
        if (TryGet(ResourceScheme.File) is not null && resource.TryToLocalPath(out localPath))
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

        await entry.ConnectGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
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
        finally
        {
            entry.ConnectGate.Release();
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
            DisposeEntryInBackground(replaced);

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

        DisposeEntryInBackground(removed);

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
                DisposeEntryInBackground(removed);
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
                .Select(static p => new FileSystemProviderOption(p.Owner, p.Entry))];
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
        Primitives.FileSystemEntry entry,
        Func<CancellationToken, Task<IFileSystemAsync>> factory,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(factory);
        if (!owner.IsInitialized)
            throw new ArgumentException("Provider owner must be initialized.", nameof(owner));
        if (!entry.Scheme.IsInitialized || entry.Scheme.IsReserved)
            throw new ArgumentException($"Resource scheme '{entry.Scheme}' cannot be registered by an extension.", nameof(entry));

        lock (_providersGate)
        {
            if (!_providers.TryGetValue(entry.Scheme, out var list))
            {
                list = [];
                _providers[entry.Scheme] = list;
            }

            list.RemoveAll(p => p.Owner == owner);
            list.Add(new ProviderRegistration(owner, entry, factory));
        }

        await ReconcileSchemeAsync(entry.Scheme, cancellationToken).ConfigureAwait(false);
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

        await _reconcileGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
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
                    DisposeEntryInBackground(removed);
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
        finally
        {
            _reconcileGate.Release();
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
        TryGet(scheme) is ReadOnlyFileSystemAsync;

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
        {
            results.AddRange(favs.GetFavorites());
        }
        else if (scheme == ResourceScheme.File)
        {
            AddPhysicalFavorites(results);
        }
        else
        {
            results.Add(new FileSystemFavorite(UPath.Root, "/", IntellijIcons.Nodes.Folder));
        }
    }

    private string LocalizePlace(LocalizationKey key, string fallback) =>
        _localization is not null ? _localization[key] : fallback;

    private void AddPhysicalFavorites(List<FileSystemFavorite> results)
    {
        TryAddPhysicalFolder(Environment.SpecialFolder.UserProfile, LocalizePlace(L10n.PathPickerPlaceHome, "Home"), IntellijIcons.General.Home, results);
        TryAddPhysicalFolder(Environment.SpecialFolder.DesktopDirectory, LocalizePlace(L10n.PathPickerPlaceDesktop, "Desktop"), IntellijIcons.Nodes.Desktop, results);
        TryAddPhysicalFolder(Environment.SpecialFolder.MyDocuments, LocalizePlace(L10n.PathPickerPlaceDocuments, "Documents"), IntellijIcons.Nodes.Folder, results);
        TryAddPhysicalFolder(Environment.SpecialFolder.MyPictures, LocalizePlace(L10n.PathPickerPlacePictures, "Pictures"), IntellijIcons.FileTypes.Image, results);

        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(userProfile))
            TryAddPhysicalPath(Path.Combine(userProfile, "Downloads"), LocalizePlace(L10n.PathPickerPlaceDownloads, "Downloads"), IntellijIcons.General.Download, results);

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
        else
        {
            if (!results.Any(f => f.Path == UPath.Root))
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
        _reconcileGate.Dispose();
    }

    private sealed record ProviderRegistration(
        ExtensionId Owner,
        Primitives.FileSystemEntry Entry,
        Func<CancellationToken, Task<IFileSystemAsync>> Factory);

    private static void DisposeEntryInBackground(RegisteredFileSystem entry)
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
        public SemaphoreSlim ConnectGate { get; } = new(1, 1);
        public IDisposable? StateSubscription { get; set; }
        public bool SilentConnectAttempted { get; set; }

        public async ValueTask DisposeAsync()
        {
            StateSubscription?.Dispose();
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
