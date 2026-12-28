using Noqaro.Extensibility;

namespace Noqaro.Workbench.Workspace;

internal static class WorkspaceDocumentCloser
{
    public static async Task<bool> CloseMatchingAsync(
        IWorkspaceCloseGuard closeGuard,
        IDocuments documents,
        Func<ResourceUri, bool> predicate,
        CancellationToken cancellationToken,
        WorkspaceId? deactivatingWorkspaceId = null)
    {
        var tabsClosed = deactivatingWorkspaceId is { } leavingId
            ? await closeGuard.DeactivateWorkspaceTabsAsync(leavingId, predicate, cancellationToken).ConfigureAwait(false)
            : await closeGuard.CloseResourcesAsync(predicate, cancellationToken).ConfigureAwait(false);
        if (!tabsClosed)
            return false;

        foreach (var openDocument in documents.OpenDocuments.CurrentValue)
        {
            if (predicate(openDocument.Resource))
                await documents.CloseAsync(openDocument.Id).ConfigureAwait(false);
        }

        return true;
    }
}
