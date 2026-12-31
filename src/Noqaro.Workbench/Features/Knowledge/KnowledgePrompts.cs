using CommunityToolkit.Mvvm.Input;
using Noqaro.Extensibility;

namespace Noqaro.Workbench.Features.Knowledge;

internal sealed class KnowledgePrompts(
    IDialogs dialogs,
    ILocalization localization) : IKnowledgePrompts
{
    public async Task<bool> ConfirmExternalLinkAsync(Uri url, string displayHost, bool isHttps, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var protocolLabel = isHttps ? "HTTPS" : "HTTP";
        var baseMsg = localization[L10n.KbExternalLinkMessage];
        var httpWarning = isHttps ? string.Empty : $"\n\n⚠ {localization[L10n.KbExternalLinkHttpWarning]}";
        var message = $"{baseMsg}\n\n{displayHost} ({protocolLabel})\n{url.AbsoluteUri}{httpWarning}";

        return await dialogs.ConfirmAsync(
            message,
            localization[L10n.KbExternalLinkTitle],
            localization[L10n.KbExternalLinkConfirm],
            localization[L10n.CommonCancel],
            ct).ConfigureAwait(false);
    }

    public async Task<bool> ConfirmCommandExecutionAsync(
        CommandId commandId,
        string commandTitle,
        KnowledgeTopicId sourceTopicId,
        bool isCrossOwner,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var title = isCrossOwner
            ? localization[L10n.KbCommandCrossConfirmTitle]
            : localization[L10n.KbCommandConfirmTitle];

        var intro = localization[L10n.KbCommandConfirmMessage];
        var crossWarn = isCrossOwner
            ? "\n\n⚠ " + localization.Format(
                L10n.KbCommandCrossWarning,
                ("sourceOwner", sourceTopicId.Owner.Value),
                ("targetOwner", commandId.Owner.Value))
            : string.Empty;

        var message = $"{intro}\n\n{commandTitle}\nID: {commandId.Value}\nSource: {sourceTopicId.Value}{crossWarn}";

        return await dialogs.ConfirmAsync(
            message,
            title,
            localization[L10n.KbCommandConfirmAction],
            localization[L10n.CommonCancel],
            ct).ConfigureAwait(false);
    }
}

internal sealed partial class KnowledgeCommands(KnowledgeService knowledgeService)
{
    [RelayCommand]
    public Task OpenAsync() => knowledgeService.OpenHomeAsync();
}
