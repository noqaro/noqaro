using System.Collections.Immutable;
using Microsoft.Extensions.Compliance.Redaction;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Noqaro.Workbench.Accounts;
using Noqaro.Workbench.Activation;
using Noqaro.Workbench.Commands;
using Noqaro.Workbench.Documents;
using Noqaro.Workbench.Extensibility;
using Noqaro.Workbench.Features.Logging;
using Noqaro.Workbench.Features.Knowledge;
using Noqaro.Workbench.Features.Privacy;
using Noqaro.Workbench.Localization;
using Noqaro.Workbench.Notifications;
using Noqaro.Workbench.Platform;
using Noqaro.Workbench.Runtime;
using Noqaro.Workbench.Settings;
using Noqaro.Workbench.Chrome;
using Noqaro.Workbench.Workspace;
using Noqaro.Extensibility;
using Noqaro.Workbench.Features.Diagnostics;
using Noqaro.Workbench.FileSystem;
using Noqaro.Workbench.Home;

namespace Noqaro.Workbench;

public sealed record BuiltInHostSettings(
    Setting<LocalePreference> Language,
    Setting<ImmutableDictionary<CommandId, KeySequence?>> KeyboardBindings,
    Setting<ImmutableArray<EditorAssociationRule>> DocumentAssociations,
    Setting<Secrets.VaultAutoLockTimeout> VaultAutoLockTimeout,
    Setting<bool> DeveloperMode,
    Setting<ImmutableArray<string>> WorkspaceExcludes,
    Setting<ImmutableDictionary<string, string>> PathVariables,
    Setting<int> WorkspaceSearchMaxEntries,
    Setting<ImmutableDictionary<ResourceScheme, ExtensionId>>? FileSystemProviders = null);

