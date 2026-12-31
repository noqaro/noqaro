using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Reflection;
using Microsoft.Extensions.Compliance.Redaction;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Noqaro.Extensibility;
using Noqaro.Kernel.Accounts;
using Noqaro.Kernel.Activation;
using Noqaro.Kernel.Commands;
using Noqaro.Kernel.Diagnostics;
using Noqaro.Kernel.Documents;
using Noqaro.Kernel.Extensibility;
using Noqaro.Kernel.FileSystem;
using Noqaro.Kernel.Knowledge;
using Noqaro.Kernel.Localization;
using Noqaro.Kernel.Logging;
using Noqaro.Kernel.Messaging;
using Noqaro.Kernel.Notifications;
using Noqaro.Kernel.Privacy;
using Noqaro.Kernel.Secrets;
using Noqaro.Kernel.Settings;
using Noqaro.Kernel.Workspaces;
using R3;
using Zio;

namespace Noqaro.Kernel;

public sealed record KernelStartupState(
    UiState UiState,
    ImmutableArray<AccountAccessGrant> AccountGrants,
    VaultStartupState Vault,
    byte[] DeviceIdentitySeed,
    ImmutableArray<(string Source, Exception Error)> LoadWarnings)
{
    public static async Task<KernelStartupState> LoadAsync(
        AppHome home,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(home);
        var warnings = new ConcurrentBag<(string Source, Exception Error)>();
        var uiStateTask = UiStateStore.LoadAsync(home, cancellationToken);
        var grantsTask = AccountGrantStore.LoadGrantsAsync(
            home,
            logger: null,
            cancellationToken,
            ex => warnings.Add(("account-grants.json", ex)));
        var vaultTask = SecretVault.LoadStartupStateAsync(home, cancellationToken);
        var seedTask = DeviceIdentityService.LoadOrCreateSeedAsync(home, cancellationToken);

        await Task.WhenAll(uiStateTask, grantsTask, vaultTask, seedTask).ConfigureAwait(false);
        return new KernelStartupState(
            await uiStateTask.ConfigureAwait(false),
            await grantsTask.ConfigureAwait(false),
            await vaultTask.ConfigureAwait(false),
            await seedTask.ConfigureAwait(false),
            [.. warnings]);
    }
}

public sealed record KernelOptions(
    ProductIdentity Product,
    Assembly? BuiltInAssembly = null,
    ImmutableArray<Assembly> HostContributionAssemblies = default,
    ImmutableArray<Assembly> BundledExtensions = default,
    TimeSpan ExtensionActivationTimeout = default,
    Func<int, string>? FormatSearchLimitExceeded = null,
    Func<FavoritePlaceLabels>? PlaceLabelsProvider = null,
    Action<LocalizationService>? MountBuiltInLocales = null,
    Action<IServiceCollection>? ConfigureServices = null)
{
    public Assembly EffectiveBuiltInAssembly => BuiltInAssembly ?? typeof(KernelHost).Assembly;

    public ImmutableArray<Assembly> EffectiveHostContributionAssemblies =>
        HostContributionAssemblies.IsDefault
            ? (BuiltInAssembly is not null ? [BuiltInAssembly] : [])
            : HostContributionAssemblies;

    public ImmutableArray<Assembly> BundledExtensions { get; init; } =
        BundledExtensions.IsDefault ? [] : BundledExtensions;
}

public static class KernelServiceCollectionExtensions
{
    private static readonly UPath SettingsFilePath = UPath.Root / "settings.json";

    public static IServiceCollection AddNoqaroKernel(
        this IServiceCollection services,
        KernelOptions options)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(options);

        var product = options.Product;
        var builtInAssembly = options.EffectiveBuiltInAssembly;
        var hostAssemblies = options.EffectiveHostContributionAssemblies;

        services.TryAddSingleton(product);
        services.TryAddSingleton(sp => new AppHome(AppHome.ResolveRootPath(sp.GetRequiredService<ProductIdentity>())));
        services.TryAddSingleton(new ExtensionHostOptions(
            builtInAssembly,
            ContributionRegistration.ExtractContributedIds(hostAssemblies),
            options.BundledExtensions,
            options.ExtensionActivationTimeout));
        services.TryAddSingleton<ExtensionRegistry>();

        var initialHostSets = ContributionRegistration.ConfigureAndBuildHostSets(
            services,
            hostAssemblies,
            builtInAssembly,
            product.UriScheme);

