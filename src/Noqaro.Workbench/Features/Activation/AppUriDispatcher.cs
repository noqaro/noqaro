using Microsoft.Extensions.Logging;
using System.Diagnostics.CodeAnalysis;
using Noqaro.Workbench.Extensibility;
using Noqaro.Workbench.FileSystem;
using Noqaro.Extensibility;

namespace Noqaro.Workbench.Activation;

public sealed class AppUriDispatcher(
    ContributionRegistry contributions,
    UriRouteTokenRegistry tokenRegistry,
    ExtensionManager extensionManager,
    FileSystemRegistry fileSystems,
    IAppUriNavigationPort navigation,
    IAppUriConfirmationPort confirmation,
    ISettings settings,
    Setting<bool> developerModeSetting,
    ILogger<AppUriDispatcher> logger,
    ProductIdentity product,
    IKnowledgeBase? knowledgeBase = null)
{
    private readonly ProductIdentity _product = product;

    public async Task<UriDispatchResult> DispatchUriAsync(string rawUri, CancellationToken cancellationToken = default)
    {
        var parseResult = AppUriParser.Parse(rawUri, _product.UriScheme);
        if (parseResult.Value is UriParseRejected rejected)
        {
            logger.LogWarning("Rejected malformed application URI: {Reason}", rejected.Reason);
            await confirmation.ShowUriNoticeAsync(
                $"Invalid {_product.DisplayName} Link",
                rejected.Reason,
                MessageKind.Warning,
                cancellationToken).ConfigureAwait(false);
            return new UriRejected(rejected.Reason);
        }

        var parsed = (UriParsed)parseResult.Value;
        return await DispatchIntentAsync(parsed.Intent, cancellationToken).ConfigureAwait(false);
    }

    public async Task<UriDispatchResult> DispatchIntentAsync(
        AppUriIntent intent,
        CancellationToken cancellationToken = default)
    {
        return intent switch
        {
            OpenExtensionsIntent open => await HandleOpenExtensionsAsync(open, cancellationToken).ConfigureAwait(false),
            OpenKnowledgeIntent openKb => await HandleOpenKnowledgeAsync(openKb, cancellationToken).ConfigureAwait(false),
            InstallExtensionPackageIntent install => await HandleInstallPackageAsync(install, cancellationToken).ConfigureAwait(false),
            LinkExtensionDirectoryIntent link => await HandleLinkDirectoryAsync(link, cancellationToken).ConfigureAwait(false),
            ManageExtensionIntent manage => await HandleManageAsync(manage, cancellationToken).ConfigureAwait(false),
            DelegateToExtensionIntent delegated => await HandleDelegatedExtensionAsync(delegated, cancellationToken).ConfigureAwait(false)
        };
    }

    private async Task<UriDispatchResult> HandleOpenKnowledgeAsync(
        OpenKnowledgeIntent intent,
        CancellationToken cancellationToken)
    {
        await navigation.FocusWindowAsync(cancellationToken).ConfigureAwait(false);
        if (knowledgeBase is not { } kb)
            return new UriTargetUnavailable("Knowledge base service is not available.");

        KnowledgeOpenResult openResult = await kb.OpenAsync(intent.TopicId, intent.Anchor)
            .ConfigureAwait(false);

        return openResult.Value switch
        {
            KnowledgeOpened => UriHandled.Instance,
            KnowledgeTopicNotFound notFound => new UriTargetUnavailable($"Knowledge topic '{notFound.TopicId}' was not found."),
            _ => UriHandled.Instance
        };
    }

    private async Task<UriDispatchResult> HandleOpenExtensionsAsync(
        OpenExtensionsIntent intent,
        CancellationToken cancellationToken)
    {
        await navigation.OpenExtensionsViewAsync(intent.FocusExtensionId, cancellationToken)
            .ConfigureAwait(false);
        return UriHandled.Instance;
    }

    private async Task<UriDispatchResult> HandleInstallPackageAsync(
        InstallExtensionPackageIntent intent,
        CancellationToken cancellationToken)
    {
        await navigation.FocusWindowAsync(cancellationToken).ConfigureAwait(false);

        if (!TryResolveLocalFilePath(intent.PackageUri, out var packagePath, out var pathError))
        {
            await confirmation.ShowUriNoticeAsync("Cannot Install Extension", pathError, MessageKind.Warning, cancellationToken)
                .ConfigureAwait(false);
            return new UriRejected(pathError);
        }

        ExtensionManifest manifest;
        try
        {
            manifest = await extensionManager.InspectPackageManifestAsync(packagePath, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException or InvalidDataException)
        {
            await confirmation.ShowUriNoticeAsync("Cannot Install Extension", ex.Message, MessageKind.Warning, cancellationToken)
                .ConfigureAwait(false);
            return new UriRejected(ex.Message);
        }

        var decision = await confirmation.ConfirmInstallPackageAsync(manifest, packagePath, cancellationToken)
            .ConfigureAwait(false);
        if (!decision.Confirmed)
            return UriCanceled.Instance;

        var installResult = await extensionManager.InstallPackageAsync(packagePath, overwrite: false, cancellationToken: cancellationToken)
            .ConfigureAwait(false);

        if (installResult.Value is ExtensionAlreadyExists exists)
        {
            var replaceDecision = await confirmation.ConfirmReplaceExtensionAsync(exists.Existing, exists.Incoming, cancellationToken)
                .ConfigureAwait(false);
            if (!replaceDecision.Confirmed)
                return UriCanceled.Instance;

            installResult = await extensionManager.InstallPackageAsync(packagePath, overwrite: true, cancellationToken: cancellationToken)
                .ConfigureAwait(false);
        }

        switch (installResult.Value)
        {
            case ExtensionInstallRejected rejected:
                await confirmation.ShowUriNoticeAsync("Install Rejected", rejected.Reason, MessageKind.Warning, cancellationToken)
                    .ConfigureAwait(false);
                return new UriRejected(rejected.Reason);

            case ExtensionStaged staged:
                await navigation.OpenExtensionsViewAsync(staged.Entry.Id, cancellationToken).ConfigureAwait(false);
                return UriHandled.Instance;

            default:
                return new UriRejected("Unexpected install result.");
        }
    }

    private async Task<UriDispatchResult> HandleLinkDirectoryAsync(
        LinkExtensionDirectoryIntent intent,
        CancellationToken cancellationToken)
    {
        if (!settings.Get(developerModeSetting))
        {
            const string reason = "Developer Mode is turned off. Enable it in Settings > System & Developer before linking development extensions via URI.";
            await navigation.FocusWindowAsync(cancellationToken).ConfigureAwait(false);
            await confirmation.ShowUriNoticeAsync("Developer Mode Required", reason, MessageKind.Warning, cancellationToken)
                .ConfigureAwait(false);
            return new UriRejected(reason);
        }

        await navigation.FocusWindowAsync(cancellationToken).ConfigureAwait(false);

        if (!TryResolveLocalFilePath(intent.DirectoryUri, out var directoryPath, out var pathError))
        {
            await confirmation.ShowUriNoticeAsync("Cannot Link Extension", pathError, MessageKind.Warning, cancellationToken)
                .ConfigureAwait(false);
            return new UriRejected(pathError);
        }

        ExtensionManifest manifest;
        try
        {
            manifest = extensionManager.ReadLinkedDirectoryManifest(directoryPath);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException or InvalidDataException)
        {
            await confirmation.ShowUriNoticeAsync("Cannot Link Extension", ex.Message, MessageKind.Warning, cancellationToken)
                .ConfigureAwait(false);
            return new UriRejected(ex.Message);
        }

        var decision = await confirmation.ConfirmLinkDirectoryAsync(manifest, directoryPath, cancellationToken)
            .ConfigureAwait(false);
        if (!decision.Confirmed)
            return UriCanceled.Instance;

        var linkResult = await extensionManager.LinkDirectoryAsync(directoryPath, overwrite: false, cancellationToken: cancellationToken)
            .ConfigureAwait(false);

        if (linkResult.Value is ExtensionAlreadyExists exists)
        {
            var replaceDecision = await confirmation.ConfirmReplaceExtensionAsync(exists.Existing, exists.Incoming, cancellationToken)
                .ConfigureAwait(false);
            if (!replaceDecision.Confirmed)
                return UriCanceled.Instance;

            linkResult = await extensionManager.LinkDirectoryAsync(directoryPath, overwrite: true, cancellationToken: cancellationToken)
                .ConfigureAwait(false);
        }

        if (linkResult.Value is ExtensionInstallRejected rejected)
        {
            await confirmation.ShowUriNoticeAsync("Link Rejected", rejected.Reason, MessageKind.Warning, cancellationToken)
                .ConfigureAwait(false);
            return new UriRejected(rejected.Reason);
        }

        await navigation.OpenExtensionsViewAsync(manifest.Id, cancellationToken).ConfigureAwait(false);
        return UriHandled.Instance;
    }

    private bool TryResolveLocalFilePath(ResourceUri resource, out string physicalPath, [NotNullWhen(false)] out string? error)
    {
        if (!fileSystems.TryToLocalPath(resource, out var resolved))
        {
            physicalPath = string.Empty;
            error = $"Only local '{ResourceScheme.File}' resources are supported.";
            return false;
        }

        physicalPath = resolved;
        if (physicalPath.StartsWith(@"\\", StringComparison.Ordinal))
        {
            physicalPath = string.Empty;
            error = "UNC network paths are not allowed.";
            return false;
        }

        error = null;
        return true;
    }

    private async Task<UriDispatchResult> HandleManageAsync(
        ManageExtensionIntent intent,
        CancellationToken cancellationToken)
    {
        var record = extensionManager.TryGetRecord(intent.ExtensionId);
        if (record is null)
        {
            var msg = $"Extension '{intent.ExtensionId.Value}' is not installed.";
            await navigation.FocusWindowAsync(cancellationToken).ConfigureAwait(false);
            await confirmation.ShowUriNoticeAsync("Extension Not Found", msg, MessageKind.Warning, cancellationToken)
                .ConfigureAwait(false);
            return new UriTargetUnavailable(msg);
        }

        await navigation.OpenExtensionsViewAsync(intent.ExtensionId, cancellationToken).ConfigureAwait(false);

        var decision = await confirmation.ConfirmManageExtensionAsync(record, intent.Action, cancellationToken)
            .ConfigureAwait(false);
        if (!decision.Confirmed)
            return UriCanceled.Instance;

        if (intent.Action is ExtensionManageAction.Uninstall or ExtensionManageAction.Unlink)
        {
            var uninstallResult = intent.Action == ExtensionManageAction.Unlink
                ? await extensionManager.UnlinkAsync(intent.ExtensionId, cancellationToken).ConfigureAwait(false)
                : await extensionManager.UninstallAsync(intent.ExtensionId, decision.PurgeData, cancellationToken).ConfigureAwait(false);

            return uninstallResult.Value switch
            {
                ExtensionUninstalled => UriHandled.Instance,
                ExtensionUninstallRejected rejected => new UriRejected(rejected.Reason),
                ExtensionBlockedByDependents blocked => await NotifyAndRejectAsync(
                    "Extension Required by Other Extensions",
                    $"Required by: {string.Join(", ", blocked.Dependents.Select(static d => d.Value))}.",
                    cancellationToken).ConfigureAwait(false),
                ExtensionNotFound => new UriTargetUnavailable($"Extension '{intent.ExtensionId.Value}' was not found."),
                _ => new UriRejected("Unexpected uninstall result.")
            };
        }

        var desiredEnabled = intent.Action == ExtensionManageAction.Enable;
        var toggleResult = await extensionManager.SetEnabledAsync(
            intent.ExtensionId,
            desiredEnabled,
            cancellationToken).ConfigureAwait(false);

        return toggleResult.Value switch
        {
            ExtensionToggled or ExtensionToggleUnchanged => UriHandled.Instance,
            ExtensionNotFound => new UriTargetUnavailable($"Extension '{intent.ExtensionId.Value}' was not found."),
            ExtensionToggleRejected rejected => await NotifyAndRejectAsync("Extension Update Rejected", rejected.Reason, cancellationToken)
                .ConfigureAwait(false),
            ExtensionBlockedByDependents blocked => await NotifyAndRejectAsync(
                "Extension Required by Other Extensions",
                $"Required by: {string.Join(", ", blocked.Dependents.Select(static d => d.Value))}.",
                cancellationToken).ConfigureAwait(false),
            _ => new UriRejected("Unexpected toggle result.")
        };
    }

    private async Task<UriDispatchResult> HandleDelegatedExtensionAsync(
        DelegateToExtensionIntent intent,
        CancellationToken cancellationToken)
    {
        if (!tokenRegistry.TryInspect(
                intent.Token,
                intent.TargetExtensionId,
                intent.RelativePath,
                out _,
                out var inspectReason))
        {
            logger.LogWarning("Rejected extension URI callback for '{ExtensionId}': {Reason}", intent.TargetExtensionId.Value, inspectReason);
            await confirmation.ShowUriNoticeAsync(
                "Callback Link Rejected",
                inspectReason,
                MessageKind.Warning,
                cancellationToken).ConfigureAwait(false);
            return new UriRejected(inspectReason);
        }

        var record = extensionManager.TryGetRecord(intent.TargetExtensionId);
        if (record is null || !record.IsRunning ||
            !contributions.Current.TryGetUriHandler(intent.TargetExtensionId, out var handlerItem))
        {
            var msg = $"Extension '{intent.TargetExtensionId.Value}' is unavailable or does not expose an active URI handler.";
            await confirmation.ShowUriNoticeAsync("Extension Callback Unavailable", msg, MessageKind.Warning, cancellationToken)
                .ConfigureAwait(false);
            return new UriTargetUnavailable(msg);
        }

        await navigation.FocusWindowAsync(cancellationToken).ConfigureAwait(false);

        var callbackContext = new UriCallbackContext(
            intent.RelativePath,
            intent.SanitizedQuery,
            intent.Fragment,
            intent.Token);

        var approved = await confirmation.ConfirmExtensionCallbackAsync(record, callbackContext, cancellationToken)
            .ConfigureAwait(false);
        if (!approved)
            return UriCanceled.Instance;

        if (!tokenRegistry.TryConsume(
                intent.Token,
                intent.TargetExtensionId,
                intent.RelativePath,
                out _,
                out var consumeReason))
        {
            await confirmation.ShowUriNoticeAsync(
                "Callback Link Expired",
                consumeReason,
                MessageKind.Warning,
                cancellationToken).ConfigureAwait(false);
            return new UriRejected(consumeReason);
        }

        try
        {
            var handler = contributions.Activate(handlerItem.HandlerFactory);
            await handler.HandleUriAsync(callbackContext, cancellationToken).ConfigureAwait(false);
            return UriHandled.Instance;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Extension '{ExtensionId}' failed while handling URI callback '{Path}'.", intent.TargetExtensionId.Value, intent.RelativePath);
            await confirmation.ShowUriNoticeAsync(
                "Extension Callback Failed",
                ex.Message,
                MessageKind.Error,
                cancellationToken).ConfigureAwait(false);
            return new UriRejected(ex.Message);
        }
    }

    private async Task<UriDispatchResult> NotifyAndRejectAsync(
        string title,
        string reason,
        CancellationToken cancellationToken)
    {
        await confirmation.ShowUriNoticeAsync(title, reason, MessageKind.Warning, cancellationToken)
            .ConfigureAwait(false);
        return new UriRejected(reason);
    }
}
