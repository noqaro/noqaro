using Noqaro.Extensibility;

namespace Noqaro.Workbench.Accounts;

public interface IAccountConsentPort
{
    Task<bool> ConfirmExtensionAccessAsync(
        ExtensionId extensionId,
        string extensionDisplayName,
        AccountProviderId providerId,
        string providerDisplayName,
        string? reason,
        CancellationToken ct = default);
}

public sealed class DenyAllAccountConsentPort : IAccountConsentPort
{
    public static DenyAllAccountConsentPort Instance { get; } = new();

    private DenyAllAccountConsentPort() { }

    public Task<bool> ConfirmExtensionAccessAsync(
        ExtensionId extensionId,
        string extensionDisplayName,
        AccountProviderId providerId,
        string providerDisplayName,
        string? reason,
        CancellationToken ct = default) => Task.FromResult(false);
}
