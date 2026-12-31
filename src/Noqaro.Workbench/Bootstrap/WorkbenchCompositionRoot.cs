using System.Collections.Immutable;
using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Noqaro.Extensibility;
using Noqaro.Workbench.Features.Terminal;
using Noqaro.Workbench.Features.Localization;

namespace Noqaro.Workbench.Bootstrap;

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
            var hostAssemblies = assemblies is null ? HostContributionAssemblies : [.. assemblies];

            // Register Workbench UI implementations first so AddNoqaroKernel's TryAddSingleton fallbacks yield to them.
            services.AddNoqaroWorkbenchShell();
            services.AddNoqaroWorkbenchFeatures();
            services.TryAddSingleton<TerminalLauncher>();

            services.TryAddSingleton(sp => new WorkbenchProductInfoProvider(
                sp.GetRequiredService<ProductIdentity>(),
                launchOptions.LicenseTextProvider,
                launchOptions.NoticesTextProvider,
                launchOptions.VersionSourceAssembly));

            IServiceProvider? capturedProvider = null;
            services.AddNoqaroKernel(new KernelOptions(
                Product: product,
                BuiltInAssembly: WorkbenchExtension.Assembly,
                HostContributionAssemblies: hostAssemblies,
                BundledExtensions: launchOptions.BundledExtensions,
                FormatSearchLimitExceeded: limit =>
                    capturedProvider is not null
                        ? capturedProvider.GetRequiredService<ILocalization>().Format(
                            L10n.WorkspaceSearchLimitExceeded,
                            ("limit", limit.ToString("N0")))
                        : $"Workspace search limit exceeded ({limit:N0}).",
                PlaceLabelsProvider: () =>
                {
                    if (capturedProvider?.GetService<ILocalization>() is not { } loc)
                        return new FavoritePlaceLabels();

                    return new FavoritePlaceLabels(
                        Home: loc[L10n.PathPickerPlaceHome],
                        Desktop: loc[L10n.PathPickerPlaceDesktop],
                        Documents: loc[L10n.PathPickerPlaceDocuments],
                        Downloads: loc[L10n.PathPickerPlaceDownloads]);
                },
                MountBuiltInLocales: loc => WorkbenchLocales.MountBuiltIn(loc, product)));

            services.AddSingleton(sp =>
            {
                capturedProvider = sp;
                return new KernelProviderAnchor();
            });
        }
    }

    internal sealed class KernelProviderAnchor;
}
