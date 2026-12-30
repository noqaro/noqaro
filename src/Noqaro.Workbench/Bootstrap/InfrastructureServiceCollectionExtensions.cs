using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

using Noqaro.Workbench.Activation;
using Noqaro.Workbench.Extensibility;
using Noqaro.Workbench.Secrets;
using Noqaro.Extensibility;
using Noqaro.Workbench.Configuration;
using Noqaro.Workbench.FileSystem;
using Noqaro.Workbench.Home;
using Noqaro.Workbench.Runtime;
using Noqaro.Workbench.Storage;
using Noqaro.Workbench.Workspace;

namespace Noqaro.Workbench;

public static class InfrastructureServiceCollectionExtensions
{
    extension(IServiceCollection services)
    {
        public IServiceCollection AddNoqaroInfrastructure(AppHome? home = null)
        {
            services.TryAddSingleton(sp => home ?? new AppHome(AppHome.ResolveRootPath(sp.GetRequiredService<ProductIdentity>())));
            services.TryAddSingleton(sp => new FileSystemRegistry(
                registerBuiltIns: true,
                physicalMaxSearchEntries: () =>
                    sp.GetRequiredService<ISettings>().Get(sp.GetRequiredService<BuiltInHostSettings>().WorkspaceSearchMaxEntries),
                physicalRejectedReasonFormatter: limit =>
                    sp.GetRequiredService<ILocalization>().Format(
                        L10n.WorkspaceSearchLimitExceeded,
                        ("limit", limit.ToString("N0"))),
                preferredProvidersGetter: () =>
                    sp.GetRequiredService<BuiltInHostSettings>().FileSystemProviders is { } fsProviders
                        ? sp.GetRequiredService<ISettings>().Get(fsProviders)
                        : System.Collections.Immutable.ImmutableDictionary<ResourceScheme, ExtensionId>.Empty,
                preferredProvidersSetter: (updated, ct) =>
                    sp.GetRequiredService<BuiltInHostSettings>().FileSystemProviders is { } fsProviders
                        ? sp.GetRequiredService<ISettings>().SetAsync(fsProviders, updated, ct)
                        : Task.CompletedTask,
                localization: sp.GetService<ILocalization>()));

            services.TryAddSingleton(sp =>
            {
                var metadata = sp.GetRequiredService<ExtensionStateStore>();
                var localization = sp.GetRequiredService<ILocalization>();
                return new EnvelopeSecretVault(
                    sp.GetRequiredService<AppHome>(),
                    sp.GetRequiredService<ISecretPromptPort>(),
                    id => metadata.ResolveDisplayName(id, localization),
                    sp.GetRequiredService<ISettings>(),
                    sp.GetRequiredService<BuiltInHostSettings>().VaultAutoLockTimeout,
                    initialState: sp.GetRequiredService<Hosting.WorkbenchStartupState>().Vault);
            });
            services.AddSingleton<IExtensionLifecycleParticipant>(sp => sp.GetRequiredService<EnvelopeSecretVault>());

            services.TryAddSingleton<VfsResourceStorage>();
            services.TryAddSingleton<VfsResourceWatcher>();
            services.TryAddSingleton(sp => new FileConfigurationStorage(sp.GetRequiredService<AppHome>()));
            services.TryAddSingleton(sp => new WorkspaceCatalogStorage(sp.GetRequiredService<AppHome>()));
            services.TryAddSingleton(sp => new WorkspaceStateStorage(sp.GetRequiredService<AppHome>()));
            services.TryAddSingleton(sp => new Documents.DocumentRecoveryStore(sp.GetRequiredService<AppHome>()));

            return services;
        }
    }
}
