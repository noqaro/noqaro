using System.Collections.Immutable;
using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Noqaro.Workbench.Commands;
using Noqaro.Workbench.Runtime;
using Noqaro.Workbench.Extensibility;
using Noqaro.Workbench.Platform;
using Noqaro.Workbench.Bootstrap;
using Noqaro.Workbench.Shell;
using Noqaro.Workbench.Shell.Windowing;

namespace Noqaro.Workbench.Hosting;

internal static class WorkbenchCompositionRoot
{
    internal static readonly ImmutableArray<Assembly> HostContributionAssemblies =
    [
        WorkbenchExtension.Assembly
    ];

    extension(IServiceCollection services)
    {
        internal void AddNoqaroWorkbench(
            WorkbenchLaunchOptions launchOptions,
            IEnumerable<Assembly>? assemblies = null)
        {
            ArgumentNullException.ThrowIfNull(launchOptions);
            var product = launchOptions.Product;
            var hostAssemblies = assemblies ?? HostContributionAssemblies;
            services.TryAddSingleton(product);
            services.TryAddSingleton(new ExtensionHostOptions(
                WorkbenchExtension.Assembly,
                ContributionRegistration.ExtractContributedIds(hostAssemblies),
                launchOptions.BundledExtensions));

            ContributionRegistration.AddContributions(
                services,
                hostAssemblies,
                WorkbenchExtension.Assembly,
                product.UriScheme);

            services.AddNoqaroPlatform();
            services.AddNoqaroApplication(WorkbenchSettings.HostSettings);
            services.AddNoqaroInfrastructure();

            services.TryAddSingleton(sp => new WorkbenchProductInfoProvider(
                sp.GetRequiredService<ProductIdentity>(),
                launchOptions.LicenseTextProvider,
                launchOptions.NoticesTextProvider,
                launchOptions.VersionSourceAssembly));

            services.AddNoqaroWorkbenchShell();
            services.AddNoqaroWorkbenchFeatures();
        }
    }
}

internal sealed record WorkbenchStartupState(
    Noqaro.Workbench.Home.WorkbenchUiState UiState,
    ImmutableArray<Noqaro.Workbench.Accounts.AccountAccessGrant> AccountGrants,
    Noqaro.Workbench.Secrets.VaultStartupState Vault,
    byte[] DeviceIdentitySeed,
    ImmutableArray<(string Source, Exception Error)> LoadWarnings)
{
    public static async Task<WorkbenchStartupState> LoadAsync(
        Noqaro.Workbench.Home.AppHome home,
        CancellationToken cancellationToken = default)
    {
        var warnings = new System.Collections.Concurrent.ConcurrentBag<(string Source, Exception Error)>();
        var uiStateTask = Noqaro.Workbench.Home.WorkbenchUiStateStore.LoadAsync(home, cancellationToken);
        var grantsTask = Noqaro.Workbench.Accounts.AccountGrantStore.LoadGrantsAsync(
            home,
            logger: null,
            cancellationToken,
            ex => warnings.Add(("account-grants.json", ex)));
        var vaultTask = Noqaro.Workbench.Secrets.EnvelopeSecretVault.LoadStartupStateAsync(home, cancellationToken);
        var seedTask = Noqaro.Workbench.Features.Privacy.DeviceIdentityService.LoadOrCreateSeedAsync(home, cancellationToken);

        await Task.WhenAll(uiStateTask, grantsTask, vaultTask, seedTask).ConfigureAwait(false);
        return new WorkbenchStartupState(
            await uiStateTask.ConfigureAwait(false),
            await grantsTask.ConfigureAwait(false),
            await vaultTask.ConfigureAwait(false),
            await seedTask.ConfigureAwait(false),
            [.. warnings]);
    }
}

internal static class ServiceProviderInitializationExtensions
{
    extension(IServiceProvider provider)
    {
        internal async Task InitializeAsync(CancellationToken cancellationToken = default)
        {
            var startupState = provider.GetRequiredService<WorkbenchStartupState>();
            if (!startupState.LoadWarnings.IsEmpty)
            {
                var logger = Microsoft.Extensions.Logging.LoggerFactoryExtensions.CreateLogger(
                    provider.GetRequiredService<Microsoft.Extensions.Logging.ILoggerFactory>(),
                    typeof(WorkbenchCompositionRoot));
                foreach (var (source, error) in startupState.LoadWarnings)
                    Microsoft.Extensions.Logging.LoggerExtensions.LogWarning(logger, error, "Failed to load startup state from {Source}; falling back to defaults.", source);
            }

            await provider.GetRequiredService<Noqaro.Workbench.Settings.SettingsService>()
                .InitializeAsync(cancellationToken).ConfigureAwait(false);
            _ = provider.GetRequiredService<Noqaro.Workbench.Features.Logging.LoggingSettingsBridge>();
            provider.GetRequiredService<Noqaro.Workbench.Localization.LocalizationService>().Initialize();
            await provider.GetRequiredService<Noqaro.Workbench.Accounts.AccountService>()
                .RefreshAllAsync(cancellationToken).ConfigureAwait(false);
            await provider.GetRequiredService<Noqaro.Workbench.Workspace.WorkspaceService>()
                .InitializeAsync(cancellationToken).ConfigureAwait(false);
        }
    }
}
