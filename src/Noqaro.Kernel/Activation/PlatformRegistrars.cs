using System.Diagnostics;
using System.Runtime.Versioning;
using System.Security;

using Microsoft.Win32;

namespace Noqaro.Kernel.Activation;

public sealed record ProtocolRegistered
{
    private ProtocolRegistered() { }
    public static ProtocolRegistered Instance { get; } = new();
}

public sealed record ProtocolUnregistered
{
    private ProtocolUnregistered() { }
    public static ProtocolUnregistered Instance { get; } = new();
}

public sealed record ProtocolRegistrationUnsupported(string Reason);
public sealed record ProtocolRegistrationFailed(string Reason);

public union ProtocolRegistrationResult(
    ProtocolRegistered,
    ProtocolUnregistered,
    ProtocolRegistrationUnsupported,
    ProtocolRegistrationFailed);

public sealed record ProtocolRegistrationStatus(
    bool IsSupported,
    bool IsRegistered,
    string? RegisteredCommand = null,
    string? Detail = null);

public interface IProtocolRegistrar
{
    ProtocolRegistrationStatus GetStatus();
    ProtocolRegistrationResult Register();
    ProtocolRegistrationResult Unregister();
}

public sealed class NoopProtocolRegistrar : IProtocolRegistrar
{
    private NoopProtocolRegistrar() { }
    public static NoopProtocolRegistrar Instance { get; } = new();

    public ProtocolRegistrationStatus GetStatus() => new(
        IsSupported: false,
        IsRegistered: false,
        Detail: "OS protocol registration is disabled in headless or unsupported environments.");

    public ProtocolRegistrationResult Register() =>
        new ProtocolRegistrationUnsupported("OS protocol registration is not available on this platform or mode.");

    public ProtocolRegistrationResult Unregister() =>
        new ProtocolRegistrationUnsupported("OS protocol registration is not available on this platform or mode.");
}

public static class ProtocolRegistration
{
    public static IProtocolRegistrar CreateDefault(ProductIdentity product, string? executablePath = null)
    {
        ArgumentNullException.ThrowIfNull(product);
        var launchCommand = ResolveLaunchCommand(product, executablePath);
        if (OperatingSystem.IsWindows())
            return new WindowsProtocolRegistrar(launchCommand, product);
        if (OperatingSystem.IsLinux())
            return new LinuxProtocolRegistrar(launchCommand, product);

        return NoopProtocolRegistrar.Instance;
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
                var entryAssembly = typeof(ProtocolRegistration).Assembly.Location;
                var appHostName = OperatingSystem.IsWindows()
                    ? $"{product.ExecutableBaseName}.exe"
                    : product.ExecutableBaseName;
                var appHostPath = Path.Combine(AppContext.BaseDirectory, appHostName);
                if (File.Exists(appHostPath))
                    return $"\"{appHostPath}\" \"%1\"";

                var appDll = Path.Combine(AppContext.BaseDirectory, $"{product.ExecutableBaseName}.dll");
                if (File.Exists(appDll))
                    return $"\"{processPath}\" \"{appDll}\" \"%1\"";

                if (!string.IsNullOrWhiteSpace(entryAssembly))
                    return $"\"{processPath}\" \"{entryAssembly}\" \"%1\"";
            }

            return $"\"{processPath}\" \"%1\"";
        }

        return $"\"{product.ExecutableBaseName}\" \"%1\"";
    }
}

[SupportedOSPlatform("windows")]
public sealed class WindowsProtocolRegistrar : IProtocolRegistrar
{
    private readonly string _launchCommand;
    private readonly ProductIdentity _product;
    private readonly string _classesPrefix;

    public WindowsProtocolRegistrar(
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
        catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException)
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
        catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException or IOException)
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
        catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException or IOException)
        {
            return new ProtocolRegistrationFailed(ex.Message);
        }
    }
}

[SupportedOSPlatform("linux")]
public sealed class LinuxProtocolRegistrar(string launchCommand, ProductIdentity product) : IProtocolRegistrar
{
    private readonly string _launchCommand = launchCommand.Replace("\"%1\"", "%u", StringComparison.Ordinal);

    private string DesktopFilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        ".local", "share", "applications", product.LinuxDesktopFileName);

    public ProtocolRegistrationStatus GetStatus()
    {
        var path = DesktopFilePath;
        if (!File.Exists(path))
            return new ProtocolRegistrationStatus(true, false, Detail: "Desktop handler entry not installed.");

        var text = File.ReadAllText(path);
        return new ProtocolRegistrationStatus(
            IsSupported: true,
            IsRegistered: text.Contains(_launchCommand, StringComparison.Ordinal),
            RegisteredCommand: _launchCommand,
            Detail: $"Desktop handler present at '{path}'.");
    }

    public ProtocolRegistrationResult Register()
    {
        try
        {
            var path = DesktopFilePath;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var content = $"""
                [Desktop Entry]
                Type=Application
                Name={product.LinuxDesktopDisplayName}
                Exec={_launchCommand}
                StartupNotify=false
                NoDisplay=true
                MimeType=x-scheme-handler/{product.UriScheme};{product.LinuxExtensionMimeType};
                """;
            File.WriteAllText(path, content);
            TryRunXdgMime("default", product.LinuxDesktopFileName, $"x-scheme-handler/{product.UriScheme}");
            return ProtocolRegistered.Instance;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new ProtocolRegistrationFailed(ex.Message);
        }
    }

    public ProtocolRegistrationResult Unregister()
    {
        try
        {
            if (File.Exists(DesktopFilePath))
                File.Delete(DesktopFilePath);
            return ProtocolUnregistered.Instance;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new ProtocolRegistrationFailed(ex.Message);
        }
    }

    private static void TryRunXdgMime(string action, string desktopFile, string mimeType)
    {
        try
        {
            using var proc = Process.Start(new ProcessStartInfo("xdg-mime", [action, desktopFile, mimeType])
            {
                CreateNoWindow = true,
                UseShellExecute = false
            });
            proc?.WaitForExit(1500);
        }
        catch
        {
        }
    }
}