        services.AddSingleton(sp =>
        {
            var registry = new ContributionRegistry(sp);
            registry.MountAll(initialHostSets);
            return registry;
        });

        services.TryAddSingleton<IUiDispatcher>(ImmediateUiDispatcher.Instance);
        services.TryAddSingleton<IHostNavigator>(NullHostNavigator.Instance);
        services.TryAddSingleton<ISecretPrompts>(NullSecretPrompts.Instance);
        services.TryAddSingleton<IAccountPrompts>(NullAccountPrompts.Instance);
        services.TryAddSingleton<IUriPrompts>(NullUriPrompts.Instance);
        services.TryAddSingleton<IKnowledgePrompts>(NullKnowledgePrompts.Instance);
        services.TryAddSingleton<IWorkspaceCloseGuard>(AllowAllWorkspaceCloseGuard.Instance);
        services.TryAddSingleton<IExtensionUiHost>(NullExtensionUiHost.Instance);
        services.TryAddSingleton<IProtocolRegistrar>(sp => ProtocolRegistration.CreateDefault(sp.GetRequiredService<ProductIdentity>()));
        services.TryAddSingleton<IContextMenuRegistrar>(sp => ContextMenuRegistration.CreateDefault(sp.GetRequiredService<ProductIdentity>()));

        services.TryAddSingleton<LogRedactorProvider>();
        services.TryAddSingleton<IRedactorProvider>(sp => sp.GetRequiredService<LogRedactorProvider>());
        services.TryAddSingleton(sp => new LogService(
            sp.GetRequiredService<AppHome>().Logs,
            sp.GetRequiredService<ProductIdentity>()));
        services.TryAddSingleton<LogArchiveReader>();
        services.AddSingleton<ILoggerProvider>(sp => sp.GetRequiredService<LogService>());
        services.AddLogging(builder => builder.SetMinimumLevel(LogLevel.Trace));

        services.TryAddSingleton(sp => new UiStateStore(
            sp.GetRequiredService<AppHome>(),
            sp.GetService<KernelStartupState>()?.UiState));

        services.TryAddSingleton(sp => new SettingsFileStore(sp.GetRequiredService<AppHome>()));
        services.TryAddSingleton(sp =>
        {
            var home = sp.GetRequiredService<AppHome>();
            var settingsSvc = new SettingsService(
                sp.GetRequiredService<SettingsFileStore>(),
                sp.GetRequiredService<ILogger<SettingsService>>(),
                hasUnsavedSettingsDocument: () =>
                {
                    var docs = sp.GetService<IDocuments>();
                    if (docs is null || home.ToPhysicalPath(AppHomeLayout.ConfigZone, SettingsFilePath) is not { } physicalPath)
                        return false;

                    var settingsUri = ResourceUri.FromLocalPath(physicalPath);
                    var fsRegistry = sp.GetService<FileSystemRegistry>();
                    foreach (var doc in docs.OpenDocuments.CurrentValue)
                    {
                        if (!doc.IsDirty)
                            continue;

                        if (fsRegistry is not null
                            ? fsRegistry.AreSameResource(doc.Resource, settingsUri)
                            : doc.Resource == settingsUri)
                        {
                            return true;
                        }
                    }
                    return false;
                });

            settingsSvc.RegisterDefinitions(KernelSettings.All);
            settingsSvc.RegisterDefinitions(LoggingSettings.All);
            settingsSvc.RegisterDefinitions(PrivacySettings.All);
            settingsSvc.RegisterDefinitions(sp.GetRequiredService<ContributionRegistry>().Current.SettingDefinitions);
            return settingsSvc;
        });
        services.TryAddSingleton<ISettings>(sp => sp.GetRequiredService<SettingsService>());

        services.TryAddSingleton(sp => new LocalizationService(
            sp.GetRequiredService<ILogger<LocalizationService>>()));
        services.TryAddSingleton<ILocalization>(sp => sp.GetRequiredService<LocalizationService>());

        services.TryAddSingleton(sp => new FileSystemRegistry(
            registerBuiltIns: true,
            physicalMaxSearchEntries: () => sp.GetRequiredService<ISettings>().Get(KernelSettings.WorkspaceSearchMaxEntries),
            physicalRejectedReasonFormatter: options.FormatSearchLimitExceeded,
            preferredProvidersGetter: () => sp.GetRequiredService<ISettings>().Get(KernelSettings.FileSystemProviders),
            preferredProvidersSetter: (updated, ct) => sp.GetRequiredService<ISettings>().SetAsync(KernelSettings.FileSystemProviders, updated, ct),
            placeLabelsProvider: options.PlaceLabelsProvider));

