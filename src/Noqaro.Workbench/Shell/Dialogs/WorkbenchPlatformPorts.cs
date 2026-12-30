using Avalonia.Input.Platform;
using Noqaro.Workbench.Platform;
using Noqaro.Workbench.Workspace;
using Noqaro.Extensibility;
using Noqaro.Workbench.Shell.Pickers;
using Noqaro.Workbench.Shell.Threading;
using Noqaro.Workbench.Shell.Windowing;
using Zio;

namespace Noqaro.Workbench.Features.Platform;

internal sealed class WorkbenchFilePickerPort(
    WorkbenchWindowHost windowHost,
    IPathPickerService pathPicker,
    ILocalization localization) : IFilePickerPort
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

internal sealed class WorkbenchClipboardPort(WorkbenchWindowHost windowHost, IUiDispatcher ui) : Noqaro.Extensibility.IClipboard
{
    public async Task<ClipboardTextResult> ReadTextAsync()
    {
        var topLevel = windowHost.TopLevel;
        if (topLevel?.Clipboard is not { } clipboard)
            return new ClipboardUnavailable("Clipboard is unavailable.");

        var text = await ui.InvokeAsync(() => clipboard.TryGetTextAsync()).ConfigureAwait(false);
        return string.IsNullOrEmpty(text)
            ? ClipboardEmpty.Instance
            : new ClipboardText(text);
    }

    public async Task<ClipboardWriteResult> WriteTextAsync(string text)
    {
        var topLevel = windowHost.TopLevel;
        if (topLevel?.Clipboard is not { } clipboard)
            return new ClipboardUnavailable("Clipboard is unavailable.");

        await ui.InvokeAsync(() => clipboard.SetTextAsync(text)).ConfigureAwait(false);
        return ClipboardWritten.Instance;
    }
}
