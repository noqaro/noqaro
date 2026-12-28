using Noqaro.Extensibility;
using Noqaro.Jewel.Controls;
using Noqaro.Workbench.FileSystem;
using Noqaro.Workbench.Primitives;
using Noqaro.Workbench.Shell.Dialogs;
using Noqaro.Workbench.Shell.Pickers;
using Noqaro.Workbench.Workspace;
using Zio;

namespace Noqaro.Workbench.Features.Workspace;

internal sealed class WorkspaceMountDialogService(
    WorkspaceService workspace,
    PathVariableService pathVariables,
    FileSystemRegistry fileSystems,
    IDocuments documents,
    IDialogHost dialogs,
    IWorkbenchPrompts prompts,
    IPathPickerService pathPicker,
    INotifications notifications,
    ILocalization localization)
{
    public async Task<bool> ShowAddMountAsync(WorkspaceId workspaceId, CancellationToken ct = default)
    {
        var record = workspace.FindWorkspace(workspaceId);
        if (record is null)
            return false;

        var isActive = workspace.Current.Id == workspaceId;
        var vm = new MountEditorDialogViewModel(
            record,
            isActive,
            editingMountIndex: -1,
            pathVariables,
            fileSystems,
            pathPicker,
            localization);
        var view = new MountEditorDialog();

        var result = await dialogs.ShowStandardAsync(
            view,
            vm,
            new DialogOptions
            {
                Title = $"{localization[L10n.WorkspaceMountDialogTitle]} — {record.Name}",
                InitialFocusTarget = view.InitialFocusTarget,
                Buttons = DialogButton.OKCancel
            });

        if (result != DialogResult.OK || !vm.TryBuildResult(out var mountPath, out var sourceLocation, out var mode))
            return false;

        if (!await EnsureSourceProviderSelectedAsync(sourceLocation, record.LocalVariables, ct))
            return false;

        var mountRes = await workspace.MountToWorkspaceAsync(workspaceId, sourceLocation, mountPath, mode, ct);
        switch (mountRes.Value)
        {
            case MountSucceeded:
                return true;
            case MountAlreadyExists existing:
                notifications.Post(
                    localization[L10n.WorkspaceAlreadyMountedTitle],
                    localization.Format(
                        L10n.WorkspaceAlreadyMountedMessage,
                        ("root", sourceLocation.ToString()),
                        ("mountPath", existing.Existing.MountPath.FullName)),
                    NotificationSeverity.Information);
                return false;
            case MountRejected rejected:
                notifications.Post(
                    localization[L10n.WorkspaceMountFailedTitle],
                    rejected.Reason,
                    NotificationSeverity.Error);
                return false;
            default:
                return false;
        }
    }

    public async Task<bool> ShowEditMountAsync(WorkspaceId workspaceId, UPath currentMountPath, CancellationToken ct = default)
    {
        var record = workspace.FindWorkspace(workspaceId);
        if (record is null)
            return false;

        var idx = -1;
        for (var i = 0; i < record.Mounts.Length; i++)
        {
            if (string.Equals(record.Mounts[i].MountPath.FullName, currentMountPath.FullName, StringComparison.OrdinalIgnoreCase))
            {
                idx = i;
                break;
            }
        }

        if (idx < 0)
            return false;

        var existingDef = record.Mounts[idx];
        var isActive = workspace.Current.Id == workspaceId;
        var vm = new MountEditorDialogViewModel(
            record,
            isActive,
            editingMountIndex: idx,
            pathVariables,
            fileSystems,
            pathPicker,
            localization);
        var view = new MountEditorDialog();

        var result = await dialogs.ShowStandardAsync(
            view,
            vm,
            new DialogOptions
            {
                Title = $"{localization[L10n.MountDialogEditTitle]} — {record.Name}",
                InitialFocusTarget = view.InitialFocusTarget,
                Buttons = DialogButton.OKCancel
            });

        if (result != DialogResult.OK || !vm.TryBuildResult(out var nextMountPath, out var nextSource, out var nextMode))
            return false;

        var effectivePath = currentMountPath;
        if (!isActive && !string.Equals(nextMountPath.FullName, currentMountPath.FullName, StringComparison.Ordinal))
        {
            if (!await workspace.RenameWorkspaceMountPathAsync(workspaceId, currentMountPath, nextMountPath.FullName, ct))
                return false;
            effectivePath = nextMountPath;
        }

        if (!isActive && nextMode != existingDef.Mode)
            await workspace.ToggleWorkspaceMountModeAsync(workspaceId, effectivePath, ct);

        if (!nextSource.Equals(existingDef.Source))
        {
            if (!await EnsureSourceProviderSelectedAsync(nextSource, record.LocalVariables, ct))
                return false;

            var updateRes = await workspace.UpdateWorkspaceMountSourceAsync(workspaceId, effectivePath, nextSource, ct);
            switch (updateRes.Value)
            {
                case SourceAlreadyMounted existing:
                    notifications.Post(
                        localization[L10n.WorkspaceAlreadyMountedTitle],
                        localization.Format(
                            L10n.WorkspaceAlreadyMountedMessage,
                            ("root", nextSource.ToString()),
                            ("mountPath", existing.Existing.MountPath.FullName)),
                        NotificationSeverity.Information);
                    return false;
                case SourceNotEquivalent:
                    notifications.Post(
                        localization[L10n.WorkspaceMountFailedTitle],
                        localization[L10n.WorkspacesNonEquivalentSourceMessage],
                        NotificationSeverity.Warning);
                    return false;
                case SourceUpdateRejected rejected:
                    notifications.Post(
                        localization[L10n.WorkspaceMountFailedTitle],
                        rejected.Reason,
                        NotificationSeverity.Error);
                    return false;
            }
        }

        return true;
    }

    public async Task<bool> ConfirmSwitchWorkspaceAsync(ManagedWorkspaceRecord target)
    {
        string message;
        if (workspace.Current.Value is OpenHostWorkspace active)
        {
            var openDocs = CountOpenDocsInWorkspace(active);
            message = openDocs > 0
                ? localization.Format(
                    L10n.WorkspaceConfirmSwitchActiveDocs,
                    ("current", active.Name),
                    ("target", target.Name),
                    ("docs", openDocs))
                : localization.Format(
                    L10n.WorkspaceConfirmSwitchActive,
                    ("current", active.Name),
                    ("target", target.Name),
                    ("mounts", target.Mounts.Length));
        }
        else
        {
            message = localization.Format(
                L10n.WorkspaceConfirmSwitchEmpty,
                ("target", target.Name),
                ("mounts", target.Mounts.Length));
        }

        return await prompts.ConfirmAsync(
            message,
            localization[L10n.WorkspaceConfirmSwitchTitle],
            localization[L10n.WorkspacesSwitchButton],
            localization[L10n.CommonCancel]);
    }

    public async Task<bool> ConfirmCloseWorkspaceAsync()
    {
        if (workspace.Current.Value is not OpenHostWorkspace active)
            return false;

        var openDocs = CountOpenDocsInWorkspace(active);
        var message = openDocs > 0
            ? localization.Format(L10n.WorkspaceConfirmCloseDocs, ("name", active.Name), ("docs", openDocs))
            : localization.Format(L10n.WorkspaceConfirmClose, ("name", active.Name));

        return await prompts.ConfirmAsync(
            message,
            localization[L10n.WorkspaceConfirmCloseTitle],
            localization[L10n.WorkspacesCloseButton],
            localization[L10n.CommonCancel]);
    }

    public async Task<bool> ConfirmUnmountAsync(WorkspaceId workspaceId, UPath mountPath)
    {
        var wsName = workspace.FindWorkspace(workspaceId)?.Name ?? workspace.Current.Name;
        var openDocs = 0;
        if (workspace.Current.Value is OpenHostWorkspace active &&
            active.Id == workspaceId &&
            workspace.Current.TryFindMountByPath(mountPath, out var activeMount))
        {
            openDocs = CountOpenDocsInMount(activeMount);
        }

        var message = openDocs > 0
            ? localization.Format(
                L10n.WorkspaceConfirmUnmountDocs,
                ("workspace", wsName),
                ("mount", mountPath.FullName),
                ("docs", openDocs))
            : localization.Format(
                L10n.WorkspaceConfirmUnmount,
                ("workspace", wsName),
                ("mount", mountPath.FullName));

        return await prompts.ConfirmAsync(
            message,
            localization[L10n.WorkspaceConfirmUnmountTitle],
            localization[L10n.WorkspacesUnmountButton],
            localization[L10n.CommonCancel]);
    }

    public Task<bool> EnsureMountProviderSelectedAsync(HostWorkspaceMount mount, CancellationToken ct = default)
    {
        if (mount.Resolution.Value is HostMountAmbiguousFileSystem amb)
            return FileSystemProviderPrompt.EnsureProviderSelectedAsync(fileSystems, amb.Target.Scheme, prompts, localization, ct);

        return Task.FromResult(true);
    }

    private Task<bool> EnsureSourceProviderSelectedAsync(
        ResourceLocation source,
        System.Collections.Immutable.ImmutableDictionary<string, string> localVariables,
        CancellationToken ct) =>
        pathVariables.Expand(source, localVariables).Value is PathVariableResolved expanded &&
        fileSystems.IsAmbiguous(expanded.Uri.Scheme)
            ? FileSystemProviderPrompt.EnsureProviderSelectedAsync(fileSystems, expanded.Uri.Scheme, prompts, localization, ct)
            : Task.FromResult(true);

    private int CountOpenDocsInWorkspace(OpenHostWorkspace active)
    {
        var state = (HostWorkspaceState)active;
        var count = 0;
        foreach (var doc in documents.OpenDocuments.CurrentValue)
        {
            if (state.TryFindMountForSource(doc.Resource, out _))
                count++;
        }
        return count;
    }

    private int CountOpenDocsInMount(HostWorkspaceMount mount)
    {
        var count = 0;
        foreach (var doc in documents.OpenDocuments.CurrentValue)
        {
            if (mount.TryMapFromSource(doc.Resource, out _))
                count++;
        }
        return count;
    }
}
