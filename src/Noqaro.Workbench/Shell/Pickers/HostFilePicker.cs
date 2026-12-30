using Noqaro.Workbench.Workspace;
using Noqaro.Extensibility;
using Noqaro.Workbench.FileSystem;
using Zio;

namespace Noqaro.Workbench.Platform;

public sealed class HostFilePicker(
    ExtensionId extensionId,
    ScopedLocalizationKey displayName,
    IFilePickerPort port,
    FileSystemRegistry fileSystems) : IFilePicker
{
    private readonly PathPickerAttribution _attribution = new(extensionId, displayName);

    public async Task<FilePickResult> PickFileAsync(FilePickerOptions? options = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var picked = await port.PickFileAsync(options ?? new FilePickerOptions(), _attribution).ConfigureAwait(false);
        return ResolveFile(picked);
    }

    public async Task<FilePickResult> PickSaveFileAsync(SaveFilePickerOptions? options = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var picked = await port.PickSaveFileAsync(options ?? new SaveFilePickerOptions(), _attribution).ConfigureAwait(false);
        return ResolveFile(picked);
    }

    public async Task<FolderPickResult> PickFolderAsync(FolderPickerOptions? options = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var picked = await port.PickFolderAsync(options ?? new FolderPickerOptions(), _attribution).ConfigureAwait(false);
        if (picked is not { } uri)
            return PickCanceled.Instance;

        var fs = fileSystems.TryGet(uri.Scheme);
        if (fs is null)
            return new PickDenied($"File system scheme '{uri.Scheme}' is not registered.");

        var name = uri.Path.GetName();
        return new FolderPicked(uri, string.IsNullOrEmpty(name) ? uri.Scheme.Value : name, new DirectoryEntryAsync(fs, uri.Path));
    }

    private FilePickResult ResolveFile(ResourceUri? picked)
    {
        if (picked is not { } uri)
            return PickCanceled.Instance;

        var fs = fileSystems.TryGet(uri.Scheme);
        if (fs is null)
            return new PickDenied($"File system scheme '{uri.Scheme}' is not registered.");

        var name = uri.Path.GetName();
        return new FilePicked(uri, string.IsNullOrEmpty(name) ? uri.ToString() : name, new FileEntryAsync(fs, uri.Path));
    }
}
