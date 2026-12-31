using System.Collections.Immutable;
using System.Text;
using Noqaro.Extensibility;
using Zio;
using Zio.FileSystems;

namespace Noqaro.Kernel;

public static class AppHomeLayout
{
    public const string ConfigZone = "config";
    public const string ExtensionsZone = "extensions";
    public const string DataZone = "data";
    public const string StateZone = "state";
    public const string LogsZone = "logs";
    public const string CacheZone = "cache";

    public static ImmutableArray<string> AllZones { get; } =
    [
        ConfigZone,
        ExtensionsZone,
        DataZone,
        StateZone,
        LogsZone,
        CacheZone
    ];

    public const string SettingsFileName = "settings.json";
    public const string ExtensionsSubdirectory = "extensions";
    public const string WorkspacesSubdirectory = "workspaces";
    public const string ExtensionCatalogFileName = "catalog.json";
    public const string RegistryLockFileName = "catalog.lock";
    public const string PermissionsFileName = "permissions.json";
    public const string AccountGrantsFileName = "account-grants.json";
}

public sealed class AppHome : IAsyncDisposable
{
    private readonly bool _isPhysical;

    public AppHome(string physicalRootPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(physicalRootPath);
        PhysicalRoot = Path.GetFullPath(physicalRootPath);
        Directory.CreateDirectory(PhysicalRoot);

        foreach (var zone in AppHomeLayout.AllZones)
            Directory.CreateDirectory(Path.Combine(PhysicalRoot, zone));

        _isPhysical = true;
        RootFileSystem = new SubFileSystemAsync(new PhysicalFileSystemAsync(), ResourceUri.FromLocalPath(PhysicalRoot).Path, owned: true);
        RootPath = UPath.Root;

        Config = CreateZone(AppHomeLayout.ConfigZone);
        Extensions = CreateZone(AppHomeLayout.ExtensionsZone);
        Data = CreateZone(AppHomeLayout.DataZone);
        State = CreateZone(AppHomeLayout.StateZone);
        Logs = CreateZone(AppHomeLayout.LogsZone);
        Cache = CreateZone(AppHomeLayout.CacheZone);
    }

    private AppHome(IFileSystemAsync rootFileSystem, UPath rootPath, string? physicalRootPath)
    {
        RootFileSystem = rootFileSystem;
        RootPath = rootPath;
        PhysicalRoot = physicalRootPath;

        Config = CreateZone(AppHomeLayout.ConfigZone);
        Extensions = CreateZone(AppHomeLayout.ExtensionsZone);
        Data = CreateZone(AppHomeLayout.DataZone);
        State = CreateZone(AppHomeLayout.StateZone);
        Logs = CreateZone(AppHomeLayout.LogsZone);
        Cache = CreateZone(AppHomeLayout.CacheZone);
    }

    public static async Task<AppHome> CreateAsync(
        IFileSystemAsync rootFileSystem,
        UPath rootPath,
        string? physicalRootPath = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(rootFileSystem);
        if (rootPath.IsNull || !rootPath.IsAbsolute)
            throw new ArgumentException($"Expected an absolute UPath, got '{rootPath}'.", nameof(rootPath));

        foreach (var zone in AppHomeLayout.AllZones)
        {
            var zonePath = rootPath / zone;
            if (!await rootFileSystem.DirectoryExistsAsync(zonePath, ct).ConfigureAwait(false))
                await rootFileSystem.CreateDirectoryAsync(zonePath, ct).ConfigureAwait(false);
        }

        return new AppHome(rootFileSystem, rootPath, physicalRootPath);
    }

    public IFileSystemAsync RootFileSystem { get; }
    public UPath RootPath { get; }
    public string? PhysicalRoot { get; }

    public IFileSystemAsync Config { get; }
    public IFileSystemAsync Extensions { get; }
    public IFileSystemAsync Data { get; }
    public IFileSystemAsync State { get; }
    public IFileSystemAsync Logs { get; }
    public IFileSystemAsync Cache { get; }