public sealed record ContextMenuStatus(
    bool IsSupported,
    bool IsFileRegistered,
    bool HasOutdatedPath = false,
    string? RegisteredCommand = null,
    string? Detail = null);

public sealed record ContextMenuUpdated
{
    private ContextMenuUpdated() { }
    public static ContextMenuUpdated Instance { get; } = new();
}

public sealed record ContextMenuUnsupported(string Reason);
public sealed record ContextMenuFailed(string Reason);

public union ContextMenuResult(
    ContextMenuUpdated,
    ContextMenuUnsupported,
    ContextMenuFailed);

public interface IContextMenuRegistrar
{
    ContextMenuStatus GetStatus();
    ContextMenuResult SetFileMenu(bool enabled, string menuLabel);
}

public sealed class NoopContextMenuRegistrar : IContextMenuRegistrar
{
    private NoopContextMenuRegistrar() { }
    public static NoopContextMenuRegistrar Instance { get; } = new();

    public ContextMenuStatus GetStatus() => new(
        IsSupported: false,
        IsFileRegistered: false,
        Detail: "Explorer context menu integration is only available on Windows.");

    public ContextMenuResult SetFileMenu(bool enabled, string menuLabel) =>
        new ContextMenuUnsupported("Explorer context menu integration is not available on this platform.");
}

public static class ContextMenuRegistration
{
    public static IContextMenuRegistrar CreateDefault(ProductIdentity product, string? executablePath = null)
    {
        if (!OperatingSystem.IsWindows())
            return NoopContextMenuRegistrar.Instance;

        var fileCommand = ProtocolRegistration.ResolveLaunchCommand(product, executablePath);
        var iconSpec = ResolveIconSpec(fileCommand);
        return new WindowsContextMenuRegistrar(product, fileCommand, iconSpec);
    }

    public static string? ResolveIconSpec(string launchCommand)
    {
        if (!launchCommand.StartsWith('"'))
            return null;

        var closingQuote = launchCommand.IndexOf('"', 1);
        if (closingQuote <= 1)
            return null;

        var exePath = launchCommand[1..closingQuote];
        return exePath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
               !Path.GetFileName(exePath).Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase)
            ? $"\"{exePath}\",0"
            : null;
    }
}

[SupportedOSPlatform("windows")]
public sealed class WindowsContextMenuRegistrar : IContextMenuRegistrar
{
    private readonly string _fileCommand;
    private readonly string? _iconSpec;
    private readonly string _classesPrefix;
    private readonly string _verbKeyName;

    public WindowsContextMenuRegistrar(
        ProductIdentity product,
        string fileCommand,
        string? iconSpec = null,
        string classesRootSubKey = @"Software\Classes")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileCommand);
        ArgumentException.ThrowIfNullOrWhiteSpace(classesRootSubKey);

        _fileCommand = fileCommand;
        _iconSpec = iconSpec;
        _classesPrefix = classesRootSubKey.TrimEnd('\\');
        _verbKeyName = product.ExecutableBaseName;
    }

    private string FileKeyPath => $@"{_classesPrefix}\*\shell\{_verbKeyName}";

    public ContextMenuStatus GetStatus()
    {
        try
        {
            var fileCmd = ReadCommand(FileKeyPath);
            var hasFileKey = fileCmd is not null;
            var fileExact = string.Equals(fileCmd, _fileCommand, StringComparison.OrdinalIgnoreCase);

            return new ContextMenuStatus(
                IsSupported: true,
                IsFileRegistered: hasFileKey,
                HasOutdatedPath: hasFileKey && !fileExact,
                RegisteredCommand: fileCmd);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException)
        {
            return new ContextMenuStatus(true, false, Detail: ex.Message);
        }
    }

    public ContextMenuResult SetFileMenu(bool enabled, string menuLabel)
    {
        try
        {
            if (enabled)
            {
                ArgumentException.ThrowIfNullOrWhiteSpace(menuLabel);
                WriteVerb(FileKeyPath, menuLabel, _fileCommand);
            }
            else
            {
                Registry.CurrentUser.DeleteSubKeyTree(FileKeyPath, throwOnMissingSubKey: false);
            }

            return ContextMenuUpdated.Instance;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException or IOException)
        {
            return new ContextMenuFailed(ex.Message);
        }
    }

    private void WriteVerb(string verbPath, string label, string command)
    {
        using (var verbKey = Registry.CurrentUser.CreateSubKey(verbPath))
        {
            verbKey.SetValue(null, label, RegistryValueKind.String);
            if (!string.IsNullOrWhiteSpace(_iconSpec))
                verbKey.SetValue("Icon", _iconSpec, RegistryValueKind.String);
        }

        using var commandKey = Registry.CurrentUser.CreateSubKey($@"{verbPath}\command");
        commandKey.SetValue(null, command, RegistryValueKind.String);
    }

    private static string? ReadCommand(string verbPath)
    {
        using var cmdKey = Registry.CurrentUser.OpenSubKey($@"{verbPath}\command");
        return cmdKey?.GetValue(null) as string;
    }
}
