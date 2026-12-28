using System.Collections.Immutable;
using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Noqaro.Extensibility;
using Noqaro.Workbench.Home;
using Noqaro.Workbench.Runtime;
using Zio;

namespace Noqaro.Workbench.Extensibility;

internal sealed record BootActivationSucceeded(
    DateTimeOffset ActivatedAt,
    ExtensionContributions Contributions);

internal sealed record BootActivationFaulted(
    string Message,
    Exception Error);

internal union BootActivationResult(
    BootActivationSucceeded,
    BootActivationFaulted);

/// <summary>
/// Startup-only extension session host. Activates enabled extensions once during boot and
/// remains immutable until application shutdown.
/// </summary>
internal sealed class ExtensionRuntimeHost(
    AppHome home,
    ProductIdentity product,
    ExtensionHostOptions options,
    ExtensionPackageStore packages,
    ExtensionHostBridge? bridge,
    ImmutableDictionary<ExtensionId, BundledExtensionRegistration> bundledById) : IAsyncDisposable, IDisposable
{
    private readonly Lock _gate = new();
    private readonly Dictionary<ExtensionId, ActiveExtensionInstance> _active = [];
    private readonly List<ExtensionId> _activationOrder = [];
    private readonly CancellationTokenSource _shutdownCts = new();
    private int _disposed;
    private bool _frozen;

    public int ActiveCount
    {
        get
        {
            lock (_gate)
                return _active.Count;
        }
    }

    public bool IsActive(ExtensionId id)
    {
        lock (_gate)
            return _active.ContainsKey(id);
    }

    public void FreezeSession()
    {
        lock (_gate)
            _frozen = true;
    }

    public void CleanupStaleDevShadows()
    {
        var shadowRoot = home.ToPhysicalPath(AppHomeLayout.CacheZone, new UPath("dev-shadow"));
        if (!string.IsNullOrWhiteSpace(shadowRoot) && Directory.Exists(shadowRoot))
            ExtensionPackageStore.TryDeleteDirectory(shadowRoot);
    }

    public async Task<BootActivationResult> ActivateAtBootAsync(
        CatalogExtensionEntry entry,
        CancellationToken ct)
    {
        lock (_gate)
        {
            if (_frozen)
                throw new InvalidOperationException("Extension runtime session is frozen after startup.");
        }

        var hostBridge = bridge ?? throw new InvalidOperationException("Cannot activate extensions without a host bridge.");

        PluginLoadContext? loadContext = null;
        IAsyncDisposable? storageDisposable = null;
        ServiceProvider? extProvider = null;
        var mountedContributions = false;
        var mountedLocales = false;
        var mountedKnowledge = false;
        var mountedFileSystems = false;
        var mountedRpc = false;
        var startedHostedServices = new List<IHostedService>();
        var activationTimeout = options.EffectiveActivationTimeout;
        using var timeoutCts = new CancellationTokenSource(activationTimeout);
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(_shutdownCts.Token, timeoutCts.Token, ct);
        var startToken = linkedCts.Token;

        try
        {
            Assembly assembly;
            LoadedExtensionModule module;
            if (entry.Origin is BundledExtensionOrigin && bundledById.TryGetValue(entry.Id, out var bundled))
            {
                assembly = bundled.Assembly;
                module = bundled.Module;
            }
            else
            {
                var entryAssemblyPath = ResolveLoadableEntryAssemblyPath(entry);
                loadContext = new PluginLoadContext(new PluginLoadOptions(entry.Id.Value, entryAssemblyPath));
                assembly = loadContext.LoadEntryAssembly();
                module = LoadExtensionModule(assembly);
            }

            var extStorage = await home.GetExtensionStorageAsync(entry.Id, startToken).ConfigureAwait(false);
            storageDisposable = extStorage as IAsyncDisposable;
            await hostBridge.Workspace.EnsureExtensionStorageAsync(entry.Id, startToken).ConfigureAwait(false);
            var scopedDeviceId = hostBridge.DeviceIdentity.CreateScopedDeviceId(entry.Id);
            var gpcFeed = hostBridge.DeviceIdentity.GlobalPrivacyControl;

            var extInfo = new RuntimeExtensionInfo(
                entry.Id,
                entry.Version,
                entry.IsDevelopmentLink,
                packages.ResolveExtensionInstallUPath(entry) is { } installPath ? ResourceUri.File(installPath) : null,
                extStorage,
                scopedDeviceId,
                gpcFeed);

            extProvider = ExtensionContainerBuilder.Build(entry, module, extInfo, hostBridge, _shutdownCts.Token);

            ExtensionResourceMounter.MountLocales(hostBridge.Localization, packages, entry, assembly);
            mountedLocales = true;

            ExtensionResourceMounter.MountKnowledge(hostBridge.KnowledgeCatalog, packages, entry, assembly);
            mountedKnowledge = true;

            var contributionSet = ContributionRegistration.BuildExtensionContributionSet(
                assembly,
                module,
                extProvider,
                hostBridge.Contributions.Current,
                options.BuiltInAssembly,
                product.UriScheme);

            foreach (var fs in contributionSet.FileSystems)
            {
                var capturedProvider = extProvider;
                var capturedItem = fs;
                await hostBridge.FileSystems.RegisterProviderAsync(
                    entry.Id,
                    fs.Entry,
                    token => capturedItem.Factory(capturedProvider, token),
                    startToken).ConfigureAwait(false);
                mountedFileSystems = true;
            }

            hostBridge.Contributions.Mount(entry.Id, contributionSet);
            mountedContributions = true;

            foreach (var rpcReg in module.ProfferedRpcServices)
            {
                hostBridge.ServiceBroker.Register(entry.Id, rpcReg, extProvider);
                mountedRpc = true;
            }

            var hostedServices = extProvider.GetServices<IHostedService>().ToArray();
            if (hostedServices.Length > 0)
            {
                foreach (var hosted in hostedServices)
                {
                    await hosted.StartAsync(startToken).ConfigureAwait(false);
                    startedHostedServices.Add(hosted);
                }
            }

            var activatedAt = DateTimeOffset.UtcNow;
            var instance = new ActiveExtensionInstance(
                entry,
                activatedAt,
                loadContext,
                extProvider,
                storageDisposable,
                [.. startedHostedServices]);

            lock (_gate)
            {
                _active[entry.Id] = instance;
                _activationOrder.Add(entry.Id);
            }

            return new BootActivationSucceeded(activatedAt, module.Contributions);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            await RollbackFailedActivationAsync(
                entry.Id, hostBridge, extProvider, storageDisposable, startedHostedServices,
                mountedContributions, mountedFileSystems, mountedKnowledge, mountedLocales, mountedRpc).ConfigureAwait(false);
            throw;
        }
        catch (OperationCanceledException ex) when (timeoutCts.IsCancellationRequested)
        {
            await RollbackFailedActivationAsync(
                entry.Id, hostBridge, extProvider, storageDisposable, startedHostedServices,
                mountedContributions, mountedFileSystems, mountedKnowledge, mountedLocales, mountedRpc).ConfigureAwait(false);
            var msg = $"Extension '{entry.Id}' timed out during startup after {activationTimeout.TotalSeconds:0.#}s.";
            return new BootActivationFaulted(msg, new TimeoutException(msg, ex));
        }
        catch (Exception error)
        {
            await RollbackFailedActivationAsync(
                entry.Id, hostBridge, extProvider, storageDisposable, startedHostedServices,
                mountedContributions, mountedFileSystems, mountedKnowledge, mountedLocales, mountedRpc).ConfigureAwait(false);

            return new BootActivationFaulted(error.Message, error);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        await _shutdownCts.CancelAsync().ConfigureAwait(false);
        var activeInstances = DrainActiveInstances();

        for (var i = activeInstances.Length - 1; i >= 0; i--)
        {
            var inst = activeInstances[i];
            UnregisterBridgeResources(inst.Entry.Id);

            for (var s = inst.HostedServices.Length - 1; s >= 0; s--)
            {
                try
                {
                    using var stopCts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                    await inst.HostedServices[s].StopAsync(stopCts.Token).ConfigureAwait(false);
                }
                catch
                {
                }
            }

            try
            {
                await inst.Services.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
            }

            if (inst.StorageDisposable is not null)
                await inst.StorageDisposable.DisposeAsync().ConfigureAwait(false);
        }

        _shutdownCts.Dispose();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        _shutdownCts.Cancel();
        var activeInstances = DrainActiveInstances();

        for (var i = activeInstances.Length - 1; i >= 0; i--)
        {
            var inst = activeInstances[i];
            UnregisterBridgeResources(inst.Entry.Id);
            inst.Services.Dispose();
            if (inst.StorageDisposable is IDisposable syncDisposable)
                syncDisposable.Dispose();
            else if (inst.StorageDisposable is not null)
                inst.StorageDisposable.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }

        _shutdownCts.Dispose();
    }

    private ActiveExtensionInstance[] DrainActiveInstances()
    {
        lock (_gate)
        {
            var activeInstances = _activationOrder
                .Where(_active.ContainsKey)
                .Select(id => _active[id])
                .ToArray();
            _active.Clear();
            _activationOrder.Clear();
            return activeInstances;
        }
    }

    private void UnregisterBridgeResources(ExtensionId id)
    {
        if (bridge is null)
            return;

        bridge.ServiceBroker.UnregisterOwner(id);
        bridge.Contributions.Unmount(id);
        bridge.FileSystems.UnregisterOwner(id);
        bridge.KnowledgeCatalog.UnregisterOwner(id);
        bridge.Localization.UnmountResources(id);
        bridge.UriTokens.RevokeAllForExtension(id);
        bridge.Notifications.DeactivateOwnerGeneration(id, generation: 1);
    }

    private string ResolveLoadableEntryAssemblyPath(CatalogExtensionEntry entry)
    {
        var rawPath = packages.ResolveEntryAssemblyPath(entry);
        if (entry.Origin is not LinkedDirectoryOrigin link)
            return rawPath;

        var shadowRoot = home.ToPhysicalPath(AppHomeLayout.CacheZone, new UPath("dev-shadow"));
        if (string.IsNullOrWhiteSpace(shadowRoot))
            return rawPath;

        var shadowDir = Path.Combine(shadowRoot, $"{entry.Id.Value}-{Guid.NewGuid():N}");
        var relativeEntry = Path.GetRelativePath(link.DirectoryPath, rawPath);
        return PluginLoadContext.ShadowCopyDirectory(link.DirectoryPath, shadowDir, relativeEntry);
    }

    private static LoadedExtensionModule LoadExtensionModule(Assembly assembly) =>
        ContributionRegistration.TryGetModule(assembly)
        ?? throw new InvalidOperationException(
            $"Extension assembly '{assembly.GetName().Name}' does not declare an [{SdkSymbolNames.ExtensionAttributeName}] entry point inheriting {nameof(NoqaroExtension)}.");

    private static async Task RollbackFailedActivationAsync(
        ExtensionId id,
        ExtensionHostBridge bridge,
        ServiceProvider? extProvider,
        IAsyncDisposable? storageDisposable,
        List<IHostedService> startedHostedServices,
        bool mountedContributions,
        bool mountedFileSystems,
        bool mountedKnowledge,
        bool mountedLocales,
        bool mountedRpc)
    {
        for (var i = startedHostedServices.Count - 1; i >= 0; i--)
        {
            try
            {
                using var stopCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await startedHostedServices[i].StopAsync(stopCts.Token).ConfigureAwait(false);
            }
            catch
            {
            }
        }

        if (mountedRpc)
            bridge.ServiceBroker.UnregisterOwner(id);
        if (mountedContributions)
            bridge.Contributions.Unmount(id);
        if (mountedFileSystems)
            bridge.FileSystems.UnregisterOwner(id);
        if (mountedKnowledge)
            bridge.KnowledgeCatalog.UnregisterOwner(id);
        if (mountedLocales)
            bridge.Localization.UnmountResources(id);

        bridge.UriTokens.RevokeAllForExtension(id);
        bridge.Notifications.DeactivateOwnerGeneration(id, generation: 1);

        if (extProvider is not null)
            await extProvider.DisposeAsync().ConfigureAwait(false);
        if (storageDisposable is not null)
            await storageDisposable.DisposeAsync().ConfigureAwait(false);
    }

    private sealed record ActiveExtensionInstance(
        CatalogExtensionEntry Entry,
        DateTimeOffset ActivatedAt,
        PluginLoadContext? LoadContext,
        ServiceProvider Services,
        IAsyncDisposable? StorageDisposable,
        ImmutableArray<IHostedService> HostedServices);
}
