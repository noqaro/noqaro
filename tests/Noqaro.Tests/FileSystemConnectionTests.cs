using System.Collections.Immutable;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Noqaro.Extensibility;
using Noqaro.Text;
using Noqaro.Workbench.Documents;
using Noqaro.Workbench.Extensibility;
using Noqaro.Workbench.Features.TextEditor;
using Noqaro.Workbench.FileSystem;
using Noqaro.Workbench.Primitives;
using Noqaro.Workbench.Runtime;
using Noqaro.Workbench.Shell.Pickers;
using Noqaro.Workbench.Shell.Threading;
using Noqaro.Workbench.Storage;
using Noqaro.Workbench.Workspace;
using R3;
using Xunit;
using Zio;
using Zio.FileSystems;

namespace Noqaro.Tests;

public sealed class FileSystemConnectionTests
{
    static FileSystemConnectionTests() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    [Fact]
    public async Task WorkspaceMount_OnDemandSilentAndInteractiveConnect_TransitionsCleanly_AndBuiltInExcludesMemory()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var fileSystems = new FileSystemRegistry(registerBuiltIns: true);
        Assert.Equal([ResourceScheme.File], fileSystems.GetSchemes());

        var cloudScheme = new ResourceScheme("cloud");
        await using var cloudFs = new ControllableCloudFileSystem();
        await cloudFs.SeedDirectoryAsync("/repo");
        await cloudFs.SeedFileAsync("/repo/readme.md", "hello cloud");
        fileSystems.Register(cloudScheme, cloudFs);

        Assert.Equal(0, cloudFs.SilentConnectCount);

        using var watcher = new VfsResourceWatcher(fileSystems);
        using var accessPolicy = new WorkspaceAccessPolicy();
        using var storage = new VfsResourceStorage(fileSystems, NullLogger<VfsResourceStorage>.Instance);
        await using var documents = new DocumentRegistry(fileSystems, storage, watcher, NullLogger<DocumentRegistry>.Instance, accessPolicy);
        using var pathVars = new PathVariableService(NoopSettings.Instance, fileSystems, accessPolicy);
        await using var homeFs = new MemoryFileSystemAsync();
        await using var appHome = await Noqaro.Workbench.Home.AppHome.CreateAsync(homeFs, UPath.Root, ct: TestContext.Current.CancellationToken);
        using var workspace = new WorkspaceService(
            appHome,
            fileSystems,
            documents,
            AllowAllCloseGuard.Instance,
            watcher,
            pathVars,
            accessPolicy,
            NullLogger<WorkspaceService>.Instance);

        var ws = await workspace.CreateWorkspaceAsync("Cloud WS", activate: true, ct);
        var mounted = await workspace.MountToWorkspaceAsync(
            ws.Id,
            ResourceLocation.Parse("cloud:/repo"),
            new UPath("/repo"),
            MountMode.ReadWrite,
            ct);

        var succeeded = Assert.IsType<MountSucceeded>(mounted.Value);
        Assert.Equal(1, cloudFs.SilentConnectCount);
        var connRequired = Assert.IsType<HostMountConnectionRequired>(succeeded.Mount.Resolution.Value);
        var disconnected = Assert.IsType<FileSystemDisconnected>(connRequired.State.Value);
        Assert.True(disconnected.RequiresInteraction);
        Assert.Equal(0, cloudFs.IoCallCount);

        var connectResult = await workspace.ConnectMountAsync(succeeded.Mount.Id, ct);
        Assert.IsType<FileSystemConnected>(connectResult.Value);
        Assert.Equal(1, cloudFs.InteractiveConnectCount);

        var activeMount = Assert.Single(workspace.Mounts);
        Assert.True(activeMount.IsReady);

