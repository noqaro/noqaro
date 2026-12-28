using Noqaro.Workbench.Activation;
using Noqaro.Workbench.Platform.Linux.Activation;
using Noqaro.Workbench.Platform.Windows.Activation;
using Noqaro.Extensibility;

namespace Noqaro.Workbench.Platform.Activation;

public static class UriProtocolRegistration
{
    public static IUriProtocolRegistrar CreateDefault(ProductIdentity product, string? executablePath = null)
    {
        ArgumentNullException.ThrowIfNull(product);
        var launchCommand = ResolveLaunchCommand(product, executablePath);
        if (OperatingSystem.IsWindows())
            return new WindowsUriProtocolRegistrar(launchCommand, product);
        if (OperatingSystem.IsLinux())
            return new LinuxUriProtocolRegistrar(launchCommand, product);

        return NoopUriProtocolRegistrar.Instance;
    }

    public static string ResolveLaunchCommand(ProductIdentity product, string? explicitExecutablePath = null)
    {
        ArgumentNullException.ThrowIfNull(product);
        if (!string.IsNullOrWhiteSpace(explicitExecutablePath))
            return $"\"{Path.GetFullPath(explicitExecutablePath)}\" \"%1\"";

        var processPath = Environment.ProcessPath;
        if (!string.IsNullOrWhiteSpace(processPath))
        {
            var fileName = Path.GetFileName(processPath);
            if (fileName.Equals("dotnet", StringComparison.OrdinalIgnoreCase) ||
                fileName.Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase))
            {
                var entryAssembly = typeof(UriProtocolRegistration).Assembly.Location;
                var appHostName = OperatingSystem.IsWindows()
                    ? $"{product.ExecutableBaseName}.exe"
                    : product.ExecutableBaseName;
                var appHostPath = Path.Combine(AppContext.BaseDirectory, appHostName);
                if (File.Exists(appHostPath))
                    return $"\"{appHostPath}\" \"%1\"";

                var workbenchDll = Path.Combine(AppContext.BaseDirectory, $"{product.ExecutableBaseName}.dll");
                if (File.Exists(workbenchDll))
                    return $"\"{processPath}\" \"{workbenchDll}\" \"%1\"";

                if (!string.IsNullOrWhiteSpace(entryAssembly))
                    return $"\"{processPath}\" \"{entryAssembly}\" \"%1\"";
            }

            return $"\"{processPath}\" \"%1\"";
        }

        return $"\"{product.ExecutableBaseName}\" \"%1\"";
    }
}