    public static string ResolveRootPath(ProductIdentity product)
    {
        ArgumentNullException.ThrowIfNull(product);
        if (Environment.GetEnvironmentVariable(product.HomeEnvironmentVariable) is { Length: > 0 } envRoot)
            return Path.GetFullPath(envRoot);

        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            product.AppDataDirectoryName);
    }

    public async Task<IExtensionStorage> GetExtensionStorageAsync(ExtensionId id, CancellationToken ct = default)
    {
        var extRelPath = UPath.Root / AppHomeLayout.ExtensionsSubdirectory / id.Value;
        await Data.CreateDirectoryAsync(extRelPath, ct).ConfigureAwait(false);
        await Cache.CreateDirectoryAsync(extRelPath, ct).ConfigureAwait(false);
        return new ExtensionStoragePartition(
            new SubFileSystemAsync(Data, extRelPath, owned: false),
            GetZoneResourceUri(AppHomeLayout.DataZone, extRelPath),
            new SubFileSystemAsync(Cache, extRelPath, owned: false),
            GetZoneResourceUri(AppHomeLayout.CacheZone, extRelPath));
    }

    public IExtensionStorage GetWorkspaceExtensionStorage(WorkspaceId workspaceId, ExtensionId extensionId)
    {
        var extWsRelPath = WorkspaceExtensionPath(workspaceId, extensionId);
        return new ExtensionStoragePartition(
            new SubFileSystemAsync(Data, extWsRelPath, owned: false),
            GetZoneResourceUri(AppHomeLayout.DataZone, extWsRelPath),
            new SubFileSystemAsync(Cache, extWsRelPath, owned: false),
            GetZoneResourceUri(AppHomeLayout.CacheZone, extWsRelPath));
    }

    public async Task EnsureWorkspaceExtensionStorageAsync(WorkspaceId workspaceId, ExtensionId extensionId, CancellationToken ct = default)
    {
        var extWsRelPath = WorkspaceExtensionPath(workspaceId, extensionId);
        await Data.CreateDirectoryAsync(extWsRelPath, ct).ConfigureAwait(false);
        await Cache.CreateDirectoryAsync(extWsRelPath, ct).ConfigureAwait(false);
    }

    private static UPath WorkspaceExtensionPath(WorkspaceId workspaceId, ExtensionId extensionId) =>
        UPath.Root / AppHomeLayout.WorkspacesSubdirectory / workspaceId.Value.ToString("D") / extensionId.Value;

    public async Task PurgeWorkspaceExtensionStorageAsync(WorkspaceId workspaceId, CancellationToken ct = default)
    {
        var wsSegment = workspaceId.Value.ToString("D");
        await PurgeWorkspaceDirectoryInZoneAsync(Data, wsSegment, ct).ConfigureAwait(false);
        await PurgeWorkspaceDirectoryInZoneAsync(Cache, wsSegment, ct).ConfigureAwait(false);
    }

    private static async Task PurgeWorkspaceDirectoryInZoneAsync(IFileSystemAsync zoneFs, string wsSegment, CancellationToken ct)
    {
        var workspacesRoot = UPath.Root / AppHomeLayout.WorkspacesSubdirectory;
        await DeleteIfExistsAsync(zoneFs, workspacesRoot / wsSegment, recursive: true, ct).ConfigureAwait(false);
        if (await zoneFs.DirectoryExistsAsync(workspacesRoot, ct).ConfigureAwait(false) &&
            !await zoneFs.EnumerateItemsAsync(workspacesRoot, SearchOption.TopDirectoryOnly, cancellationToken: ct)
                .AnyAsync(ct).ConfigureAwait(false))
        {
            await zoneFs.DeleteDirectoryAsync(workspacesRoot, isRecursive: true, ct).ConfigureAwait(false);
        }
    }

    public string? GetExtensionDataPhysicalDirectory(ExtensionId id) =>
        PhysicalRoot is null
            ? null
            : Path.Combine(PhysicalRoot, AppHomeLayout.DataZone, AppHomeLayout.ExtensionsSubdirectory, id.Value);

    public string? ToPhysicalPath(string zoneName, UPath relativeZonePath)
    {
        if (PhysicalRoot is null)
            return null;

        if (relativeZonePath.IsNull || relativeZonePath.IsEmpty || relativeZonePath == UPath.Root)
            return Path.Combine(PhysicalRoot, zoneName);

        var trimmed = relativeZonePath.ToRelativePath().FullName.Replace('/', Path.DirectorySeparatorChar);
        return Path.Combine(PhysicalRoot, zoneName, trimmed);
    }

    public UPath GetZoneResourcePath(string zoneName, UPath child = default)
    {
        var basePath = RootPath / zoneName;
        if (child.IsNull || child.IsEmpty || child == UPath.Root)
            return basePath;

        return basePath / child.ToRelativePath();
    }

    public ResourceUri GetZoneResourceUri(string zoneName, UPath child = default)
    {
        if (_isPhysical && ToPhysicalPath(zoneName, child) is { } physical)
            return ResourceUri.FromLocalPath(physical);

        return new ResourceUri(ResourceScheme.File, GetZoneResourcePath(zoneName, child));
    }

    public static async Task WriteTextAtomicallyAsync(
        IFileSystemAsync fs,
        UPath path,
        string content,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        await WriteAtomicallyAsync(
            fs,
            path,
            async (stream, token) =>
            {
                await using var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), leaveOpen: true);
                await writer.WriteAsync(content.AsMemory(), token).ConfigureAwait(false);
                await writer.FlushAsync(token).ConfigureAwait(false);
            },
            ct).ConfigureAwait(false);
    }

    public static Task WriteBytesAtomicallyAsync(
        IFileSystemAsync fs,
        UPath path,
        ReadOnlyMemory<byte> bytes,
        CancellationToken ct = default) =>
        WriteAtomicallyAsync(fs, path, (stream, token) => stream.WriteAsync(bytes, token).AsTask(), ct);

    private static async Task WriteAtomicallyAsync(
        IFileSystemAsync fs,
        UPath path,
        Func<Stream, CancellationToken, Task> write,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(fs);
        if (!path.IsAbsolute)
            path = UPath.Root / path;

        var parent = path.GetParentOrRoot();
        if (parent != UPath.Root && !await fs.DirectoryExistsAsync(parent, ct).ConfigureAwait(false))
            await fs.CreateDirectoryAsync(parent, ct).ConfigureAwait(false);

        var tempPath = parent / $".tmp_{Guid.NewGuid():N}_{path.GetName()}";
        try
        {
            await using (var stream = await fs.OpenFileAsync(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, ct).ConfigureAwait(false))
            {
                await write(stream, ct).ConfigureAwait(false);
                await stream.FlushAsync(ct).ConfigureAwait(false);
            }

            if (await fs.FileExistsAsync(path, ct).ConfigureAwait(false))
            {
                var backupPath = parent / $".bak_{Guid.NewGuid():N}_{path.GetName()}";
                await fs.ReplaceFileAsync(tempPath, path, backupPath, ignoreMetadataErrors: true, ct).ConfigureAwait(false);
                if (await fs.FileExistsAsync(backupPath, ct).ConfigureAwait(false))
                    await fs.DeleteFileAsync(backupPath, ct).ConfigureAwait(false);
            }
            else
            {
                await fs.MoveFileAsync(tempPath, path, ct).ConfigureAwait(false);
            }
        }
        catch
        {
            try
            {
                if (await fs.FileExistsAsync(tempPath, CancellationToken.None).ConfigureAwait(false))
                    await fs.DeleteFileAsync(tempPath, CancellationToken.None).ConfigureAwait(false);
            }
            catch
            {
            }

            throw;
        }
    }

    public static async Task<byte[]> ReadBytesAsync(
        IFileSystemAsync fs,
        UPath path,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(fs);
        if (!path.IsAbsolute)
            path = UPath.Root / path;

        await using var stream = await fs.OpenFileAsync(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, ct).ConfigureAwait(false);
        using var ms = new MemoryStream();
        await stream.CopyToAsync(ms, ct).ConfigureAwait(false);
        return ms.ToArray();
    }

    public static async Task<string?> ReadTextIfExistsAsync(
        IFileSystemAsync fs,
        UPath path,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(fs);
        if (!path.IsAbsolute)
            path = UPath.Root / path;

        if (!await fs.FileExistsAsync(path, ct).ConfigureAwait(false))
            return null;

        await using var stream = await fs.OpenFileAsync(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, ct).ConfigureAwait(false);
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return await reader.ReadToEndAsync(ct).ConfigureAwait(false);
    }

    public static async Task DeleteIfExistsAsync(
        IFileSystemAsync fs,
        UPath path,
        bool recursive = true,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(fs);
        if (!path.IsAbsolute)
            path = UPath.Root / path;

        if (await fs.FileExistsAsync(path, ct).ConfigureAwait(false))
            await fs.DeleteFileAsync(path, ct).ConfigureAwait(false);
        else if (await fs.DirectoryExistsAsync(path, ct).ConfigureAwait(false))
            await fs.DeleteDirectoryAsync(path, recursive, ct).ConfigureAwait(false);
    }

    private SubFileSystemAsync CreateZone(string name) =>
        new(RootFileSystem, RootPath / name, owned: false);

    public async ValueTask DisposeAsync()
    {
        await Config.DisposeAsync().ConfigureAwait(false);
        await Extensions.DisposeAsync().ConfigureAwait(false);
        await Data.DisposeAsync().ConfigureAwait(false);
        await State.DisposeAsync().ConfigureAwait(false);
        await Logs.DisposeAsync().ConfigureAwait(false);
        await Cache.DisposeAsync().ConfigureAwait(false);
        await RootFileSystem.DisposeAsync().ConfigureAwait(false);
    }

    private sealed class ExtensionStoragePartition(
        IFileSystemAsync data,
        ResourceUri dataUri,
        IFileSystemAsync cache,
        ResourceUri cacheUri) : IExtensionStorage, IAsyncDisposable
    {
        public IFileSystemAsync Data => data;
        public ResourceUri DataUri => dataUri;
        public IFileSystemAsync Cache => cache;
        public ResourceUri CacheUri => cacheUri;

        public async ValueTask DisposeAsync()
        {
            await data.DisposeAsync().ConfigureAwait(false);
            await cache.DisposeAsync().ConfigureAwait(false);
        }
    }
}
