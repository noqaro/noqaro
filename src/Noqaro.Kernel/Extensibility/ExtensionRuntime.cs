using System.Collections.Immutable;
using System.Reflection;
using System.Text;
using Microsoft.Extensions.Compliance.Redaction;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Noqaro.Extensibility;
using Noqaro.Extensibility.Modules;
using Noqaro.Kernel.Knowledge;
using Noqaro.Kernel.Localization;
using Zio;

namespace Noqaro.Kernel.Extensibility;

internal sealed record BootActivationSucceeded(
    DateTimeOffset ActivatedAt,
    ExtensionContributions Contributions);

internal sealed record BootActivationFaulted(
    string Message,
    Exception Error);

internal union BootActivationResult(
    BootActivationSucceeded,
    BootActivationFaulted);

internal sealed class ExtensionRuntime(
    AppHome home,
    ProductIdentity product,
    ExtensionHostOptions options,
    ExtensionPackageStore packages,
    ExtensionHostServices? services,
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

        var host = services ?? throw new InvalidOperationException("Cannot activate extensions without runtime host services.");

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
            await host.Workspaces.EnsureExtensionStorageAsync(entry.Id, startToken).ConfigureAwait(false);
            var scopedDeviceId = host.DeviceIdentity.CreateScopedDeviceId(entry.Id);
            var gpcFeed = host.DeviceIdentity.GlobalPrivacyControl;

            var extInfo = new RuntimeExtensionInfo(
                entry.Id,
                entry.Version,
                entry.IsDevelopmentLink,
                packages.ResolveExtensionInstallUPath(entry) is { } installPath ? ResourceUri.File(installPath) : null,
                extStorage,
                scopedDeviceId,
                gpcFeed);

            extProvider = BuildExtensionContainer(entry, module, extInfo, host, _shutdownCts.Token);

            MountLocales(host.Localization, packages, entry, assembly);
            mountedLocales = true;

            MountKnowledge(host.KnowledgeIndex, packages, entry, assembly);
            mountedKnowledge = true;

            var contributionSet = ContributionRegistration.BuildExtensionContributionSet(
                assembly,
                module,
                extProvider,
                host.Contributions.Current,
                options.BuiltInAssembly,
                product.UriScheme);

            foreach (var fs in contributionSet.FileSystems)
            {
                var capturedProvider = extProvider;
                var capturedItem = fs;
                await host.FileSystems.RegisterProviderAsync(
                    entry.Id,
                    fs.Descriptor,
                    token => capturedItem.Factory(capturedProvider, token),
                    startToken).ConfigureAwait(false);
                mountedFileSystems = true;
            }

            host.Settings.RegisterDefinitions(contributionSet.Settings.Select(static s => s.Definition));
            host.Contributions.Mount(entry.Id, contributionSet);
            mountedContributions = true;

            foreach (var rpcReg in module.ProfferedRpcServices)
            {
                host.ServiceBroker.Register(entry.Id, rpcReg, extProvider);
                mountedRpc = true;
            }

            var hostedServices = extProvider.GetServices<IHostedService>().ToArray();
            foreach (var hosted in hostedServices)
            {
                await hosted.StartAsync(startToken).ConfigureAwait(false);
                startedHostedServices.Add(hosted);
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
                entry.Id, host, extProvider, storageDisposable, startedHostedServices,
                mountedContributions, mountedFileSystems, mountedKnowledge, mountedLocales, mountedRpc).ConfigureAwait(false);
            throw;
        }
        catch (OperationCanceledException ex) when (timeoutCts.IsCancellationRequested)
        {
            await RollbackFailedActivationAsync(
                entry.Id, host, extProvider, storageDisposable, startedHostedServices,
                mountedContributions, mountedFileSystems, mountedKnowledge, mountedLocales, mountedRpc).ConfigureAwait(false);
            var msg = $"Extension '{entry.Id}' timed out during startup after {activationTimeout.TotalSeconds:0.#}s.";
            return new BootActivationFaulted(msg, new TimeoutException(msg, ex));
        }
        catch (Exception error)
        {
            await RollbackFailedActivationAsync(
                entry.Id, host, extProvider, storageDisposable, startedHostedServices,
                mountedContributions, mountedFileSystems, mountedKnowledge, mountedLocales, mountedRpc).ConfigureAwait(false);
            return new BootActivationFaulted(error.Message, error);
        }
    }

    internal static void MountLocales(
        LocalizationService localization,
        ExtensionPackageStore packages,
        CatalogExtensionEntry entry,
        Assembly assembly)
    {
        var ftlByLocale = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        if (entry.Origin is BundledExtensionOrigin)
        {
            ReadEmbeddedLocales(assembly, ftlByLocale);
            var assemblyDir = string.IsNullOrWhiteSpace(assembly.Location) ? null : Path.GetDirectoryName(assembly.Location);
            if (!string.IsNullOrWhiteSpace(assemblyDir))
                ReadDirectoryLocales(assemblyDir, ftlByLocale);
        }
        else
        {
            var baseDir = packages.ResolveExtensionRootDirectory(entry);
            if (!string.IsNullOrWhiteSpace(baseDir))
                ReadDirectoryLocales(baseDir, ftlByLocale);
        }

        if (ftlByLocale.Count > 0)
        {
            var assemblyName = assembly.GetName().Name
                ?? (string.IsNullOrWhiteSpace(entry.Manifest.EntryAssembly)
                    ? null
                    : Path.GetFileNameWithoutExtension(entry.Manifest.EntryAssembly));
            localization.MountResources(entry.Id, ftlByLocale, assemblyName, assembly);
        }
    }

    internal static void MountInactiveLocales(
        LocalizationService localization,
        ExtensionPackageStore packages,
        CatalogExtensionEntry entry,
        Assembly? bundledAssembly = null)
    {
        var ftlByLocale = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        if (entry.Origin is BundledExtensionOrigin && bundledAssembly is not null)
        {
            ReadEmbeddedLocales(bundledAssembly, ftlByLocale);
            var assemblyDir = string.IsNullOrWhiteSpace(bundledAssembly.Location) ? null : Path.GetDirectoryName(bundledAssembly.Location);
            if (!string.IsNullOrWhiteSpace(assemblyDir))
                ReadDirectoryLocales(assemblyDir, ftlByLocale);
        }
        else
        {
            var baseDir = packages.ResolveExtensionRootDirectory(entry);
            if (!string.IsNullOrWhiteSpace(baseDir))
                ReadDirectoryLocales(baseDir, ftlByLocale);
        }

        if (ftlByLocale.Count > 0)
            localization.MountResources(entry.Id, ftlByLocale, bundledAssembly?.GetName().Name, bundledAssembly);
    }

    private static void MountKnowledge(
        KnowledgeIndex kbIndex,
        ExtensionPackageStore packages,
        CatalogExtensionEntry entry,
        Assembly assembly)
    {
        var baseDir = entry.Origin is BundledExtensionOrigin
            ? (string.IsNullOrWhiteSpace(assembly.Location) ? null : Path.GetDirectoryName(assembly.Location))
            : packages.ResolveExtensionRootDirectory(entry);

        if (string.IsNullOrWhiteSpace(baseDir))
            return;

        var kbDir = Path.Combine(baseDir, "Knowledge");
        if (!Directory.Exists(kbDir))
            return;

        kbIndex.RegisterSource(new DirectoryKnowledgeContentSource(
            entry.Id,
            entry.DisplayName,
            entry.Manifest.Version,
            isHostOwner: false,
            kbDir));
    }

    internal static string? TryReadBundledMarkdown(Assembly assembly, string? relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
            return null;

        var dir = string.IsNullOrWhiteSpace(assembly.Location)
            ? null
            : Path.GetDirectoryName(assembly.Location);
        if (string.IsNullOrWhiteSpace(dir))
            return null;

        var fullRoot = Path.GetFullPath(dir);
        var fullPath = Path.GetFullPath(Path.Combine(fullRoot, relativePath.Replace('/', Path.DirectorySeparatorChar)));
        if (!fullPath.StartsWith(fullRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            return null;

        return File.Exists(fullPath) ? File.ReadAllText(fullPath, Encoding.UTF8) : null;
    }

    internal static string? TryReadBundledIconSvg(Assembly assembly, string? relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath) || !relativePath.EndsWith(".svg", StringComparison.OrdinalIgnoreCase))
            return null;

        var raw = TryReadBundledMarkdown(assembly, relativePath);
        if (raw is null || Encoding.UTF8.GetByteCount(raw) > ExtensionArchivePacker.MaxIconFileBytes)
            return null;

        return SvgMarkupValidator.TryValidate(raw, out _) ? raw : null;
    }

    private static void ReadEmbeddedLocales(Assembly assembly, Dictionary<string, string> target)
    {
        foreach (var resourceName in assembly.GetManifestResourceNames())
        {
            if (!resourceName.EndsWith(".ftl", StringComparison.OrdinalIgnoreCase))
                continue;

            var markerIndex = resourceName.LastIndexOf(".Locales.", StringComparison.OrdinalIgnoreCase);
            if (markerIndex < 0)
                continue;

            var start = markerIndex + ".Locales.".Length;
            var localeCode = resourceName.Substring(start, resourceName.Length - start - ".ftl".Length);
            if (string.IsNullOrWhiteSpace(localeCode))
                continue;

            using var stream = assembly.GetManifestResourceStream(resourceName);
            if (stream is null)
                continue;

            using var reader = new StreamReader(stream);
            target[localeCode] = reader.ReadToEnd();
        }
    }

    private static void ReadDirectoryLocales(string baseDir, Dictionary<string, string> target)
    {
        var localesDir = Path.Combine(baseDir, "locales");
        if (!Directory.Exists(localesDir))
        {
            var upperDir = Path.Combine(baseDir, "Locales");
            if (!Directory.Exists(upperDir))
                return;
            localesDir = upperDir;
        }

        foreach (var file in Directory.EnumerateFiles(localesDir, "*.ftl", SearchOption.TopDirectoryOnly))
        {
            var localeCode = Path.GetFileNameWithoutExtension(file);
            if (string.IsNullOrWhiteSpace(localeCode) || target.ContainsKey(localeCode))
                continue;

            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            target[localeCode] = reader.ReadToEnd();
        }
    }

    private static ServiceProvider BuildExtensionContainer(
        CatalogExtensionEntry entry,
        LoadedExtensionModule module,
        RuntimeExtensionInfo extInfo,
        ExtensionHostServices host,
        CancellationToken appStopping)
    {
        var extId = entry.Id;
        var extServices = new ServiceCollection();

        extServices.AddSingleton<IDocuments>(host.Documents);
        extServices.AddSingleton<IEditors>(_ => host.UiHost.CreateEditors(extId));
        extServices.AddSingleton<IViewTabs>(_ => host.UiHost.CreateViewTabs(extId));
        extServices.AddSingleton<IToolWindows>(host.UiHost.ToolWindows);
        extServices.AddSingleton<IToolWindowContextResolver>(host.UiHost.ToolWindowContexts);
        extServices.AddSingleton<IDiagnostics>(host.Diagnostics);
        extServices.AddSingleton<IWorkspace>(_ => host.Workspaces.CreateScoped(extId));
        extServices.AddSingleton<IDialogs>(_ => host.UiHost.CreateDialogs(extId, entry.DisplayName));
        extServices.AddSingleton<IKnowledgeBase>(host.KnowledgeBase);
        extServices.AddSingleton<IClipboard>(host.UiHost.Clipboard);

        extServices.AddSingleton<ILoggerFactory>(_ => new ExtensionScopedLoggerFactory(extId, host.LoggerFactory));
        extServices.TryAdd(ServiceDescriptor.Singleton(typeof(ILogger<>), typeof(Logger<>)));
        extServices.AddSingleton<IRedactorProvider>(host.RedactorProvider);

        extServices.AddSingleton(TimeProvider.System);
        extServices.AddSingleton<IExtensionInfo>(extInfo);
        extServices.AddSingleton<IExtensionStorage>(extInfo.Storage);
        extServices.AddSingleton<IServiceBroker>(_ => host.ServiceBroker.CreateScoped(extId));
        extServices.AddSingleton<ISettings>(_ => host.Settings.CreateScoped(extId));
        extServices.AddSingleton<ILocalization>(_ => host.Localization.CreateScoped(extId));
        extServices.AddSingleton<ISecrets>(_ => host.Secrets.CreateScoped(extId));
        extServices.AddSingleton<INotifications>(_ => host.Notifications.CreateScoped(extId, generation: 1, appStopping));
        extServices.AddSingleton<IUriCallbacks>(_ => host.UriCallbacks.CreateScoped(extId));
        extServices.AddSingleton<IAccounts>(_ => host.Accounts.CreateScoped(extId));
        extServices.AddSingleton<IFilePicker>(_ => new ExtensionFilePicker(
            extId,
            entry.DisplayName,
            host.UiHost.FilePickerPrompts,
            host.FileSystems));

        module.Configure(extServices);

        return extServices.BuildServiceProvider(
#if DEBUG
            new ServiceProviderOptions
            {
                ValidateScopes = true,
                ValidateOnBuild = true
            }
#else
            new ServiceProviderOptions()
#endif
        );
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
            UnregisterHostResources(inst.Entry.Id);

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
            UnregisterHostResources(inst.Entry.Id);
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

    private void UnregisterHostResources(ExtensionId id)
    {
        if (services is null)
            return;

        services.ServiceBroker.UnregisterOwner(id);
        services.Contributions.Unmount(id);
        services.Settings.UnregisterOwner(id);
        services.FileSystems.UnregisterOwner(id);
        services.KnowledgeIndex.UnregisterOwner(id);
        services.Localization.UnmountResources(id);
        services.UriCallbacks.RevokeAllForExtension(id);
        services.Notifications.DeactivateOwnerGeneration(id, generation: 1);
        services.Diagnostics.ClearOwner(id);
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
        ExtensionHostServices host,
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
                using var stopCts = new CancellationTokenSource(TimeSpan.FromSeconds(1));
                await startedHostedServices[i].StopAsync(stopCts.Token).ConfigureAwait(false);
            }
            catch
            {
            }
        }

        if (mountedRpc)
            host.ServiceBroker.UnregisterOwner(id);
        if (mountedContributions)
        {
            host.Contributions.Unmount(id);
            host.Settings.UnregisterOwner(id);
        }
        if (mountedFileSystems)
            host.FileSystems.UnregisterOwner(id);
        if (mountedKnowledge)
            host.KnowledgeIndex.UnregisterOwner(id);
        if (mountedLocales)
            host.Localization.UnmountResources(id);

        host.UriCallbacks.RevokeAllForExtension(id);
        host.Notifications.DeactivateOwnerGeneration(id, generation: 1);
        host.Diagnostics.ClearOwner(id);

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

    private sealed class ExtensionScopedLoggerFactory(ExtensionId extensionId, ILoggerFactory inner) : ILoggerFactory
    {
        private readonly KeyValuePair<string, object?>[] _scope = [new("extension.id", extensionId.Value)];

        public void AddProvider(ILoggerProvider provider) { }

        public ILogger CreateLogger(string categoryName) =>
            new ExtensionScopedLogger(inner.CreateLogger(categoryName), _scope);

        public void Dispose() { }

        private sealed class ExtensionScopedLogger(ILogger target, KeyValuePair<string, object?>[] scope) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => target.BeginScope(state);
            public bool IsEnabled(LogLevel logLevel) => target.IsEnabled(logLevel);

            public void Log<TState>(
                LogLevel logLevel,
                EventId eventId,
                TState state,
                Exception? exception,
                Func<TState, Exception?, string> formatter)
            {
                if (!target.IsEnabled(logLevel))
                    return;

                using (target.BeginScope(scope))
                    target.Log(logLevel, eventId, state, exception, formatter);
            }
        }
    }
}