        services.TryAddSingleton<ResourceStorage>();
        services.TryAddSingleton<ResourceWatcher>();
        services.TryAddSingleton(sp => new WorkspaceCatalogStore(sp.GetRequiredService<AppHome>()));
        services.TryAddSingleton(sp => new WorkspaceSessionStore(sp.GetRequiredService<AppHome>()));
        services.TryAddSingleton(sp => new DocumentRecoveryStore(sp.GetRequiredService<AppHome>()));

        services.TryAddSingleton(sp => new KeyBindingService(
            sp.GetRequiredService<SettingsService>(),
            sp.GetRequiredService<ContributionRegistry>()));
        services.TryAddSingleton(sp => new EditorAssociations(sp.GetRequiredService<ISettings>()));
        services.TryAddSingleton(sp => new UriCallbackRegistry(sp.GetRequiredService<ProductIdentity>()));

        services.TryAddSingleton(sp => new ServiceBroker(
            inspectPayloadsAsJson: () => sp.GetRequiredService<ISettings>().Get(KernelSettings.DeveloperMode)));
        services.TryAddSingleton<IServiceBroker>(sp => sp.GetRequiredService<ServiceBroker>());

        services.TryAddSingleton<DocumentService>();
        services.TryAddSingleton<IDocuments>(sp => sp.GetRequiredService<DocumentService>());
        services.TryAddSingleton<EditorResolver>();
        services.TryAddSingleton<DiagnosticService>();
        services.TryAddSingleton<IDiagnostics>(sp => sp.GetRequiredService<DiagnosticService>());
        services.TryAddSingleton<NotificationService>();
        services.TryAddSingleton<INotifications>(sp => sp.GetRequiredService<NotificationService>());

        services.TryAddSingleton(sp =>
        {
            var index = new KnowledgeIndex();
            var hostKbDir = Path.Combine(AppContext.BaseDirectory, "Knowledge");
            if (Directory.Exists(hostKbDir))
            {
                var prod = sp.GetRequiredService<ProductIdentity>();
                index.RegisterSource(new DirectoryKnowledgeContentSource(
                    HostContract.WorkbenchOwner,
                    prod.DisplayName,
                    ownerVersion: null,
                    isHostOwner: true,
                    hostKbDir));
            }
            return index;
        });

        services.TryAddSingleton<CommandService>();
        services.TryAddSingleton<ShortcutRouter>();
        services.TryAddSingleton<KnowledgeService>();
        services.TryAddSingleton<IKnowledgeBase>(sp => sp.GetRequiredService<KnowledgeService>());

        services.TryAddSingleton(sp => new DeviceIdentityService(
            sp.GetRequiredService<AppHome>(),
            sp.GetRequiredService<ProductIdentity>(),
            sp.GetRequiredService<SettingsService>(),
            sp.GetRequiredService<ILogger<DeviceIdentityService>>(),
            sp.GetService<KernelStartupState>()?.DeviceIdentitySeed
                ?? DeviceIdentityService.LoadOrCreateSeedAsync(sp.GetRequiredService<AppHome>()).GetAwaiter().GetResult()));

        services.TryAddSingleton(sp =>
        {
            var registry = sp.GetRequiredService<ExtensionRegistry>();
            var localization = sp.GetRequiredService<ILocalization>();
            return new SecretVault(
                sp.GetRequiredService<AppHome>(),
                sp.GetRequiredService<ISecretPrompts>(),
                id => registry.ResolveDisplayName(id, localization),
                sp.GetRequiredService<ISettings>(),
                KernelSettings.VaultAutoLockTimeout,
                initialState: sp.GetService<KernelStartupState>()?.Vault ?? default);
        });

        services.TryAddSingleton(sp => new AccountGrantStore(
            sp.GetRequiredService<AppHome>(),
            sp.GetRequiredService<ILogger<AccountGrantStore>>(),
            sp.GetService<KernelStartupState>()?.AccountGrants ?? default));

