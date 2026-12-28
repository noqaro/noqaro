using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Noqaro.Workbench.Activation;
using Noqaro.Workbench.Features.Terminal;
using Noqaro.Workbench.Platform.Activation;

namespace Noqaro.Workbench.Platform;

public static class PlatformServiceCollectionExtensions
{
    extension(IServiceCollection services)
    {
        public IServiceCollection AddNoqaroPlatform(string? executablePath = null)
        {
            services.Replace(ServiceDescriptor.Singleton<IUriProtocolRegistrar>(sp =>
                UriProtocolRegistration.CreateDefault(sp.GetRequiredService<ProductIdentity>(), executablePath)));
            services.Replace(ServiceDescriptor.Singleton<IShellContextMenuRegistrar>(sp =>
                ShellContextMenuRegistration.CreateDefault(sp.GetRequiredService<ProductIdentity>(), executablePath)));
            services.TryAddSingleton<TerminalLauncher>();
            return services;
        }
    }
}
