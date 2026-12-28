using Noqaro.Extensibility;
using Noqaro.Workbench.Workspace;

namespace Noqaro.Workbench.Editors;

internal sealed class DocumentCloseCoordinator(
    WorkbenchTabHost tabHost,
    WorkspaceTabSessionPersistence? tabPersistence = null,
    DocumentRecoveryTracker? recoveryTracker = null) : IWorkspaceCloseGuard
{
    public Task<bool> CloseAsync(DocumentId documentId, EditorId? editorId = null, CancellationToken cancellationToken = default) =>
        editorId is { } eid
            ? tabHost.CloseTabsAsync(tab => tab is DocumentTab doc && doc.DocumentId == documentId && doc.EditorId == eid, cancellationToken)
            : tabHost.CloseTabsAsync(tab => tab is DocumentTab doc && doc.DocumentId == documentId, cancellationToken);

    public Task<bool> CloseViewTabAsync(ViewTabId id, string instanceKey = "", CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(instanceKey);
        return tabHost.CloseTabsAsync(
            tab => tab is ViewTabItem vt && vt.Id == id && string.Equals(vt.InstanceKey, instanceKey, StringComparison.Ordinal),
            cancellationToken);
    }

    public Task<bool> CloseAllAsync(CancellationToken cancellationToken = default) =>
        tabHost.CloseTabsAsync(_ => true, cancellationToken);

    public Task<bool> CloseAllDocumentsAsync(CancellationToken cancellationToken = default) =>
        tabHost.CloseTabsAsync(static tab => tab is DocumentTab, cancellationToken);

    public Task<bool> CloseTabAsync(WorkbenchTab tab) =>
        tabHost.CloseTabsAsync(candidate => ReferenceEquals(candidate, tab));

    public Task<bool> DiscardAndCloseTabAsync(WorkbenchTab tab, CancellationToken cancellationToken = default) =>
        tabHost.RunExclusiveAsync(async _ =>
        {
            if (!tabHost.Tabs.Contains(tab))
                return true;

            if (!await tab.CanCloseAsync())
                return false;

            await tabHost.RemoveTabAsync(tab);
            return true;
        }, cancellationToken);

    public Task<bool> CloseOtherTabsAsync(WorkbenchTab keepTab) =>
        tabHost.CloseTabsAsync(candidate => !ReferenceEquals(candidate, keepTab));

    public Task<bool> CloseResourcesAsync(Func<ResourceUri, bool> predicate, CancellationToken cancellationToken) =>
        tabHost.CloseTabsAsync(tab => tab is DocumentTab doc && predicate(doc.Resource), cancellationToken);

    public Task<bool> DeactivateWorkspaceTabsAsync(
        WorkspaceId leavingWorkspaceId,
        Func<ResourceUri, bool> predicate,
        CancellationToken cancellationToken) =>
        tabHost.RunExclusiveAsync(async ct =>
        {
            var targets = tabHost.DocumentTabs.Where(tab => predicate(tab.Resource)).Cast<WorkbenchTab>().ToArray();
            if (targets.Length > 0 && !await tabHost.ConfirmTargetsCanCloseOnUiAsync(targets, ct))
                return false;

            if (tabPersistence is not null)
                await tabPersistence.CommitLeavingWorkspaceAsync(leavingWorkspaceId, predicate, ct);

            foreach (var tab in targets)
                await tabHost.RemoveTabAsync(tab);

            return true;
        }, cancellationToken);

    public Task<bool> CloseTabsAsync(Func<WorkbenchTab, bool> predicate, CancellationToken cancellationToken = default) =>
        tabHost.CloseTabsAsync(predicate, cancellationToken);

    internal Task<bool> ShutdownAsync() =>
        tabHost.RunExclusiveAsync(async ct =>
        {
            var targets = tabHost.Tabs.ToArray();
            if (!await tabHost.ConfirmTargetsCanCloseOnUiAsync(targets, ct))
                return false;

            if (tabPersistence is not null)
                await tabPersistence.CommitShutdownAsync(ct);

            foreach (var tab in targets)
                await tabHost.RemoveTabAsync(tab);

            tabHost.MarkClosed();
            if (recoveryTracker is not null)
                await recoveryTracker.ClearAllRecoveryAsync(ct);

            return true;
        });
}
