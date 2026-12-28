using System.Runtime.Versioning;
using Microsoft.Win32;
using Noqaro.Extensibility;
using Noqaro.Workbench.Platform.Activation;

namespace Noqaro.Workbench.Activation;

public sealed record ShellContextMenuStatus(
    bool IsSupported,
    bool IsFileRegistered,
    bool HasOutdatedPath = false,
    string? RegisteredCommand = null,
    string? Detail = null);

public sealed record ShellContextMenuUpdated
{
    private ShellContextMenuUpdated() { }
    public static ShellContextMenuUpdated Instance { get; } = new();
}

public sealed record ShellContextMenuUnsupported(string Reason);
public sealed record ShellContextMenuFailed(string Reason);

public union ShellContextMenuResult(
    ShellContextMenuUpdated,
    ShellContextMenuUnsupported,
    ShellContextMenuFailed);

public interface IShellContextMenuRegistrar
{
    ShellContextMenuStatus GetStatus();
    ShellContextMenuResult SetFileMenu(bool enabled, string menuLabel);
}

public sealed class NoopShellContextMenuRegistrar : IShellContextMenuRegistrar
{
    private NoopShellContextMenuRegistrar() { }
    public static NoopShellContextMenuRegistrar Instance { get; } = new();

    public ShellContextMenuStatus GetStatus() => new(
        IsSupported: false,
        IsFileRegistered: false,
        Detail: "Explorer context menu integration is only available on Windows.");

    public ShellContextMenuResult SetFileMenu(bool enabled, string menuLabel) =>
        new ShellContextMenuUnsupported("Explorer context menu integration is not available on this platform.");
}

public static class ShellContextMenuRegistration
{
    public static IShellContextMenuRegistrar CreateDefault(ProductIdentity product, string? executablePath = null)
    {
        if (!OperatingSystem.IsWindows())
            return NoopShellContextMenuRegistrar.Instance;

        var fileCommand = UriProtocolRegistration.ResolveLaunchCommand(product, executablePath);
        var iconSpec = ResolveIconSpec(fileCommand);
        return new WindowsShellContextMenuRegistrar(product, fileCommand, iconSpec);
    }

    internal static string? ResolveIconSpec(string launchCommand)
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
public sealed class WindowsShellContextMenuRegistrar : IShellContextMenuRegistrar
{
    private readonly string _fileCommand;
    private readonly string? _iconSpec;
    private readonly string _classesPrefix;
    private readonly string _verbKeyName;

    public WindowsShellContextMenuRegistrar(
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

    public ShellContextMenuStatus GetStatus()
    {
        try
        {
            var fileCmd = ReadCommand(FileKeyPath);
            var hasFileKey = fileCmd is not null;
            var fileExact = string.Equals(fileCmd, _fileCommand, StringComparison.OrdinalIgnoreCase);

            return new ShellContextMenuStatus(
                IsSupported: true,
                IsFileRegistered: hasFileKey,
                HasOutdatedPath: hasFileKey && !fileExact,
                RegisteredCommand: fileCmd);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException)
        {
            return new ShellContextMenuStatus(true, false, Detail: ex.Message);
        }
    }

    public ShellContextMenuResult SetFileMenu(bool enabled, string menuLabel)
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

            return ShellContextMenuUpdated.Instance;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            return new ShellContextMenuFailed(ex.Message);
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
