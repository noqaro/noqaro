using System.Diagnostics;
using System.Runtime.Versioning;
using Noqaro.Workbench.Activation;
using Noqaro.Extensibility;

namespace Noqaro.Workbench.Platform.Linux.Activation;

[SupportedOSPlatform("linux")]
public sealed class LinuxUriProtocolRegistrar(string launchCommand, ProductIdentity product) : IUriProtocolRegistrar
{
    private readonly ProductIdentity _product = product;
    private readonly string _launchCommand = launchCommand.Replace("\"%1\"", "%u", StringComparison.Ordinal);

    private string DesktopFilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        ".local", "share", "applications", _product.LinuxDesktopFileName);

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
                Name={_product.LinuxDesktopDisplayName}
                Exec={_launchCommand}
                StartupNotify=false
                NoDisplay=true
                MimeType=x-scheme-handler/{_product.UriScheme};{_product.LinuxExtensionMimeType};
                """;
            File.WriteAllText(path, content);
            TryRunXdgMime("default", _product.LinuxDesktopFileName, $"x-scheme-handler/{_product.UriScheme}");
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
        catch (Exception)
        {
        }
    }
}