        // Mid-session disconnect transitions active mount back to HostMountConnectionRequired without retry storm
        cloudFs.Disconnect("Token expired", requiresInteraction: true);
        var afterDrop = Assert.Single(workspace.Mounts);
        Assert.IsType<HostMountConnectionRequired>(afterDrop.Resolution.Value);
        Assert.Equal(1, cloudFs.SilentConnectCount);
    }

    [Fact]
    public async Task MultiProviderScheme_ParksAmbiguousUntilUserSelectsProvider_AndSwitchesCleanly()
    {
        var ct = TestContext.Current.CancellationToken;
        var s3 = new ResourceScheme("s3");
        var acmeOwner = new ExtensionId("acme.s3");
        var vendorOwner = new ExtensionId("vendor.s3");

        var locked = ImmutableDictionary<ResourceScheme, ExtensionId>.Empty;
        await using var fileSystems = new FileSystemRegistry(
            registerBuiltIns: true,
            preferredProvidersGetter: () => locked,
            preferredProvidersSetter: (next, _) =>
            {
                locked = next;
                return Task.CompletedTask;
            });

        var acmeFactoryCalls = 0;
        var vendorFactoryCalls = 0;

        await fileSystems.RegisterProviderAsync(
            acmeOwner,
            new Noqaro.Workbench.Primitives.FileSystemEntry(s3, new ScopedLocalizationKey(acmeOwner, "acme-s3")),
            async token =>
            {
                Interlocked.Increment(ref acmeFactoryCalls);
                var fs = new MemoryFileSystemAsync();
                await fs.CreateDirectoryAsync("/bucket", token);
                await fs.WriteAllTextAsync("/bucket/who.txt", "acme", cancellationToken: token);
                return fs;
            },
            ct);

        // Single provider activates automatically without configuration
        Assert.False(fileSystems.IsAmbiguous(s3));
        Assert.Equal(acmeOwner, fileSystems.GetActiveProviderOwner(s3));

        // Second provider arrives without a locked preference -> parked as ambiguous (no load-order bias!)
        await fileSystems.RegisterProviderAsync(
            vendorOwner,
            new Noqaro.Workbench.Primitives.FileSystemEntry(s3, new ScopedLocalizationKey(vendorOwner, "vendor-s3")),
            async token =>
            {
                Interlocked.Increment(ref vendorFactoryCalls);
                var fs = new MemoryFileSystemAsync();
                await fs.CreateDirectoryAsync("/bucket", token);
                await fs.WriteAllTextAsync("/bucket/who.txt", "vendor", cancellationToken: token);
                return fs;
            },
            ct);

        Assert.True(fileSystems.IsAmbiguous(s3));
        Assert.Null(fileSystems.TryGet(s3));
        Assert.Equal(0, vendorFactoryCalls);

        using var watcher = new VfsResourceWatcher(fileSystems);
        using var accessPolicy = new WorkspaceAccessPolicy();
        using var storage = new VfsResourceStorage(fileSystems, NullLogger<VfsResourceStorage>.Instance);
        await using var documents = new DocumentRegistry(fileSystems, storage, watcher, NullLogger<DocumentRegistry>.Instance, accessPolicy);
        using var pathVars = new PathVariableService(NoopSettings.Instance, fileSystems, accessPolicy);
        await using var homeFs = new MemoryFileSystemAsync();
        await using var appHome = await Noqaro.Workbench.Home.AppHome.CreateAsync(homeFs, UPath.Root, ct: ct);
        using var workspace = new WorkspaceService(
            appHome,
            fileSystems,
            documents,
            AllowAllCloseGuard.Instance,
            watcher,
            pathVars,
            accessPolicy,
            NullLogger<WorkspaceService>.Instance);

        var ws = await workspace.CreateWorkspaceAsync("S3 WS", activate: true, ct);
        var mounted = Assert.IsType<MountSucceeded>(
            (await workspace.MountToWorkspaceAsync(ws.Id, ResourceLocation.Parse("s3:/bucket"), new UPath("/bucket"), MountMode.ReadOnly, ct)).Value);
        var amb = Assert.IsType<HostMountAmbiguousFileSystem>(mounted.Mount.Resolution.Value);
        Assert.Equal([acmeOwner, vendorOwner], amb.ProviderIds);

        // User picks vendor.s3 -> setting locks and active workspace mount automatically reconciles to Ready!
        Assert.True(await fileSystems.SelectProviderAsync(s3, vendorOwner, ct));
        Assert.False(fileSystems.IsAmbiguous(s3));
        Assert.Equal(vendorOwner, locked[s3]);
        Assert.Equal("vendor", await fileSystems.GetRequired(s3).ReadAllTextAsync("/bucket/who.txt", ct));

        await WaitUntilAsync(() => workspace.Mounts.Single().IsReady, ct);
    }

    [Fact]
    public async Task OpenDocuments_SurviveMidSessionDisconnect_AndReconcileAutomaticallyOnReconnect()
    {
        var ct = TestContext.Current.CancellationToken;
        var cloudScheme = new ResourceScheme("cloud");
        await using var cloudFs = new ControllableCloudFileSystem(initiallyConnected: true);
        await cloudFs.SeedDirectoryAsync("/docs");
        await cloudFs.SeedFileAsync("/docs/clean.txt", "clean-v1");
        await cloudFs.SeedFileAsync("/docs/dirty.txt", "dirty-base");
        await cloudFs.SeedFileAsync("/docs/removed.txt", "to-remove");

        await using var fileSystems = new FileSystemRegistry(registerBuiltIns: false);
        fileSystems.Register(cloudScheme, cloudFs);
        using var storage = new VfsResourceStorage(fileSystems, NullLogger<VfsResourceStorage>.Instance);
        using var watcher = new VfsResourceWatcher(fileSystems);
        var contributions = CreateTextContributions(storage);
        await using var documents = new DocumentRegistry(
            fileSystems,
            storage,
            watcher,
            NullLogger<DocumentRegistry>.Instance,
            contributions: contributions);

        var cleanOpen = Assert.IsType<DocumentOpened<TextDocument>>(
            (await documents.OpenAsync<TextDocument>(new ResourceUri(cloudScheme, "/docs/clean.txt"), ct)).Value);
        var dirtyOpen = Assert.IsType<DocumentOpened<TextDocument>>(
            (await documents.OpenAsync<TextDocument>(new ResourceUri(cloudScheme, "/docs/dirty.txt"), ct)).Value);
        var removedOpen = Assert.IsType<DocumentOpened<TextDocument>>(
            (await documents.OpenAsync<TextDocument>(new ResourceUri(cloudScheme, "/docs/removed.txt"), ct)).Value);

        var cleanDoc = cleanOpen.Document;
        var dirtyDoc = dirtyOpen.Document;

        dirtyDoc.ReplaceAll("dirty-local-v1");

        // Disconnect mid-session: external check must NOT close clean tabs or mark dirty tabs as DeletedExternally
        cloudFs.Disconnect("Network offline");
        await documents.CheckExternalChangesAsync(ct);

        Assert.Contains(documents.Current, i => i.Id == cleanOpen.Id);
        Assert.Contains(documents.Current, i => i.Id == removedOpen.Id);
        var dirtyInfoOffline = documents.Current.Single(i => i.Id == dirtyOpen.Id);
        Assert.Equal(DocumentExternalStatus.InSync, dirtyInfoOffline.ExternalStatus);
        Assert.True(dirtyInfoOffline.IsDirty);

        // Editing while disconnected still works; saving fails cleanly without false conflict
        dirtyDoc.ReplaceAll("dirty-local-v2");
        var saveWhileOffline = await documents.SaveAsync(dirtyOpen.Id, cancellationToken: ct);
        Assert.IsType<DocumentSaveFailed>(saveWhileOffline.Value);
        Assert.Equal(DocumentExternalStatus.InSync, documents.Current.Single(i => i.Id == dirtyOpen.Id).ExternalStatus);

        // Mutate remote backing store while offline, then reconnect
        await cloudFs.SeedFileAsync("/docs/clean.txt", "clean-v2");
        await cloudFs.SeedFileAsync("/docs/dirty.txt", "dirty-remote-v2");
        await cloudFs.DeleteSeededFileAsync("/docs/removed.txt");

        await fileSystems.ConnectAsync(cloudScheme, FileSystemConnectMode.Interactive, ct);
        await WaitUntilAsync(() =>
            cleanDoc.GetText() == "clean-v2" &&
            documents.Current.Single(i => i.Id == dirtyOpen.Id).ExternalStatus == DocumentExternalStatus.ModifiedExternally &&
            documents.Current.All(i => i.Id != removedOpen.Id),
            ct);

        Assert.Equal("clean-v2", cleanDoc.GetText());
        Assert.Equal(DocumentExternalStatus.ModifiedExternally, documents.Current.Single(i => i.Id == dirtyOpen.Id).ExternalStatus);
        Assert.Equal("dirty-local-v2", dirtyDoc.GetText());
        Assert.DoesNotContain(documents.Current, i => i.Id == removedOpen.Id);
    }

    [Fact]
    public async Task PathPickerViewModel_ShowsDisconnectedPrompt_AndLoadsEntriesAndFavoritesAfterConnect()
    {
        var ct = TestContext.Current.CancellationToken;
        var cloudScheme = new ResourceScheme("cloud");
        await using var cloudFs = new ControllableCloudFileSystem();
        await cloudFs.SeedDirectoryAsync("/projects");
        await cloudFs.SeedFileAsync("/projects/app.txt", "ok");

        await using var fileSystems = new FileSystemRegistry(registerBuiltIns: false);
        fileSystems.Register(cloudScheme, cloudFs);
        var rulesSetting = new Setting<ImmutableArray<EditorAssociationRule>>(
            HostContract.WorkbenchOwner,
            "document.associations",
            []);
        using var accessPolicy = new WorkspaceAccessPolicy();
        var contributions = new ContributionRegistry();
        var associations = new EditorAssociations(NoopSettings.Instance, rulesSetting);
        var resolver = new EditorResolver(contributions, associations, accessPolicy);

        using var vm = new PathPickerViewModel(
            fileSystems,
            mounts: [],
            resolver,
            new PathPickerRequest("Open", new PickFile(), InitialScheme: cloudScheme, InitialDirectory: UPath.Root),
            initialShowHiddenFiles: false,
            EchoLocalization.Instance,
            ImmediateUiDispatcher.Instance);

        await WaitUntilAsync(() => vm.IsSchemeDisconnected, ct);
        Assert.Empty(vm.Favorites);
        Assert.True(vm.ConnectSchemeCommand.CanExecute(null));

        await vm.ConnectSchemeCommand.ExecuteAsync(null);
        await WaitUntilAsync(() => vm.HasEntries, ct);

        Assert.False(vm.IsSchemeDisconnected);
        Assert.Contains(vm.Entries, e => e.Name == "projects");
        Assert.Contains(vm.Favorites, f => f.DisplayName == "Projects");
    }

    private static async Task WaitUntilAsync(Func<bool> condition, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition())
        {
            ct.ThrowIfCancellationRequested();
            if (DateTime.UtcNow >= deadline)
                Assert.True(condition(), "Timed out waiting for expected reactive state.");
            await Task.Delay(15, ct);
        }
    }

    private static ContributionRegistry CreateTextContributions(VfsResourceStorage storage)
    {
        var owner = new ExtensionId("noqaro.workbench");
        var extBuilder = new ExtensionBuilder(owner);
        extBuilder.AddDocument<TextDocument, TextDocumentFormat, TextDocumentContent>("text", new DocumentOptions
        {
            DisplayName = new LocalizationKey("doc-text")
        });
        var adapter = extBuilder.RegisteredDocuments[0].Adapter;

        var services = new Microsoft.Extensions.DependencyInjection.ServiceCollection();
        extBuilder.CopyServicesTo(services);
        var sp = services.BuildServiceProvider();

        var contributions = new ContributionRegistry(sp);
        contributions.Mount(
            owner,
            ExtensionContributionSet.Empty(owner) with
            {
                Documents =
                [
                    new DocumentContributionItem(
                        new DocumentModelDescriptor(TextDocument.Id, new ScopedLocalizationKey(owner, "doc-text"), ContributionOrigin.BuiltIn(owner), CanCreateNew: true),
                        typeof(TextDocument),
                        typeof(TextDocumentFormat),
                        typeof(TextDocumentContent),
                        adapter,
                        hostSp => new DocumentSessionFactory(adapter, hostSp, storage, new ScopedLocalizationKey(owner, "doc-text")))
                ]
            });
        return contributions;
    }

    private sealed class ControllableCloudFileSystem : ComposeFileSystemAsync, IFileSystemConnection, IFileSystemFavorites
    {
        private readonly MemoryFileSystemAsync _inner;
        private readonly SynchronizedReactiveProperty<FileSystemConnectionState> _state;
        private int _ioCallCount;

        public ControllableCloudFileSystem(bool initiallyConnected = false)
            : this(new MemoryFileSystemAsync(), initiallyConnected)
        {
        }

        private ControllableCloudFileSystem(MemoryFileSystemAsync inner, bool initiallyConnected)
            : base(inner)
        {
            _inner = inner;
            _state = new SynchronizedReactiveProperty<FileSystemConnectionState>(
                initiallyConnected ? FileSystemConnected.Instance : new FileSystemDisconnected());
        }

        public int SilentConnectCount { get; private set; }
        public int InteractiveConnectCount { get; private set; }
        public int IoCallCount => Volatile.Read(ref _ioCallCount);

        public ReadOnlyReactiveProperty<FileSystemConnectionState> State => _state;

        public ValueTask SeedDirectoryAsync(UPath path) => _inner.CreateDirectoryAsync(path);
        public ValueTask SeedFileAsync(UPath path, string content) => _inner.WriteAllTextAsync(path, content);
        public ValueTask DeleteSeededFileAsync(UPath path) => _inner.DeleteFileAsync(path);

        public void Disconnect(string? reason = null, bool requiresInteraction = false) =>
            _state.Value = new FileSystemDisconnected(reason, requiresInteraction);

        public Task<FileSystemConnectResult> ConnectAsync(
            FileSystemConnectMode mode,
            CancellationToken cancellationToken = default)
        {
            _state.Value = FileSystemConnecting.Instance;
            if (mode == FileSystemConnectMode.Silent)
            {
                SilentConnectCount++;
                var next = new FileSystemDisconnected("Sign in required", RequiresInteraction: true);
                _state.Value = next;
                return Task.FromResult<FileSystemConnectResult>(next);
            }

            InteractiveConnectCount++;
            _state.Value = FileSystemConnected.Instance;
            return Task.FromResult<FileSystemConnectResult>(FileSystemConnected.Instance);
        }

        public IReadOnlyList<FileSystemFavorite> GetFavorites()
        {
            EnsureConnected();
            return [new FileSystemFavorite("/projects", "Projects")];
        }

        protected override ValueTask<bool> DirectoryExistsAsyncImpl(UPath path, CancellationToken cancellationToken)
        {
            EnsureConnected();
            return base.DirectoryExistsAsyncImpl(path, cancellationToken);
        }

        protected override ValueTask<bool> FileExistsAsyncImpl(UPath path, CancellationToken cancellationToken)
        {
            EnsureConnected();
            return base.FileExistsAsyncImpl(path, cancellationToken);
        }

        protected override IAsyncEnumerable<UPath> EnumeratePathsAsyncImpl(UPath path, string searchPattern, SearchOption searchOption, SearchTarget searchTarget, CancellationToken cancellationToken)
        {
            EnsureConnected();
            return base.EnumeratePathsAsyncImpl(path, searchPattern, searchOption, searchTarget, cancellationToken);
        }

        protected override IAsyncEnumerable<FileSystemItemAsync> EnumerateItemsAsyncImpl(UPath path, SearchOption searchOption, SearchPredicateAsync? searchPredicate, CancellationToken cancellationToken)
        {
            EnsureConnected();
            return base.EnumerateItemsAsyncImpl(path, searchOption, searchPredicate, cancellationToken);
        }

        protected override ValueTask<Stream> OpenFileAsyncImpl(UPath path, FileMode mode, FileAccess access, FileShare share, CancellationToken cancellationToken)
        {
            EnsureConnected();
            return base.OpenFileAsyncImpl(path, mode, access, share, cancellationToken);
        }

        protected override UPath ConvertPathToDelegate(UPath path) => path;
        protected override UPath ConvertPathFromDelegate(UPath path) => path;

        private void EnsureConnected()
        {
            Interlocked.Increment(ref _ioCallCount);
            if (_state.CurrentValue.Value is not FileSystemConnected)
                throw new IOException("Cloud file system is not connected.");
        }

        protected override async ValueTask DisposeAsync(bool disposing)
        {
            if (disposing)
            {
                _state.Dispose();
                await _inner.DisposeAsync().ConfigureAwait(false);
            }

            await base.DisposeAsync(disposing).ConfigureAwait(false);
        }
    }

    private sealed class AllowAllCloseGuard : IWorkspaceCloseGuard
    {
        public static AllowAllCloseGuard Instance { get; } = new();
        public Task<bool> CloseResourcesAsync(Func<ResourceUri, bool> predicate, CancellationToken cancellationToken) =>
            Task.FromResult(true);
    }

    private sealed class ImmediateUiDispatcher : IUiDispatcher
    {
        public static ImmediateUiDispatcher Instance { get; } = new();
        public bool CheckAccess() => true;
        public void VerifyAccess() { }
        public void Post(Action action) => action();
        public Task InvokeAsync(Action action) { action(); return Task.CompletedTask; }
        public Task<T> InvokeAsync<T>(Func<T> func) => Task.FromResult(func());
        public Task InvokeAsync(Func<Task> func) => func();
        public Task<T> InvokeAsync<T>(Func<Task<T>> func) => func();
    }

    private sealed class EchoLocalization : ILocalization
    {
        private readonly ReactiveProperty<System.Globalization.CultureInfo> _culture = new(System.Globalization.CultureInfo.GetCultureInfo("en-US"));
        public static EchoLocalization Instance { get; } = new();
        public ReadOnlyReactiveProperty<System.Globalization.CultureInfo> Culture => _culture;
        public string this[LocalizationKey key] => key.Value;
        public string Format(LocalizationKey key, params ReadOnlySpan<(string Name, FluentArg Value)> args) => key.Value;
        public bool TryFormat(LocalizationKey key, ReadOnlySpan<(string Name, FluentArg Value)> args, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out string? result)
        {
            result = key.Value;
            return true;
        }
    }

    private sealed class NoopSettings : ISettings
    {
        public static NoopSettings Instance { get; } = new();
        public T Get<T>(Setting<T> setting) where T : notnull => setting.DefaultValue;
        public Task SetAsync<T>(Setting<T> setting, T value, CancellationToken ct = default) where T : notnull => Task.CompletedTask;
        public Task ResetAsync<T>(Setting<T> setting, CancellationToken ct = default) where T : notnull => Task.CompletedTask;
        public ReadOnlyReactiveProperty<T> Observe<T>(Setting<T> setting) where T : notnull => new ReactiveProperty<T>(setting.DefaultValue);
    }
}
