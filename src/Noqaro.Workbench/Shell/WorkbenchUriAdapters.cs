using Noqaro.Workbench.Activation;
using Noqaro.Workbench.Extensibility;
using Noqaro.Extensibility;
using Noqaro.Workbench.Shell.Threading;
using Noqaro.Workbench.Shell.Windowing;

namespace Noqaro.Workbench.Shell;

internal sealed class WorkbenchUriNavigationAdapter(
    WorkbenchWindowHost windowHost,
    IWorkbenchNavigator navigator,
    IUiDispatcher ui) : IAppUriNavigationPort
{
    public Task FocusWindowAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (windowHost.Window is null)
            return Task.CompletedTask;

        return (ui.InvokeAsync(windowHost.Activate));
    }

    public Task OpenExtensionsViewAsync(
        ExtensionId? focusExtensionId,
        CancellationToken cancellationToken = default) =>
        navigator.ShowExtensionsAsync(focusExtensionId, cancellationToken);
}

internal sealed class WorkbenchUriConfirmationAdapter(
    IDialogs dialogs,
    ILocalization localization,
    ProductIdentity product) : IAppUriConfirmationPort
{
    public async Task<UriInstallDecision> ConfirmInstallPackageAsync(
        ExtensionManifest manifest,
        string packagePath,
        CancellationToken cancellationToken = default)
    {
        var displayName = localization[manifest.DisplayName];
        var prompt = localization.Format(
            L10n.UriInstallMessage,
            ("name", displayName),
            ("id", manifest.Id.Value),
            ("version", manifest.Version),
            ("publisher", manifest.Publisher),
            ("path", packagePath));

        var confirmed = await dialogs
            .ConfirmAsync(
                prompt,
                localization.Format(L10n.UriInstallTitle, ("name", displayName)),
                localization[L10n.UriInstallConfirm],
                localization[L10n.CommonCancel])
            .ConfigureAwait(false);
        return new UriInstallDecision(confirmed);
    }

    public async Task<UriInstallDecision> ConfirmLinkDirectoryAsync(
        ExtensionManifest manifest,
        string directoryPath,
        CancellationToken cancellationToken = default)
    {
        var displayName = localization[manifest.DisplayName];
        var prompt = localization.Format(
            L10n.UriLinkMessage,
            ("name", displayName),
            ("id", manifest.Id.Value),
            ("version", manifest.Version),
            ("path", directoryPath));

        var confirmed = await dialogs
            .ConfirmAsync(
                prompt,
                localization.Format(L10n.UriLinkTitle, ("name", displayName)),
                localization[L10n.UriLinkConfirm],
                localization[L10n.CommonCancel])
            .ConfigureAwait(false);
        return new UriInstallDecision(confirmed);
    }

    public async Task<UriInstallDecision> ConfirmReplaceExtensionAsync(
        ExtensionManifest existing,
        ExtensionManifest incoming,
        CancellationToken cancellationToken = default)
    {
        var displayName = localization[existing.DisplayName];
        var title = localization.Format(L10n.ExtensionsReplaceTitle, ("name", displayName));
        var prompt = localization.Format(
            L10n.ExtensionsReplaceMessage,
            ("name", displayName),
            ("currentVersion", existing.Version),
            ("newVersion", incoming.Version));
        var confirmed = await dialogs
            .ConfirmAsync(
                prompt,
                title,
                localization[L10n.ExtensionsReplaceConfirm],
                localization[L10n.CommonCancel])
            .ConfigureAwait(false);
        return new UriInstallDecision(confirmed);
    }

    public async Task<UriManageDecision> ConfirmManageExtensionAsync(
        ExtensionRecord record,
        ExtensionManageAction action,
        CancellationToken cancellationToken = default)
    {
        var displayName = localization[record.DisplayName];
        var verb = action switch
        {
            ExtensionManageAction.Enable => localization[L10n.UriVerbEnable],
            ExtensionManageAction.Disable => localization[L10n.UriVerbDisable],
            ExtensionManageAction.Uninstall => localization[L10n.UriVerbUninstall],
            ExtensionManageAction.Unlink => localization[L10n.UriVerbUnlink],
            _ => throw new ArgumentOutOfRangeException(nameof(action), action, null)
        };
        var title = localization.Format(L10n.UriManageTitle, ("verb", verb), ("name", displayName));
        var prompt = action == ExtensionManageAction.Uninstall
            ? localization.Format(
                L10n.UriManageUninstallMessage,
                ("name", displayName),
                ("id", record.Id.Value),
                ("impact", string.Empty))
            : localization.Format(
                L10n.UriManageCleanMessage,
                ("verb", verb),
                ("name", displayName),
                ("id", record.Id.Value),
                ("impact", string.Empty));

        var confirmed = await dialogs
            .ConfirmAsync(prompt, title, verb, localization[L10n.CommonCancel])
            .ConfigureAwait(false);
        return new UriManageDecision(confirmed, PurgeData: false);
    }

    public Task<bool> ConfirmExtensionCallbackAsync(
        ExtensionRecord record,
        UriCallbackContext context,
        CancellationToken cancellationToken = default)
    {
        var displayName = localization[record.DisplayName];
        var pathDisplay = string.IsNullOrEmpty(context.RelativePath) ? "/" : "/" + context.RelativePath;
        var queryDisplay = string.IsNullOrEmpty(context.Query) ? localization[L10n.UriCallbackNone] : context.Query;
        var prompt = localization.Format(
            L10n.UriCallbackMessage,
            ("name", displayName),
            ("id", record.Id.Value),
            ("route", $"{product.UriScheme}://ext/{record.Id.Value}{pathDisplay}"),
            ("query", queryDisplay));

        return dialogs
            .ConfirmAsync(
                prompt,
                localization.Format(L10n.UriCallbackTitle, ("name", displayName)),
                localization[L10n.UriCallbackAllow],
                localization[L10n.UriCallbackDecline])
            ;
    }

    public Task ShowUriNoticeAsync(
        string title,
        string message,
        MessageKind kind,
        CancellationToken cancellationToken = default) =>
        dialogs.ShowMessageAsync(message, title, kind);
}
