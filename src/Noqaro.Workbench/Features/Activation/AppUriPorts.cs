using Noqaro.Workbench.Extensibility;
using Noqaro.Extensibility;

namespace Noqaro.Workbench.Activation;

public sealed record UriInstallDecision(bool Confirmed);

public sealed record UriManageDecision(bool Confirmed, bool PurgeData = false);

public interface IAppUriNavigationPort
{
    Task FocusWindowAsync(CancellationToken cancellationToken = default);
    Task OpenExtensionsViewAsync(ExtensionId? focusExtensionId, CancellationToken cancellationToken = default);
}

public interface IAppUriConfirmationPort
{
    Task<UriInstallDecision> ConfirmInstallPackageAsync(
        ExtensionManifest manifest,
        string packagePath,
        CancellationToken cancellationToken = default);

    Task<UriInstallDecision> ConfirmLinkDirectoryAsync(
        ExtensionManifest manifest,
        string directoryPath,
        CancellationToken cancellationToken = default);

    Task<UriInstallDecision> ConfirmReplaceExtensionAsync(
        ExtensionManifest existing,
        ExtensionManifest incoming,
        CancellationToken cancellationToken = default);

    Task<UriManageDecision> ConfirmManageExtensionAsync(
        ExtensionRecord record,
        ExtensionManageAction action,
        CancellationToken cancellationToken = default);

    Task<bool> ConfirmExtensionCallbackAsync(
        ExtensionRecord record,
        UriCallbackContext context,
        CancellationToken cancellationToken = default);

    Task ShowUriNoticeAsync(
        string title,
        string message,
        MessageKind kind,
        CancellationToken cancellationToken = default);
}

public interface IUriProtocolRegistrar
{
    ProtocolRegistrationStatus GetStatus();
    ProtocolRegistrationResult Register();
    ProtocolRegistrationResult Unregister();
}

public sealed class NoopUriProtocolRegistrar : IUriProtocolRegistrar
{
    private NoopUriProtocolRegistrar() { }
    public static NoopUriProtocolRegistrar Instance { get; } = new();

    public ProtocolRegistrationStatus GetStatus() => new(
        IsSupported: false,
        IsRegistered: false,
        Detail: "OS protocol registration is disabled in headless or unsupported environments.");

    public ProtocolRegistrationResult Register() =>
        new ProtocolRegistrationUnsupported("OS protocol registration is not available on this platform or mode.");

    public ProtocolRegistrationResult Unregister() =>
        new ProtocolRegistrationUnsupported("OS protocol registration is not available on this platform or mode.");
}