public static class ApplicationServiceCollectionExtensions
{
    extension(IServiceCollection services)
    {
        public IServiceCollection AddNoqaroApplication(BuiltInHostSettings hostSettings)
        {
            ArgumentNullException.ThrowIfNull(hostSettings);

            services.TryAddSingleton(hostSettings);
            services.TryAddSingleton<WorkbenchRedactorProvider>();
            services.TryAddSingleton<IRedactorProvider>(sp => sp.GetRequiredService<WorkbenchRedactorProvider>());
            services.TryAddSingleton(sp => new WorkbenchLogService(
                sp.GetRequiredService<AppHome>().Logs,
                sp.GetRequiredService<ProductIdentity>()));
            services.TryAddSingleton<LogArchiveReader>();
            services.AddSingleton<ILoggerProvider>(sp => sp.GetRequiredService<WorkbenchLogService>());
            services.AddLogging(builder => builder.SetMinimumLevel(LogLevel.Trace));

            services.TryAddSingleton<KeyBindingCatalog>();
            services.TryAddSingleton(sp => new WorkbenchUiStateStore(
                sp.GetRequiredService<AppHome>(),
                sp.GetRequiredService<Hosting.WorkbenchStartupState>().UiState));
            services.TryAddSingleton<SettingsService>();
            services.TryAddSingleton<ISettings>(p => p.GetRequiredService<SettingsService>());
            services.AddSingleton<IExtensionLifecycleParticipant>(p => p.GetRequiredService<SettingsService>());
            services.TryAddSingleton<LoggingSettingsBridge>();

            services.TryAddSingleton(p => new KeyBindingService(
                p.GetRequiredService<SettingsService>(),
                p.GetRequiredService<KeyBindingCatalog>(),
                hostSettings.KeyboardBindings));

            services.TryAddSingleton(p => new EditorAssociations(
                p.GetRequiredService<ISettings>(),
                hostSettings.DocumentAssociations));

            services.TryAddSingleton(p => new LocalizationService(
                p.GetRequiredService<ISettings>(),
                hostSettings.Language,
                p.GetRequiredService<ILogger<LocalizationService>>()));
            services.TryAddSingleton<ILocalization>(p => p.GetRequiredService<LocalizationService>());

            services.TryAddSingleton(sp => new UriRouteTokenRegistry(sp.GetRequiredService<ProductIdentity>()));
            services.AddSingleton<IExtensionLifecycleParticipant>(sp => sp.GetRequiredService<UriRouteTokenRegistry>());

            services.TryAddSingleton(sp => new WorkbenchServiceBroker(
                inspectPayloadsAsJson: () => sp.GetRequiredService<ISettings>().Get(hostSettings.DeveloperMode)));
            services.TryAddSingleton<IServiceBroker>(sp => sp.GetRequiredService<WorkbenchServiceBroker>());

            services.TryAddSingleton<ExtensionStateStore>();

            services.TryAddSingleton(sp => new AccountGrantStore(
                sp.GetRequiredService<AppHome>(),
                sp.GetRequiredService<ILogger<AccountGrantStore>>(),
                sp.GetRequiredService<Hosting.WorkbenchStartupState>().AccountGrants));
            services.TryAddSingleton(sp => new AccountService(
                sp.GetRequiredService<ContributionRegistry>(),
                sp.GetRequiredService<AccountGrantStore>(),
                sp.GetRequiredService<IAccountConsentPort>(),
                sp.GetRequiredService<LocalizationService>(),
                sp.GetRequiredService<ExtensionStateStore>(),
                sp.GetRequiredService<ILogger<AccountService>>()));
            services.TryAddSingleton<IAccounts>(sp => sp.GetRequiredService<AccountService>());
            services.AddSingleton<IExtensionLifecycleParticipant>(sp => sp.GetRequiredService<AccountService>());

            services.TryAddSingleton<WorkbenchStore>();

            services.TryAddSingleton(sp => new AppUriDispatcher(
                sp.GetRequiredService<ContributionRegistry>(),
                sp.GetRequiredService<UriRouteTokenRegistry>(),
                sp.GetRequiredService<ExtensionManager>(),
                sp.GetRequiredService<FileSystemRegistry>(),
                sp.GetRequiredService<IAppUriNavigationPort>(),
                sp.GetRequiredService<IAppUriConfirmationPort>(),
                sp.GetRequiredService<ISettings>(),
                hostSettings.DeveloperMode,
                sp.GetRequiredService<ILogger<AppUriDispatcher>>(),
                sp.GetRequiredService<ProductIdentity>(),
                sp.GetRequiredService<IKnowledgeBase>()));

            services.TryAddSingleton<DocumentRegistry>();
            services.TryAddSingleton<IDocuments>(p => p.GetRequiredService<DocumentRegistry>());
            services.TryAddSingleton<EditorResolver>();
            services.TryAddSingleton<WorkbenchDiagnosticsService>();
            services.TryAddSingleton<IDiagnostics>(p => p.GetRequiredService<WorkbenchDiagnosticsService>());

            services.TryAddSingleton<NotificationService>();
            services.TryAddSingleton<INotifications>(p => p.GetRequiredService<NotificationService>());

            services.TryAddSingleton(sp =>
            {
                var catalog = new KnowledgeCatalog();
                string hostKbDir = Path.Combine(AppContext.BaseDirectory, "Knowledge");
                if (Directory.Exists(hostKbDir))
                {
                    var product = sp.GetRequiredService<ProductIdentity>();
                    catalog.RegisterSource(new DirectoryKnowledgeContentSource(
                        HostContract.WorkbenchOwner,
                        product.DisplayName,
                        ownerVersion: null,
                        isHostOwner: true,
                        hostKbDir));
                }
                return catalog;
            });
            services.AddSingleton<IExtensionLifecycleParticipant>(sp => sp.GetRequiredService<KnowledgeCatalog>());
            services.TryAddSingleton<KnowledgeService>();
            services.TryAddSingleton<IKnowledgeBase>(sp => sp.GetRequiredService<KnowledgeService>());
            services.TryAddSingleton(sp => new DeviceIdentityService(
                sp.GetRequiredService<AppHome>(),
                sp.GetRequiredService<ProductIdentity>(),
                sp.GetRequiredService<SettingsService>(),
                sp.GetRequiredService<ILogger<DeviceIdentityService>>(),
                sp.GetRequiredService<Hosting.WorkbenchStartupState>().DeviceIdentitySeed));

            services.TryAddSingleton(sp => new ExtensionHostBridge(
                sp.GetRequiredService<ContributionRegistry>(),
                sp.GetRequiredService<FileSystemRegistry>(),
                sp.GetRequiredService<LocalizationService>(),
                sp.GetRequiredService<KnowledgeCatalog>(),
                sp.GetRequiredService<SettingsService>(),
                sp.GetRequiredService<NotificationService>(),
                sp.GetRequiredService<Secrets.EnvelopeSecretVault>(),
                sp.GetRequiredService<UriRouteTokenRegistry>(),
                sp.GetRequiredService<WorkbenchServiceBroker>(),
                sp.GetRequiredService<AccountService>(),
                sp.GetRequiredService<IDocuments>(),
                sp.GetRequiredService<WorkspaceService>(),
                sp.GetRequiredService<IKnowledgeBase>(),
                sp.GetRequiredService<ILoggerFactory>(),
                sp.GetRequiredService<Editors.WorkbenchEditorsService>(),
                sp.GetRequiredService<Editors.WorkbenchViewTabsService>(),
                sp.GetRequiredService<IToolWindows>(),
                sp.GetRequiredService<IDialogs>(),
                sp.GetRequiredService<IClipboard>(),
                sp.GetRequiredService<IFilePickerPort>(),
                sp.GetRequiredService<IRedactorProvider>(),
                sp.GetRequiredService<DeviceIdentityService>(),
                sp.GetRequiredService<Noqaro.Extensibility.Modules.IToolWindowContextResolver>(),
                sp.GetRequiredService<IDiagnostics>()));

            services.TryAddSingleton(sp => new ExtensionManager(
                sp.GetRequiredService<AppHome>(),
                sp.GetRequiredService<ProductIdentity>(),
                sp.GetRequiredService<ExtensionHostOptions>(),
                sp.GetRequiredService<ExtensionStateStore>(),
                sp.GetRequiredService<ExtensionHostBridge>(),
                sp.GetServices<IExtensionLifecycleParticipant>()));

            services.TryAddSingleton<CommandService>();
            services.TryAddSingleton<KeyboardShortcutRouter>();

            services.TryAddSingleton<WorkspaceAccessPolicy>();
            services.TryAddSingleton<PathVariableService>();
            services.TryAddSingleton<WorkspaceService>();
            services.TryAddSingleton<IWorkspace>(sp =>
                sp.GetRequiredService<WorkspaceService>().CreateScoped(HostContract.WorkbenchOwner));
            services.TryAddSingleton<WorkspaceFileService>();
            services.TryAddSingleton<WorkspaceFileSearchService>();
            services.TryAddSingleton<IFilePicker>(sp => new HostFilePicker(
                HostContract.WorkbenchOwner,
                new ScopedLocalizationKey(HostContract.WorkbenchOwner, L10n.ExtensionName),
                sp.GetRequiredService<IFilePickerPort>(),
                sp.GetRequiredService<FileSystemRegistry>()));

            return services;
        }
    }
}
