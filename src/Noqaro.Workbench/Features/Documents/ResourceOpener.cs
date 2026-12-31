using System.Globalization;
using Avalonia.Layout;
using Noqaro.Extensibility;
using Noqaro.Jewel.Controls;
using Noqaro.Workbench.Features.Workspace;
using Noqaro.Workbench.Shell.Dialogs;
using Zio;

namespace Noqaro.Workbench.Features.Documents;

internal sealed class ResourceOpener(
    EditorResolver resolver,
    ContributionRegistry contributions,
    IDocuments documents,
    ResourceStorage storage,
    SettingsService settings,
    IDialogHost dialogs,
    IWorkbenchPrompts prompts,
    ILocalization localization)
{
    internal async Task<ResourceOpenResult> OpenAsync(
        IEditors editorWorkbench,
        ResourceUri resource,
        bool chooseEditor,
        CancellationToken cancellationToken = default)
    {
        if (resource.Scheme != ResourceScheme.Untitled &&
            !await FileSystemProviderPrompt.EnsureProviderSelectedAsync(
                storage.FileSystems,
                resource.Scheme,
                prompts,
                localization,
                cancellationToken).ConfigureAwait(false))
        {
            return ResourceOpenCanceled.Instance;
        }

        if (!await ConfirmLargeFileIfNeededAsync(resource).ConfigureAwait(false))
            return ResourceOpenCanceled.Instance;

        var resolution = resolver.Resolve(resource, chooseEditor);
        var candidates = resolution.Candidates.ToList();
        var failureKind = ResourceOpenFailureKind.NoAvailableEditor;
        string? diagnostic = null;

        switch (resolution)
        {
            case ResourceResolution.Automatic(var automaticEditor, _):
                var openResult = await ResolveOpenInvoker(automaticEditor.EditorId)(documents, editorWorkbench, resource, cancellationToken);
                switch (openResult)
                {
                    case EditorOpened(var openedId):
                        return new ResourceOpened(openedId, automaticEditor.ModelId, automaticEditor.EditorId);

                    case EditorOpenOccupied(var occupiedMsg):
                        await prompts.ShowMessageAsync(occupiedMsg, localization[L10n.EditorOpenOccupiedTitle], MessageKind.Warning);
                        return new ResourceOpenFailed(ResourceOpenFailureKind.DocumentOccupied, occupiedMsg);

                    case EditorOpenRejected(var rejection):
                        diagnostic = FormatRejection(automaticEditor, rejection);
                        failureKind = ResourceOpenFailureKind.DecodeRejected;
                        candidates.RemoveAll(c => c.ModelId == automaticEditor.ModelId);
                        break;
                }
                break;

            case ResourceResolution.RequiresSelection(var reason, _):
                diagnostic = FormatSelectionReason(reason, resource.Path.GetName());
                break;
        }

        if (candidates.Count == 0)
        {
            var message = diagnostic ?? localization.Format(L10n.EditorOpenNoEditorMessage, ("fileName", resource.Path.GetName()));
            await prompts.ShowMessageAsync(message, localization[L10n.EditorOpenNoEditorTitle], MessageKind.Warning);
            return new ResourceOpenFailed(failureKind, message);
        }

        return await PromptAndOpenAsync(editorWorkbench, resource, candidates, diagnostic, cancellationToken);
    }

    internal async Task<ResourceOpenResult> OpenWithEditorAsync(
        IEditors editorWorkbench,
        ResourceUri resource,
        EditorId editorId,
        CancellationToken cancellationToken = default)
    {
        var openResult = await ResolveOpenInvoker(editorId)(documents, editorWorkbench, resource, cancellationToken);
        return openResult switch
        {
            EditorOpened(var openedId) => new ResourceOpened(
                openedId,
                contributions.Current.TryGetEditor(editorId, out var item) ? item.Editor.ModelId : default,
                editorId),
            EditorOpenOccupied(var occupiedMsg) => await NotifyOccupiedAsync(occupiedMsg),
            EditorOpenRejected(var rejection) => new ResourceOpenFailed(ResourceOpenFailureKind.DecodeRejected, rejection.Message)
        };

        async Task<ResourceOpenResult> NotifyOccupiedAsync(string occupiedMsg)
        {
            await prompts.ShowMessageAsync(occupiedMsg, localization[L10n.EditorOpenOccupiedTitle], MessageKind.Warning);
            return new ResourceOpenFailed(ResourceOpenFailureKind.DocumentOccupied, occupiedMsg);
        }
    }

    internal async Task<bool> TryOpenRestoredTabSilentlyAsync(
        IEditors editorWorkbench,
        ResourceUri resource,
        EditorId preferredEditorId,
        CancellationToken cancellationToken = default)
    {
        if (contributions.Current.TryGetEditor(preferredEditorId, out var preferredItem) &&
            preferredItem.OpenInvoker is { } preferredInvoker)
        {
            var preferredResult = await preferredInvoker(documents, editorWorkbench, resource, cancellationToken);
            if (preferredResult.Value is EditorOpened)
                return true;
        }

        if (resolver.Resolve(resource, chooseEditor: false) is ResourceResolution.Automatic(var automaticEditor, _) &&
            automaticEditor.EditorId != preferredEditorId &&
            contributions.Current.TryGetEditor(automaticEditor.EditorId, out var fallbackItem) &&
            fallbackItem.OpenInvoker is { } fallbackInvoker)
        {
            var fallbackResult = await fallbackInvoker(documents, editorWorkbench, resource, cancellationToken);
            return fallbackResult.Value is EditorOpened;
        }

        return false;
    }

    private Func<IDocuments, IEditors, ResourceUri, CancellationToken, Task<EditorOpenResult>> ResolveOpenInvoker(EditorId editorId)
    {
        if (!contributions.Current.TryGetEditor(editorId, out var item) || item.OpenInvoker is not { } openInvoker)
            throw new InvalidOperationException($"Editor '{editorId}' is not registered.");

        return openInvoker;
    }

    private async Task<ResourceOpenResult> PromptAndOpenAsync(
        IEditors editorWorkbench,
        ResourceUri resource,
        List<EditorCandidate> candidates,
        string? diagnostic,
        CancellationToken cancellationToken)
    {
        var fileName = resource.Path.GetName();
        ResourceOpenResult? finalResult = null;

        var items = candidates.Select(c =>
        {
            var title = localization[c.EditorName];
            var provider = c.Origin.FormatProviderSubtitle(localization);
            var tooltip = provider is not null ? $"{title} ({provider})" : title;
            return new QuickPickItem<EditorCandidate>(
                Value: c,
                Title: title,
                Detail: provider,
                Tooltip: tooltip,
                IconContent: CreateQuickPickIcon(c.Icon));
        }).ToArray();

        var initial = items.FirstOrDefault(i => i.Value.IsPatternMatched) ?? items.FirstOrDefault();

        _ = await dialogs.ShowQuickPickAsync(
            items,
            new QuickPickOptions<EditorCandidate>
            {
                Title = localization[L10n.EditorOpenWithTitle],
                Subtitle = fileName,
                SearchPlaceholder = localization[L10n.EditorOpenWithTitle],
                AdText = localization[L10n.EditorOpenWithHint],
                FilterMode = QuickPickFilterMode.Always,
                Width = 420,
                InitialSelection = initial,
                InitialFeedback = diagnostic is not null ? QuickPickFeedback.Warning(diagnostic) : null,
                OnSelectAsync = async (picked, ct) =>
                {
                    var editor = picked.Value.Editor;
                    var openResult = await ResolveOpenInvoker(editor.EditorId)(documents, editorWorkbench, resource, ct);

                    return openResult switch
                    {
                        EditorOpened(var openedId) => Accept(openedId),
                        EditorOpenOccupied(var occupiedMsg) => QuickPickFeedback.Warning(occupiedMsg),
                        EditorOpenRejected(var rejection) => QuickPickFeedback.Warning(FormatRejection(editor, rejection), removeSelectedItem: true)
                    };

                    QuickPickFeedback? Accept(DocumentId openedId)
                    {
                        finalResult = new ResourceOpened(openedId, editor.ModelId, editor.EditorId);
                        return null;
                    }
                }
            },
            cancellationToken);

        return finalResult ?? ResourceOpenCanceled.Instance;
    }

    internal static Icon CreateQuickPickIcon(IconSource source)
    {
        var icon = new Icon { IconSize = 15, VerticalAlignment = VerticalAlignment.Center };
        WorkbenchIcons.SetSource(icon, ResourceIcons.OrDefaultFile(source));
        return icon;
    }

    private string? FormatSelectionReason(ResourceResolutionReason reason, string fileName) => reason switch
    {
        ResourceResolutionReason.AmbiguousPatterns =>
            localization.Format(L10n.EditorReasonMultipleModels, ("fileName", fileName)),
        _ => null
    };

    private string FormatRejection(RegisteredEditor editor, DocumentContentRejection rejection)
    {
        var heading = rejection.Kind == DocumentContentRejectionKind.UnsupportedContent
            ? localization[L10n.EditorRejectionUnsupported]
            : localization[L10n.EditorRejectionInvalid];
        return $"{localization[editor.EditorName]}: {heading}. {rejection.Message}";
    }

    private async Task<bool> ConfirmLargeFileIfNeededAsync(ResourceUri resource)
    {
        if (resource.Scheme == ResourceScheme.Untitled)
            return true;

        var thresholdMb = settings.Get(KernelSettings.LargeFileWarningThresholdMb);
        if (thresholdMb <= 0)
            return true;

        foreach (var open in documents.OpenDocuments.CurrentValue)
        {
            if (storage.IsSameResource(open.Resource, resource))
                return true;
        }

        var fileLength = await storage.TryGetFileLengthAsync(resource).ConfigureAwait(false);
        if (fileLength is not { } bytes || bytes < thresholdMb * 1024L * 1024L)
            return true;

        var fileName = resource.Path.GetName();
        var message = localization.Format(
            L10n.EditorLargeFileMessage,
            ("fileName", fileName),
            ("size", FormatFileSize(bytes)),
            ("threshold", thresholdMb));

        return await prompts.ConfirmAsync(
            message,
            localization[L10n.EditorLargeFileTitle],
            confirmText: localization[L10n.EditorLargeFileConfirm],
            cancelText: localization[L10n.CommonCancel]).ConfigureAwait(false);
    }

    private static string FormatFileSize(long bytes)
    {
        const double Mb = 1024.0 * 1024.0;
        const double Gb = Mb * 1024.0;
        return bytes >= Gb
            ? $"{(bytes / Gb).ToString("0.##", CultureInfo.InvariantCulture)} GB"
            : $"{(bytes / Mb).ToString("0.#", CultureInfo.InvariantCulture)} MB";
    }
}