        services.TryAddSingleton(sp =>
        {
            var registry = sp.GetRequiredService<ExtensionRegistry>();
            var localization = sp.GetRequiredService<LocalizationService>();
            return new AccountService(
                sp.GetRequiredService<ContributionRegistry>(),
                sp.GetRequiredService<AccountGrantStore>(),
                sp.GetRequiredService<IAccountPrompts>(),
                localization,
                id => registry.ResolveDisplayName(id, localization),
                sp.GetRequiredService<ILogger<AccountService>>());
        });
        services.TryAddSingleton<IAccounts>(sp => sp.GetRequiredService<AccountService>());

        services.TryAddSingleton<WorkspaceAccessPolicy>();
        services.TryAddSingleton<PathVariableService>();
        services.TryAddSingleton(sp =>
        {
            var registry = sp.GetRequiredService<ExtensionRegistry>();
            return new WorkspaceService(
                sp.GetRequiredService<AppHome>(),
                sp.GetRequiredService<FileSystemRegistry>(),
                sp.GetRequiredService<IDocuments>(),
                sp.GetRequiredService<IWorkspaceCloseGuard>(),
                sp.GetRequiredService<ResourceWatcher>(),
                sp.GetRequiredService<PathVariableService>(),
                sp.GetRequiredService<WorkspaceAccessPolicy>(),
                sp.GetRequiredService<ILogger<WorkspaceService>>(),
                sp.GetRequiredService<WorkspaceCatalogStore>(),
                sp.GetRequiredService<WorkspaceSessionStore>(),
                registry.ResolveSchemeProvider);
        });
        services.TryAddSingleton<IWorkspace>(sp =>
            sp.GetRequiredService<WorkspaceService>().CreateScoped(HostContract.WorkbenchOwner));
        services.TryAddSingleton<WorkspaceFileService>();
        services.TryAddSingleton<WorkspaceSearchService>();

        services.TryAddSingleton<IFilePicker>(sp => new ExtensionFilePicker(
            HostContract.WorkbenchOwner,
            HostContract.WorkbenchDisplayName,
            sp.GetRequiredService<IExtensionUiHost>().FilePickerPrompts,
            sp.GetRequiredService<FileSystemRegistry>()));

        services.TryAddSingleton<ExtensionHostServices>();
        services.TryAddSingleton(sp => new ExtensionService(
            sp.GetRequiredService<ExtensionRegistry>(),
            sp.GetRequiredService<ExtensionHostServices>()));

        services.TryAddSingleton<UriRouter>();

        options.ConfigureServices?.Invoke(services);
        return services;
    }

    public static async Task<KernelSession> InitializeKernelAsync(
        this IServiceProvider provider,
        Action<LocalizationService>? mountBuiltInLocales = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(provider);

        var bindingLifetime = new LifetimeDefinition();

        if (provider.GetService<KernelStartupState>() is { LoadWarnings.IsEmpty: false } startupState)
        {
            var logger = provider.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(KernelHost));
            foreach (var (source, error) in startupState.LoadWarnings)
                logger.LogWarning(error, "Failed to load startup state from {Source}; falling back to defaults.", source);
        }

        var settings = provider.GetRequiredService<SettingsService>();
        await settings.InitializeAsync(cancellationToken).ConfigureAwait(false);

        var logService = provider.GetRequiredService<LogService>();
        var redactorProvider = provider.GetRequiredService<LogRedactorProvider>();
        logService.BindSettings(settings, redactorProvider).AttachTo(bindingLifetime.Lifetime);

        var localization = provider.GetRequiredService<LocalizationService>();
        localization.BindPreference(settings.Observe(KernelSettings.Language).AsObservable()).AttachTo(bindingLifetime.Lifetime);
        mountBuiltInLocales?.Invoke(localization);

        await provider.GetRequiredService<AccountService>()
            .RefreshAllAsync(cancellationToken).ConfigureAwait(false);
        await provider.GetRequiredService<WorkspaceService>()
            .InitializeAsync(cancellationToken).ConfigureAwait(false);

        return new KernelSession(provider, bindingLifetime);
    }
}

public sealed class KernelSession(IServiceProvider services, LifetimeDefinition bindingLifetime) : IAsyncDisposable, IDisposable
{
    private int _disposed;

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        bindingLifetime.Terminate();
        services.GetService<ResourceWatcher>()?.Dispose();
        services.GetService<SettingsFileStore>()?.Dispose();

        if (services.GetService<ExtensionService>() is { } extensions)
            await extensions.DisposeAsync().ConfigureAwait(false);

