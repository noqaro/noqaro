using CommunityToolkit.Mvvm.Input;
using Noqaro.Extensibility;
using Noqaro.Workbench.Features.Settings;
using Noqaro.Workbench.Shell.Threading;
using Noqaro.Workbench.Shell.Windowing;

namespace Noqaro.Workbench.Features.Knowledge;

internal sealed class KnowledgeWorkbenchActions(
    IViewTabs viewTabs,
    SettingsDialogLauncher settingsDialog,
    IToolWindows toolWindows,
    IWorkbenchNavigator navigator,
    WorkbenchWindowHost windowHost,
    IDialogs dialogs,
    INotifications notifications,
    ILocalization localization,
    IUiDispatcher ui)
{
    public async Task OpenKnowledgeBaseAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        await ui.InvokeAsync(() => viewTabs.OpenAsync(KnownWorkbenchIds.ViewTabs.KnowledgeBase))
            .ConfigureAwait(false);
    }

    public async Task<bool> OpenSettingsAsync(
        SettingsPageId pageId,
        SettingId? highlightSettingId,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        string targetKey = highlightSettingId?.Value ?? pageId.Value;
        await ui.InvokeAsync(() => settingsDialog.ShowOrActivateAsync(targetKey, ct))
            .ConfigureAwait(false);
        return true;
    }

    public async Task<bool> OpenToolWindowAsync(ToolWindowId toolWindowId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return await ui.InvokeAsync(() => toolWindows.Show(toolWindowId))
            .ConfigureAwait(false);
    }

    public Task OpenExtensionsAsync(ExtensionId? focusExtensionId, CancellationToken ct = default) =>
        navigator.ShowExtensionsAsync(focusExtensionId, ct);

    public async Task OpenExternalUrlAsync(Uri url, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        await ui.InvokeAsync(async () =>
        {
            if (windowHost.Window is { } window)
                await window.Launcher.LaunchUriAsync(url);
        }).ConfigureAwait(false);
    }

    public async Task<bool> ConfirmExternalLinkAsync(Uri url, string displayHost, bool isHttps, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        string protocolLabel = isHttps ? "HTTPS" : "HTTP";
        string baseMsg = localization[L10n.KbExternalLinkMessage];
        string httpWarning = isHttps ? string.Empty : $"\n\n⚠ {localization[L10n.KbExternalLinkHttpWarning]}";
        string message = $"{baseMsg}\n\n{displayHost} ({protocolLabel})\n{url.AbsoluteUri}{httpWarning}";

        return await dialogs.ConfirmAsync(
            message,
            localization[L10n.KbExternalLinkTitle],
            localization[L10n.KbExternalLinkConfirm],
            localization[L10n.CommonCancel]).ConfigureAwait(false);
    }

    public async Task<bool> ConfirmCommandExecutionAsync(
        CommandId commandId,
        string commandTitle,
        KnowledgeTopicId sourceTopicId,
        bool isCrossOwner,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        string title = isCrossOwner
            ? localization[L10n.KbCommandCrossConfirmTitle]
            : localization[L10n.KbCommandConfirmTitle];

        string intro = localization[L10n.KbCommandConfirmMessage];
        string crossWarn = isCrossOwner
            ? "\n\n⚠ " + localization.Format(
                L10n.KbCommandCrossWarning,
                ("sourceOwner", sourceTopicId.Owner.Value),
                ("targetOwner", commandId.Owner.Value))
            : string.Empty;

        string message = $"{intro}\n\n{commandTitle}\nID: {commandId.Value}\nSource: {sourceTopicId.Value}{crossWarn}";

        return await dialogs.ConfirmAsync(
            message,
            title,
            localization[L10n.KbCommandConfirmAction],
            localization[L10n.CommonCancel]).ConfigureAwait(false);
    }

    public void ShowNotice(string title, string message, MessageKind kind)
    {
        NotificationSeverity severity = kind == MessageKind.Warning
            ? NotificationSeverity.Warning
            : NotificationSeverity.Information;
        notifications.Post(title, message, severity);
    }
}

internal sealed partial class KnowledgeCommands(KnowledgeService knowledgeService)
{
    [RelayCommand]
    public Task OpenAsync() => knowledgeService.OpenHomeAsync();
}
