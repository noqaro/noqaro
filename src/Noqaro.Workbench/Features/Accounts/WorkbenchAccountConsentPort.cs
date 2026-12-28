using Noqaro.Workbench.Accounts;
using Noqaro.Extensibility;

namespace Noqaro.Workbench.Features.Accounts;

internal sealed class WorkbenchAccountConsentPort(
    IDialogs dialogs,
    ILocalization localization) : IAccountConsentPort
{
    public Task<bool> ConfirmExtensionAccessAsync(
        ExtensionId extensionId,
        string extensionDisplayName,
        AccountProviderId providerId,
        string providerDisplayName,
        string? reason,
        CancellationToken ct = default)
    {
        var message = string.IsNullOrWhiteSpace(reason)
            ? localization.Format(
                L10n.AccountsConsentMessage,
                ("extension", extensionDisplayName),
                ("provider", providerDisplayName))
            : localization.Format(
                L10n.AccountsConsentMessageWithReason,
                ("extension", extensionDisplayName),
                ("provider", providerDisplayName),
                ("reason", reason));

        return dialogs.ConfirmAsync(
            message,
            localization[L10n.AccountsConsentTitle],
            localization[L10n.AccountsConsentAllow],
            localization[L10n.AccountsConsentDeny]);
    }
}