        if (services.GetService<DocumentService>() is { } documents)
            await documents.DisposeAsync().ConfigureAwait(false);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        bindingLifetime.Terminate();
        services.GetService<ResourceWatcher>()?.Dispose();
        services.GetService<SettingsFileStore>()?.Dispose();
        services.GetService<ExtensionService>()?.Dispose();
        if (services.GetService<DocumentService>() is { } documents)
            documents.DisposeAsync().AsTask().GetAwaiter().GetResult();
    }
}

public sealed class KernelHost : IAsyncDisposable, IDisposable
{
    private readonly AppHome _home;
    private readonly bool _ownsHome;
    private readonly ServiceProvider _services;
    private readonly KernelSession _session;
    private int _disposed;

    private KernelHost(
        AppHome home,
        bool ownsHome,
        ServiceProvider services,
        KernelSession session,
        ImmutableArray<(ExtensionId Id, Exception Error)> activationFailures)
    {
        _home = home;
        _ownsHome = ownsHome;
        _services = services;
        _session = session;
        ActivationFailures = activationFailures;
    }

    public AppHome Home => _home;
    public ServiceProvider Services => _services;
    public ImmutableArray<(ExtensionId Id, Exception Error)> ActivationFailures { get; }

    public ExtensionRegistry ExtensionRegistry => _services.GetRequiredService<ExtensionRegistry>();
    public ExtensionService Extensions => _services.GetRequiredService<ExtensionService>();
    public ContributionRegistry Contributions => _services.GetRequiredService<ContributionRegistry>();
    public SettingsService Settings => _services.GetRequiredService<SettingsService>();
    public LocalizationService Localization => _services.GetRequiredService<LocalizationService>();
    public FileSystemRegistry FileSystems => _services.GetRequiredService<FileSystemRegistry>();
    public ResourceStorage ResourceStorage => _services.GetRequiredService<ResourceStorage>();
    public DocumentService Documents => _services.GetRequiredService<DocumentService>();
    public WorkspaceService Workspaces => _services.GetRequiredService<WorkspaceService>();
    public CommandService Commands => _services.GetRequiredService<CommandService>();
    public KeyBindingService KeyBindings => _services.GetRequiredService<KeyBindingService>();
    public ServiceBroker ServiceBroker => _services.GetRequiredService<ServiceBroker>();
    public SecretVault Secrets => _services.GetRequiredService<SecretVault>();
    public AccountService Accounts => _services.GetRequiredService<AccountService>();
    public NotificationService Notifications => _services.GetRequiredService<NotificationService>();
    public DiagnosticService Diagnostics => _services.GetRequiredService<DiagnosticService>();
    public KnowledgeService Knowledge => _services.GetRequiredService<KnowledgeService>();
    public LogService Logs => _services.GetRequiredService<LogService>();
    public UriRouter UriRouter => _services.GetRequiredService<UriRouter>();

    public static Task<KernelHost> StartAsync(
        string homePath,
        KernelOptions options,
        CancellationToken cancellationToken = default) =>
        StartAsync(new AppHome(homePath), ownsHome: true, options, cancellationToken);

    public static async Task<KernelHost> StartAsync(
        AppHome home,
        bool ownsHome,
        KernelOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(home);
        ArgumentNullException.ThrowIfNull(options);

        var startupState = await KernelStartupState.LoadAsync(home, cancellationToken).ConfigureAwait(false);
        var services = new ServiceCollection();
        services.AddSingleton(home);
        services.AddSingleton(startupState);
        services.AddNoqaroKernel(options);

        var provider = services.BuildServiceProvider(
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

        KernelSession? session = null;
        try
        {
            session = await provider.InitializeKernelAsync(options.MountBuiltInLocales, cancellationToken).ConfigureAwait(false);
            var extensions = provider.GetRequiredService<ExtensionService>();
            var failures = await extensions.StartAsync(cancellationToken).ConfigureAwait(false);
            return new KernelHost(home, ownsHome, provider, session, failures);
        }
        catch
        {
            if (session is not null)
                await session.DisposeAsync().ConfigureAwait(false);
            await provider.DisposeAsync().ConfigureAwait(false);
            if (ownsHome)
                await home.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        await _session.DisposeAsync().ConfigureAwait(false);
        await _services.DisposeAsync().ConfigureAwait(false);
        if (_ownsHome)
            await _home.DisposeAsync().ConfigureAwait(false);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        _session.Dispose();
        _services.Dispose();
        if (_ownsHome)
            _home.DisposeAsync().AsTask().GetAwaiter().GetResult();
    }
}
