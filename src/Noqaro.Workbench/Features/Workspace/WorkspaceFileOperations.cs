using Noqaro.Workbench.Workspace;
using Noqaro.Extensibility;
using Noqaro.Workbench.Shell.Dialogs;

namespace Noqaro.Workbench.Features.Workspace;

internal sealed class WorkspaceFileOperations(
    WorkspaceTreeStore treeStore,
    WorkspaceFileService fileService,
    IEditors editors,
    IWorkbenchPrompts prompts,
    ILocalization localization)
{
    public async Task<ExplorerNodeViewModel?> PromptCreateFileAsync(ExplorerNodeViewModel parentFolder)
    {
        var name = await prompts.PromptAsync(
            localization[L10n.WorkspaceNewFileTitle],
            localization[L10n.WorkspaceNewFilePlaceholder]);
        return string.IsNullOrWhiteSpace(name)
            ? null
            : await CreateFileAsync(parentFolder, name);
    }

    public async Task<ExplorerNodeViewModel?> PromptCreateFolderAsync(ExplorerNodeViewModel parentFolder)
    {
        var name = await prompts.PromptAsync(
            localization[L10n.WorkspaceNewFolderTitle],
            localization[L10n.WorkspaceNewFolderPlaceholder]);
        return string.IsNullOrWhiteSpace(name)
            ? null
            : await CreateFolderAsync(parentFolder, name);
    }

    public async Task<ExplorerNodeViewModel?> CreateFileAsync(ExplorerNodeViewModel parentFolder, string fileName)
    {
        try
        {
            var created = await fileService.CreateFileAsync(parentFolder.WorkspacePath, fileName, treeStore.DisposalToken);
            treeStore.MarkExpanded(parentFolder);
            await treeStore.ReloadFolderAsync(parentFolder, recursiveRestore: false);
            await editors.OpenAsync(created.SourceUri);
            return treeStore.TryGetNode(created.WorkspacePath, out var newNode) ? newNode : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            await prompts.ShowMessageAsync(ex.Message, localization[L10n.WorkspaceNewFileErrorTitle], MessageKind.Error);
            return null;
        }
    }

    public async Task<ExplorerNodeViewModel?> CreateFolderAsync(ExplorerNodeViewModel parentFolder, string folderName)
    {
        try
        {
            var created = await fileService.CreateDirectoryAsync(parentFolder.WorkspacePath, folderName, treeStore.DisposalToken);
            treeStore.MarkExpanded(parentFolder);
            await treeStore.ReloadFolderAsync(parentFolder, recursiveRestore: false);
            return treeStore.TryGetNode(created.WorkspacePath, out var newNode) ? newNode : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            await prompts.ShowMessageAsync(ex.Message, localization[L10n.WorkspaceNewFolderErrorTitle], MessageKind.Error);
            return null;
        }
    }

    public async Task PromptDeleteAsync(ExplorerNodeViewModel node)
    {
        var confirmed = await prompts.ConfirmAsync(
            localization.Format(L10n.WorkspaceDeleteMessage, ("name", node.Name)),
            localization[L10n.WorkspaceDeleteTitle],
            confirmText: localization[L10n.CommonDelete],
            cancelText: localization[L10n.CommonCancel]);
        if (confirmed)
            await DeleteNodeAsync(node);
    }

    public async Task DeleteNodeAsync(ExplorerNodeViewModel node)
    {
        try
        {
            if (!await fileService.DeleteAsync(node.WorkspacePath, treeStore.DisposalToken))
                return;

            var parentPath = node.WorkspacePath.GetParentOrRoot();
            if (treeStore.TryGetNode(parentPath, out var parentNode))
                await treeStore.ReloadFolderAsync(parentNode, recursiveRestore: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            await prompts.ShowMessageAsync(ex.Message, localization[L10n.WorkspaceDeleteErrorTitle], MessageKind.Error);
        }
    }
}
