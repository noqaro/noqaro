using System.Collections.Immutable;
using Microsoft.Extensions.Logging.Abstractions;
using Noqaro.Workbench.Workspace;
using Noqaro.Extensibility;
using Noqaro.Workbench.FileSystem;
using Noqaro.Workbench.Primitives;
using Noqaro.Workbench.Storage;
using R3;
using Xunit;
using Zio;
using Zio.FileSystems;

namespace Noqaro.Tests;

public sealed class WorkspaceFileSearchTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"noqaro-search-{Guid.NewGuid():N}");

    [Fact]
    public async Task NonSearchableFileSystem_IsNeverCrawledOrIndexed()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var fsRegistry = new FileSystemRegistry(registerBuiltIns: false);
        var memScheme = new ResourceScheme("mem");
        var memFs = new MemoryFileSystemAsync();
        await memFs.CreateDirectoryAsync("/repo", ct);
        await memFs.WriteAllTextAsync("/repo/hello.txt", "world", ct);
        fsRegistry.Register(memScheme, memFs);

        using var watcher = new VfsResourceWatcher(fsRegistry);
        using var accessPolicy = new WorkspaceAccessPolicy();
        using var pathVars = new PathVariableService(EmptySettings.Instance, fsRegistry, accessPolicy);
        using var workspace = await CreateTestWorkspaceAsync(fsRegistry, watcher, pathVars, accessPolicy);

        await MountInNewWorkspaceAsync(workspace, new ResourceUri(memScheme, "/repo"), ct);

        var search = new WorkspaceFileSearchService(workspace, fsRegistry);
        Assert.False(search.HasSearchableMounts());

        var result = await search.SearchAsync("hello", ct: ct);
        Assert.IsType<WorkspaceSearchNoMounts>(result.Value);
    }

    [Fact]
    public async Task SearchablePhysicalFileSystem_FindsMatchingFiles_HonorsExcludes_AndReusesSingleRootCache()
    {
        var ct = TestContext.Current.CancellationToken;
        var repoDir = Path.Combine(_tempRoot, "repo");
        Directory.CreateDirectory(Path.Combine(repoDir, "src"));
        Directory.CreateDirectory(Path.Combine(repoDir, "node_modules", "pkg"));
        Directory.CreateDirectory(Path.Combine(repoDir, "dist"));
        File.WriteAllText(Path.Combine(repoDir, "src", "AccountService.cs"), "");
        File.WriteAllText(Path.Combine(repoDir, "node_modules", "pkg", "AccountService.js"), "");
        File.WriteAllText(Path.Combine(repoDir, "dist", "AccountService.min.js"), "");

        await using var fsRegistry = new FileSystemRegistry(registerBuiltIns: true);
        var physical = Assert.IsType<SearchablePhysicalFileSystem>(fsRegistry.GetRequired(ResourceScheme.File));
        var rootUPath = await physical.ConvertPathFromInternalAsync(repoDir, ct);

        using var watcher = new VfsResourceWatcher(fsRegistry);
        using var accessPolicy = new WorkspaceAccessPolicy();
        using var pathVars = new PathVariableService(EmptySettings.Instance, fsRegistry, accessPolicy);
        using var workspace = await CreateTestWorkspaceAsync(fsRegistry, watcher, pathVars, accessPolicy);

        await MountInNewWorkspaceAsync(workspace, new ResourceUri(ResourceScheme.File, rootUPath), ct);

        var search = new WorkspaceFileSearchService(workspace, fsRegistry);
        Assert.True(search.HasSearchableMounts());

        // First search without excluding 'dist' -> sees both src/AccountService.cs and dist/AccountService.min.js
        var before = Assert.IsType<WorkspaceSearchCompleted>((await search.SearchAsync("Account", ct: ct)).Value);
        Assert.Equal(2, before.Hits.Length);
        Assert.Equal(1, physical.CachedRootCount);

        // Update workspace excludes to exclude 'dist' -> reuses the exact same root cache (no watcher leak!)
        await workspace.UpdateExcludesAsync(["dist"], ct);
        var after = Assert.IsType<WorkspaceSearchCompleted>((await search.SearchAsync("Account", ct: ct)).Value);
        var hit = Assert.Single(after.Hits);
        Assert.Equal("AccountService.cs", hit.FileName);
        Assert.Equal(1, physical.CachedRootCount);
    }

    [Fact]
    public async Task CustomSearchableFileSystem_UnavailableResult_DoesNotThrow()
    {
        var ct = TestContext.Current.CancellationToken;
        var scheme = new ResourceScheme("cloud");
        await using var fsRegistry = new FileSystemRegistry(registerBuiltIns: false);
        var cloudFs = new UnavailableSearchFileSystem();
        await cloudFs.CreateDirectoryAsync("/drive", ct);
        fsRegistry.Register(scheme, cloudFs);

        using var watcher = new VfsResourceWatcher(fsRegistry);
        using var accessPolicy = new WorkspaceAccessPolicy();
        using var pathVars = new PathVariableService(EmptySettings.Instance, fsRegistry, accessPolicy);
        using var workspace = await CreateTestWorkspaceAsync(fsRegistry, watcher, pathVars, accessPolicy);

        await MountInNewWorkspaceAsync(workspace, new ResourceUri(scheme, "/drive"), ct);

        var search = new WorkspaceFileSearchService(workspace, fsRegistry);
        Assert.True(search.HasSearchableMounts());

        var result = await search.SearchAsync("report", ct: ct);
        var completed = Assert.IsType<WorkspaceSearchCompleted>(result.Value);
        Assert.Empty(completed.Hits);
        Assert.Equal("Sign in required", Assert.Single(completed.SkippedMounts).Reason);
    }

    [Fact]
    public async Task SearchablePhysicalFileSystem_RejectsWhenExceedingLimit_AttachesNoWatcher_AndRecoversAfterExcludes()
    {
        var ct = TestContext.Current.CancellationToken;
        var repoDir = Path.Combine(_tempRoot, "huge");
        var keepDir = Path.Combine(repoDir, "src");
        var dumpDir = Path.Combine(repoDir, "dump");
        Directory.CreateDirectory(keepDir);
        Directory.CreateDirectory(dumpDir);
        File.WriteAllText(Path.Combine(keepDir, "App.cs"), "");

        // Exceed MinMaxEntries (1,000) inside dump/
        for (var i = 0; i < 1010; i++)
            File.WriteAllText(Path.Combine(dumpDir, $"f{i}.bin"), "");

        await using var fsRegistry = new FileSystemRegistry(registerBuiltIns: true, physicalMaxSearchEntries: () => 1_000);
        var physical = Assert.IsType<SearchablePhysicalFileSystem>(fsRegistry.GetRequired(ResourceScheme.File));
        var rootUPath = await physical.ConvertPathFromInternalAsync(repoDir, ct);

        using var watcher = new VfsResourceWatcher(fsRegistry);
        using var accessPolicy = new WorkspaceAccessPolicy();
        using var pathVars = new PathVariableService(EmptySettings.Instance, fsRegistry, accessPolicy);
        using var workspace = await CreateTestWorkspaceAsync(fsRegistry, watcher, pathVars, accessPolicy);

        await MountInNewWorkspaceAsync(workspace, new ResourceUri(ResourceScheme.File, rootUPath), ct);

        using var search = new WorkspaceFileSearchService(workspace, fsRegistry);
        var rejectedCompleted = Assert.IsType<WorkspaceSearchCompleted>((await search.SearchAsync("App", ct: ct)).Value);
        Assert.Empty(rejectedCompleted.Hits);
        var skipped = Assert.Single(rejectedCompleted.SkippedMounts);
        Assert.Contains("1,000", skipped.Reason);
        Assert.Equal(0, physical.ActiveWatcherCount);

        // Observe EffectiveExcludesChanged R3 stream when excluding 'dump'
        var observedExcludes = new List<ImmutableArray<string>>();
        using var sub = search.EffectiveExcludesChanged.Subscribe(e => observedExcludes.Add(e));

        await workspace.UpdateExcludesAsync(["dump"], ct);
        var emitted = Assert.Single(observedExcludes);
        Assert.Contains("dump", emitted);

        // Now under limit -> succeeds and attaches exactly 1 watcher
        var recovered = Assert.IsType<WorkspaceSearchCompleted>((await search.SearchAsync("App", ct: ct)).Value);
        Assert.Empty(recovered.SkippedMounts);
        Assert.Equal("App.cs", Assert.Single(recovered.Hits).FileName);
        Assert.Equal(1, physical.ActiveWatcherCount);
    }

    [Fact]
    public async Task WorkspaceFileService_MapsAllZioErrorsToDirectoryListResult_AndWatcherReclaimsOnClose()
    {
        var ct = TestContext.Current.CancellationToken;
        var scheme = new ResourceScheme("faulty");
        await using var fsRegistry = new FileSystemRegistry(registerBuiltIns: false);
        var fs = new FaultyEnumerationFileSystem();
        await fs.CreateDirectoryAsync("/root", ct);
        await fs.CreateDirectoryAsync("/root/denied", ct);
        await fs.CreateDirectoryAsync("/root/iofail", ct);
        await fs.WriteAllTextAsync("/root/ok.txt", "hi", ct);
        fsRegistry.Register(scheme, fs);

        using var watcher = new VfsResourceWatcher(fsRegistry);
        using var accessPolicy = new WorkspaceAccessPolicy();
        using var pathVars = new PathVariableService(EmptySettings.Instance, fsRegistry, accessPolicy);
        using var workspace = await CreateTestWorkspaceAsync(fsRegistry, watcher, pathVars, accessPolicy);

        await MountInNewWorkspaceAsync(workspace, new ResourceUri(scheme, "/root"), ct);
        Assert.Equal(1, watcher.ActiveWatcherCount);

        var fileService = new WorkspaceFileService(workspace, fsRegistry, AllowAllCloseGuard.Instance, NullDocuments.Instance);

        var ok = Assert.IsType<DirectoryListed>((await fileService.EnumerateChildrenAsync("/root", ct)).Value);
        Assert.Contains(ok.Items, i => i.Name == "ok.txt");

        var denied = await fileService.EnumerateChildrenAsync("/root/denied", ct);
        Assert.IsType<DirectoryAccessDenied>(denied.Value);

        var ioFail = await fileService.EnumerateChildrenAsync("/root/iofail", ct);
        Assert.IsType<DirectoryReadFailed>(ioFail.Value);

        var missing = await fileService.EnumerateChildrenAsync("/root/does-not-exist", ct);
        Assert.IsType<DirectoryNotFound>(missing.Value);

        // Closing workspace reclaims the workspace watcher handle
        await workspace.CloseAsync(ct);
        Assert.Equal(0, watcher.ActiveWatcherCount);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            try { Directory.Delete(_tempRoot, recursive: true); }
            catch { }
        }
    }

    private sealed class UnavailableSearchFileSystem : MemoryFileSystemAsync, IFileSystemSearch
    {
        public Task<FileSearchResult> SearchAsync(FileSearchQuery query, CancellationToken ct = default) =>
            Task.FromResult<FileSearchResult>(new FileSearchUnavailable("Sign in required"));
    }

    private sealed class FaultyEnumerationFileSystem : MemoryFileSystemAsync
    {
        protected override IAsyncEnumerable<FileSystemItemAsync> EnumerateItemsAsyncImpl(UPath path, SearchOption searchOption, SearchPredicateAsync? searchPredicate, CancellationToken cancellationToken)
        {
            if (path == "/root/denied")
                throw new UnauthorizedAccessException("Permission denied.");
            if (path == "/root/iofail")
                throw new IOException("Device disconnected.");

            return base.EnumerateItemsAsyncImpl(path, searchOption, searchPredicate, cancellationToken);
        }
    }

    private static async Task<WorkspaceService> CreateTestWorkspaceAsync(
        FileSystemRegistry fsRegistry,
        VfsResourceWatcher watcher,
        PathVariableService pathVars,
        WorkspaceAccessPolicy accessPolicy) =>
        new(
            await Noqaro.Workbench.Home.AppHome.CreateAsync(new Zio.FileSystems.MemoryFileSystemAsync(), Zio.UPath.Root),
            fsRegistry,
            NullDocuments.Instance,
            AllowAllCloseGuard.Instance,
            watcher,
            pathVars,
            accessPolicy,
            NullLogger<WorkspaceService>.Instance);

    private static async Task MountInNewWorkspaceAsync(WorkspaceService workspace, ResourceUri rootUri, CancellationToken ct)
    {
        await workspace.CreateWorkspaceAsync("Test", activate: true, ct);
        Assert.IsType<MountSucceeded>((await workspace.MountUriAsync(rootUri, ct: ct)).Value);
    }

    private sealed class EmptySettings : ISettings
    {
        public static EmptySettings Instance { get; } = new();
        public T Get<T>(Setting<T> setting) where T : notnull => setting.DefaultValue;
        public Task SetAsync<T>(Setting<T> setting, T value, CancellationToken ct = default) where T : notnull => Task.CompletedTask;
        public Task ResetAsync<T>(Setting<T> setting, CancellationToken ct = default) where T : notnull => Task.CompletedTask;
        public ReadOnlyReactiveProperty<T> Observe<T>(Setting<T> setting) where T : notnull => new ReactiveProperty<T>(setting.DefaultValue);
    }

    private sealed class AllowAllCloseGuard : IWorkspaceCloseGuard
    {
        public static AllowAllCloseGuard Instance { get; } = new();
        public Task<bool> CloseResourcesAsync(Func<ResourceUri, bool> predicate, CancellationToken cancellationToken) =>
            Task.FromResult(true);
    }

    private sealed class NullDocuments : IDocuments
    {
        public static NullDocuments Instance { get; } = new();
        public ReadOnlyReactiveProperty<ImmutableArray<DocumentInfo>> OpenDocuments { get; } =
            new ReactiveProperty<ImmutableArray<DocumentInfo>>([]);
        public Observable<DocumentInfo> Opened => Observable.Empty<DocumentInfo>();
        public Observable<DocumentInfo> Saved => Observable.Empty<DocumentInfo>();
        public Observable<DocumentInfo> Closed => Observable.Empty<DocumentInfo>();
        public Task<DocumentOpenResult<TDocument>> OpenAsync<TDocument>(
            ResourceUri resource,
            CancellationToken cancellationToken = default)
            where TDocument : class, IDocument =>
            throw new NotSupportedException();
        public Task<DocumentOpenResult<IDocument>> OpenAsync(
            DocumentModelId modelId,
            ResourceUri resource,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<DocumentSaveResult> SaveAsync(
            DocumentId documentId,
            SaveConflictPolicy conflictPolicy = SaveConflictPolicy.Reject,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<DocumentSaveResult> SaveAsAsync(
            DocumentId documentId,
            ResourceUri destination,
            SaveAsMode mode = SaveAsMode.CreateNew,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<DocumentReloadResult> ReloadAsync(
            DocumentId documentId,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task CloseAsync(DocumentId documentId) => Task.CompletedTask;
    }
}
