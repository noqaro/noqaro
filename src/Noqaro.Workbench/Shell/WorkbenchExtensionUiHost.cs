using Noqaro.Extensibility;
using Noqaro.Extensibility.Modules;
using Noqaro.Workbench.Features.Documents;
using Noqaro.Workbench.Shell.Dialogs;
using Noqaro.Workbench.Shell.Pickers;
using Noqaro.Workbench.Shell.Windowing;
using Zio;

namespace Noqaro.Workbench.Shell;

internal sealed class FilePickerPrompts(
    WorkbenchWindowHost windowHost,
    IPathPickerService pathPicker,
    ILocalization localization) : IFilePickerPrompts
{
    public async Task<ResourceUri?> PickFileAsync(
        FilePickerOptions options,
        PathPickerAttribution? attribution = null)
    {
        if (windowHost.Window is null)
            return null;

        var effectiveAttribution = attribution
            ?? new PathPickerAttribution(
                HostContract.UnknownOwner,
                new ScopedLocalizationKey(HostContract.WorkbenchOwner, L10n.PathPickerDefaultExtension));
        var initialUri = options.InitialUri;
        var initialScheme = initialUri is { IsInitialized: true } u1 ? (ResourceScheme?)u1.Scheme : null;
        var initialDir = initialUri is { IsInitialized: true } u2 ? (UPath?)u2.Path : null;

        return await pathPicker.PickAsync(
            new PathPickerRequest(
                options.Title ?? localization[L10n.PathPickerConfirmSelectFile],
                new PickFile("*"),
                ConfirmText: localization[L10n.PathPickerConfirmSelectFile],
                Attribution: effectiveAttribution,
                InitialScheme: initialScheme,
                AllowedSchemes: options.AllowedSchemes,
                AllowedExtensions: options.AllowedExtensions,
                InitialDirectory: initialDir)).ConfigureAwait(false);
    }

    public async Task<ResourceUri?> PickSaveFileAsync(
        SaveFilePickerOptions options,
        PathPickerAttribution? attribution = null)
    {
        if (windowHost.Window is null)
            return null;

        var effectiveAttribution = attribution
            ?? new PathPickerAttribution(
                HostContract.UnknownOwner,
                new ScopedLocalizationKey(HostContract.WorkbenchOwner, L10n.PathPickerDefaultExtension));

        ResourceScheme? initialScheme = null;
        ResourceUri? initialSaveTarget = null;
        if (options.InitialUri is { IsInitialized: true } initUri)
        {
            initialScheme = initUri.Scheme;
            initialSaveTarget = string.IsNullOrWhiteSpace(options.DefaultFileName)
                ? initUri
                : new ResourceUri(initUri.Scheme, initUri.Path / options.DefaultFileName.Trim());
        }
        else if (!string.IsNullOrWhiteSpace(options.DefaultFileName))
        {
            var fallbackScheme = !options.AllowedSchemes.IsEmpty
                ? options.AllowedSchemes[0]
                : ResourceScheme.File;
            initialScheme = fallbackScheme;
            initialSaveTarget = new ResourceUri(fallbackScheme, UPath.Root / options.DefaultFileName.Trim());
        }

        return await pathPicker.PickAsync(
            new PathPickerRequest(
                options.Title ?? localization[L10n.CommonSave],
                new SaveFile(initialSaveTarget),
                ConfirmText: localization[L10n.CommonSave],
                Attribution: effectiveAttribution,
                InitialScheme: initialScheme,
                AllowedSchemes: options.AllowedSchemes,
                AllowedExtensions: options.AllowedExtensions)).ConfigureAwait(false);
    }

    public async Task<ResourceUri?> PickFolderAsync(
        FolderPickerOptions options,
        PathPickerAttribution? attribution = null)
    {
        if (windowHost.Window is null)
            return null;

        var effectiveAttribution = attribution
            ?? new PathPickerAttribution(
                HostContract.UnknownOwner,
                new ScopedLocalizationKey(HostContract.WorkbenchOwner, L10n.PathPickerDefaultExtension));
        var initialUri = options.InitialUri;
        var initialScheme = initialUri is { IsInitialized: true } u1 ? (ResourceScheme?)u1.Scheme : null;
        var initialDir = initialUri is { IsInitialized: true } u2 ? (UPath?)u2.Path : null;

        return await pathPicker.PickAsync(
            new PathPickerRequest(
                options.Title ?? localization[L10n.PathPickerConfirmSelectFolder],
                new PickDirectory(),
                ConfirmText: localization[L10n.PathPickerConfirmSelectFolder],
                Attribution: effectiveAttribution,
                InitialScheme: initialScheme,
                AllowedSchemes: options.AllowedSchemes,
                InitialDirectory: initialDir)).ConfigureAwait(false);
    }
}

internal sealed class AvaloniaClipboard(WorkbenchWindowHost windowHost, IUiDispatcher ui) : IClipboard
{
    public async Task<ClipboardTextResult> ReadTextAsync()
    {
        var topLevel = windowHost.TopLevel;
        if (topLevel?.Clipboard is not { } clipboard)
            return new ClipboardUnavailable("Clipboard is unavailable.");

        var text = await ui.InvokeAsync(() => Avalonia.Input.Platform.ClipboardExtensions.TryGetTextAsync(clipboard)).ConfigureAwait(false);
        return string.IsNullOrEmpty(text)
            ? ClipboardEmpty.Instance
            : new ClipboardText(text);
    }

    public async Task<ClipboardWriteResult> WriteTextAsync(string text)
    {
        var topLevel = windowHost.TopLevel;
        if (topLevel?.Clipboard is not { } clipboard)
            return new ClipboardUnavailable("Clipboard is unavailable.");

        await ui.InvokeAsync(() => Avalonia.Input.Platform.ClipboardExtensions.SetTextAsync(clipboard, text)).ConfigureAwait(false);
        return ClipboardWritten.Instance;
    }
}

internal sealed class WorkbenchExtensionUiHost(
    EditorService editors,
    ViewTabService viewTabs,
    IToolWindows toolWindows,
    IToolWindowContextResolver toolWindowContexts,
    IWorkbenchPrompts prompts,
    IClipboard clipboard,
    IFilePickerPrompts filePickerPrompts) : IExtensionUiHost
{
    public IEditors CreateEditors(ExtensionId extensionId) => editors.CreateScoped(extensionId);
    public IViewTabs CreateViewTabs(ExtensionId extensionId) => viewTabs.CreateScoped(extensionId);
    public IToolWindows ToolWindows => toolWindows;
    public IToolWindowContextResolver ToolWindowContexts => toolWindowContexts;
    public IDialogs CreateDialogs(ExtensionId extensionId, ScopedLocalizationKey displayName) => prompts.CreateScoped(displayName);
    public IClipboard Clipboard => clipboard;
    public IFilePickerPrompts FilePickerPrompts => filePickerPrompts;
}
