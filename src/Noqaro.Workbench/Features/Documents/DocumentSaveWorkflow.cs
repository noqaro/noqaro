using Noqaro.Extensibility;
using Noqaro.Workbench.Documents;
using Noqaro.Workbench.Extensibility;
using Noqaro.Workbench.FileSystem;
using Noqaro.Workbench.Shell.Dialogs;
using Noqaro.Workbench.Shell.Pickers;
using Noqaro.Workbench.Storage;
using Noqaro.Workbench.Workspace;
using Zio;

namespace Noqaro.Workbench.Editors;

internal sealed class DocumentSaveWorkflow(
    WorkspaceAccessPolicy workspacePolicy,
    INotifications notifications,
    IPathPickerService pathPicker,
    IWorkbenchPrompts prompts,
    FileSystemRegistry fileSystems,
    VfsResourceStorage resourceStorage,
    ILocalization localization,
    ContributionRegistry? contributions = null)
{
    public async Task<bool> SaveTabAsync(
        DocumentTab tab,
        SaveConflictPolicy conflictPolicy = SaveConflictPolicy.Reject,
        CancellationToken cancellationToken = default)
    {
        if (tab.Resource.Scheme == ResourceScheme.Untitled)
            return await SaveTabAsAsync(tab, cancellationToken);

        var outcome = await ExecuteSaveCoreAsync(tab, conflictPolicy, cancellationToken);
        if (outcome.Value is DocumentSaveConflict)
        {
            var info = await tab.GetInfoAsync();
            var choice = await prompts.ConfirmSaveConflictAsync(
                info.Title,
                info.ExternalStatus == DocumentExternalStatus.InSync
                    ? DocumentExternalStatus.ModifiedExternally
                    : info.ExternalStatus);
            cancellationToken.ThrowIfCancellationRequested();

            return choice switch
            {
                SaveConflictChoice.Overwrite => (await ExecuteSaveCoreAsync(tab, SaveConflictPolicy.Overwrite, cancellationToken)).Value is DocumentSaved,
                SaveConflictChoice.SaveAs => await SaveTabAsAsync(tab, cancellationToken),
                _ => false
            };
        }

        return outcome.Value is DocumentSaved;
    }

    public async Task<bool> SaveTabAsAsync(DocumentTab tab, CancellationToken cancellationToken = default)
    {
        var suggestedTarget = ResolveSuggestedSaveTarget(tab.Resource, tab.EditorId);
        var picked = await pathPicker.PickAsync(
            new PathPickerRequest(
                localization.EditorPickerSaveAs(tab.Title),
                new SaveFile(suggestedTarget),
                ConfirmText: localization[L10n.CommonSave]));
        if (picked is not { } destination)
            return false;

        var mode = SaveAsMode.CreateNew;
        if (!resourceStorage.IsSameResource(destination, tab.Resource) &&
            fileSystems.TryGet(destination.Scheme) is { } fs &&
            await fs.FileExistsAsync(destination.Path, cancellationToken).ConfigureAwait(false))
        {
            var confirmed = await prompts.ConfirmAsync(
                localization.EditorReplaceMessage(destination.Path),
                localization[L10n.EditorReplaceTitle],
                confirmText: localization[L10n.EditorReplaceConfirm],
                cancelText: localization[L10n.CommonCancel]);
            if (!confirmed)
                return false;

            mode = SaveAsMode.ReplaceExisting;
        }

        using var live = notifications.Track(
            localization[L10n.EditorTaskSaveAs],
            new LiveNotificationOptions { Message = destination.ToString() });
        try
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, live.CancellationToken);
            var result = await tab.SaveAsAsync(destination, mode, linked.Token);
            switch (result.Value)
            {
                case DocumentSaved:
                    live.Complete();
                    return true;
                case DocumentSaveConflict(var conflictMessage):
                    live.Fail(new IOException(conflictMessage));
                    return false;
                case DocumentSaveFailed(var failureMessage):
                    live.Fail(new IOException(failureMessage));
                    return false;
                default:
                    return false;
            }
        }
        catch (OperationCanceledException) when (live.CancellationToken.IsCancellationRequested || cancellationToken.IsCancellationRequested)
        {
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            live.Fail(ex);
            return false;
        }
    }

    public async Task<bool> ReloadTabAsync(
        DocumentTab tab,
        bool confirmIfDirty = true,
        CancellationToken cancellationToken = default)
    {
        if (tab.Resource.Scheme == ResourceScheme.Untitled)
            return false;

        var info = await tab.GetInfoAsync();
        if (confirmIfDirty && info.IsDirty)
        {
            var confirmed = await prompts.ConfirmAsync(
                localization.Format(L10n.PromptReloadDiscardMessage, ("title", info.Title)),
                localization[L10n.PromptReloadDiscardTitle],
                confirmText: localization[L10n.EditorExternalActionReload],
                cancelText: localization[L10n.CommonCancel]);
            if (!confirmed)
                return false;
        }

        var result = await tab.ReloadAsync(cancellationToken);
        if (result.Value is DocumentReloadRejected(var reason))
        {
            notifications.Post(tab.Title, reason, NotificationSeverity.Error);
            return false;
        }

        return true;
    }

    private async Task<DocumentSaveResult> ExecuteSaveCoreAsync(
        DocumentTab tab,
        SaveConflictPolicy conflictPolicy,
        CancellationToken cancellationToken)
    {
        using var live = notifications.Track(
            localization.EditorTaskSave(tab.Title),
            new LiveNotificationOptions { Message = tab.Resource.ToString(), IsCancellable = false });
        try
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, live.CancellationToken);
            var result = await tab.SaveAsync(conflictPolicy, linked.Token);
            switch (result.Value)
            {
                case DocumentSaved:
                    live.Complete();
                    break;
                case DocumentSaveConflict:
                    live.Complete();
                    break;
                case DocumentSaveFailed(var message):
                    live.Fail(
                        new IOException(message),
                        new NotificationAction(
                            "retry",
                            localization[L10n.CommonSave],
                            token => SaveTabAsync(tab, conflictPolicy, token),
                            isPrimary: true));
                    break;
            }
            return result;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            live.Fail(
                ex,
                new NotificationAction(
                    "retry",
                    localization[L10n.CommonSave],
                    token => SaveTabAsync(tab, conflictPolicy, token),
                    isPrimary: true));
            return new DocumentSaveFailed(ex.Message);
        }
    }

    private ResourceUri ResolveSuggestedSaveTarget(ResourceUri current, EditorId editorId)
    {
        if (current.Scheme != ResourceScheme.Untitled)
            return current;

        var fileName = current.Path.GetName();
        var defaultExt = ResolveSimpleExtensionForEditor(editorId) ?? ".txt";
        if (string.IsNullOrWhiteSpace(fileName))
            fileName = "Untitled" + defaultExt;
        else if (!Path.HasExtension(fileName))
            fileName += defaultExt;

        var mounts = workspacePolicy.HostState.Mounts;
        var firstMount = mounts.FirstOrDefault(m => m.ResolvedSource is { } r && r.Scheme == ResourceScheme.File)
            ?? mounts.FirstOrDefault(m => m.ResolvedSource is not null);
        if (firstMount?.ResolvedSource is { } resolved)
            return new ResourceUri(resolved.Scheme, resolved.Path / fileName);

        var homeDir = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (fileSystems.TryGet(ResourceScheme.File) is not null && !string.IsNullOrWhiteSpace(homeDir) && Directory.Exists(homeDir))
            return ResourceUri.File(fileSystems.FromLocalPath(homeDir).Path / fileName);

        return ResourceUri.File(UPath.Root / fileName);
    }

    private string? ResolveSimpleExtensionForEditor(EditorId editorId)
    {
        if (contributions is null)
            return null;

        foreach (var assoc in contributions.Current.Associations)
        {
            if (assoc.EditorId != editorId)
                continue;

            var pattern = assoc.Pattern;
            if (pattern.StartsWith("*.", StringComparison.Ordinal) &&
                pattern.Length > 2 &&
                pattern.AsSpan(2).IndexOfAny('*', '?', '[') < 0 &&
                pattern.AsSpan(2).IndexOfAny('/', '\\') < 0)
            {
                return pattern[1..];
            }
        }

        return null;
    }
}
