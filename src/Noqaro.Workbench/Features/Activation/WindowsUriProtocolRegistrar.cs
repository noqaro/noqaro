using System.Runtime.Versioning;
using Microsoft.Win32;
using Noqaro.Workbench.Activation;
using Noqaro.Extensibility;

namespace Noqaro.Workbench.Platform.Windows.Activation;

[SupportedOSPlatform("windows")]
public sealed class WindowsUriProtocolRegistrar : IUriProtocolRegistrar
{
    private readonly string _launchCommand;
    private readonly ProductIdentity _product;
    private readonly string _classesPrefix;

    public WindowsUriProtocolRegistrar(
        string launchCommand,
        ProductIdentity product,
        string classesRootSubKey = @"Software\Classes")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(launchCommand);
        ArgumentNullException.ThrowIfNull(product);
        ArgumentException.ThrowIfNullOrWhiteSpace(classesRootSubKey);
        _launchCommand = launchCommand;
        _product = product;
        _classesPrefix = classesRootSubKey.TrimEnd('\\');
    }

    public ProtocolRegistrationStatus GetStatus()
    {
        try
        {
            using var cmdKey = Registry.CurrentUser.OpenSubKey($@"{_classesPrefix}\{_product.UriScheme}\shell\open\command");
            var currentCommand = cmdKey?.GetValue(null) as string;
            var matches = string.Equals(currentCommand, _launchCommand, StringComparison.OrdinalIgnoreCase);

            using var extKey = Registry.CurrentUser.OpenSubKey($@"{_classesPrefix}\{HostContract.PackageFileExtension}");
            var progId = extKey?.GetValue(null) as string;
            var extMatches = string.Equals(progId, _product.ExtensionPackageProgId, StringComparison.Ordinal);

            return new ProtocolRegistrationStatus(
                IsSupported: true,
                IsRegistered: matches && extMatches,
                RegisteredCommand: currentCommand,
                Detail: matches && extMatches
                    ? $"Registered per-user handler under HKCU\\{_classesPrefix}."
                    : currentCommand is null
                        ? "Not registered for current user."
                        : $"Registered command differs ({currentCommand}).");
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException)
        {
            return new ProtocolRegistrationStatus(true, false, Detail: ex.Message);
        }
    }

    public ProtocolRegistrationResult Register()
    {
        try
        {
            using (var schemeKey = Registry.CurrentUser.CreateSubKey($@"{_classesPrefix}\{_product.UriScheme}"))
            {
                schemeKey.SetValue(null, _product.UriProtocolDescription, RegistryValueKind.String);
                schemeKey.SetValue("URL Protocol", string.Empty, RegistryValueKind.String);
            }

            using (var commandKey = Registry.CurrentUser.CreateSubKey($@"{_classesPrefix}\{_product.UriScheme}\shell\open\command"))
            {
                commandKey.SetValue(null, _launchCommand, RegistryValueKind.String);
            }

            using (var fileExtKey = Registry.CurrentUser.CreateSubKey($@"{_classesPrefix}\{HostContract.PackageFileExtension}"))
            {
                fileExtKey.SetValue(null, _product.ExtensionPackageProgId, RegistryValueKind.String);
            }

            using (var progIdKey = Registry.CurrentUser.CreateSubKey($@"{_classesPrefix}\{_product.ExtensionPackageProgId}"))
            {
                progIdKey.SetValue(null, _product.ExtensionPackageFriendlyName, RegistryValueKind.String);
            }

            using (var pkgCmdKey = Registry.CurrentUser.CreateSubKey($@"{_classesPrefix}\{_product.ExtensionPackageProgId}\shell\open\command"))
            {
                pkgCmdKey.SetValue(null, _launchCommand, RegistryValueKind.String);
            }

            return ProtocolRegistered.Instance;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            return new ProtocolRegistrationFailed(ex.Message);
        }
    }

    public ProtocolRegistrationResult Unregister()
    {
        try
        {
            Registry.CurrentUser.DeleteSubKeyTree($@"{_classesPrefix}\{_product.UriScheme}", throwOnMissingSubKey: false);
            Registry.CurrentUser.DeleteSubKeyTree($@"{_classesPrefix}\{HostContract.PackageFileExtension}", throwOnMissingSubKey: false);
            Registry.CurrentUser.DeleteSubKeyTree($@"{_classesPrefix}\{_product.ExtensionPackageProgId}", throwOnMissingSubKey: false);
            return ProtocolUnregistered.Instance;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            return new ProtocolRegistrationFailed(ex.Message);
        }
    }
}
