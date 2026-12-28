using System.Collections.Immutable;
using System.Text;
using Noqaro.Extensibility;
using Noqaro.Workbench.FileSystem;
using Noqaro.Workbench.Primitives;
using Noqaro.Workbench.Shell.Pickers;
using Noqaro.Workbench.Workspace;
using Zio;

namespace Noqaro.Workbench.Features.Workspace;

internal sealed class WorkspaceManifestTransferService(
    WorkspaceService workspace,
    FileSystemRegistry fileSystems,
    IPathPickerService pathPicker,
    INotifications notifications,
    ILocalization localization,
    ProductIdentity product)
{
    public async Task<ManagedWorkspaceRecord?> ImportFromPickerAsync(CancellationToken ct = default)
    {
        var manifestUri = await pathPicker.PickAsync(
            new PathPickerRequest(
                localization[L10n.WorkspacePickerImportManifest],
                new PickFile(product.WorkspaceFileExtension),
                ConfirmText: localization[L10n.WorkspaceConfirmImportWorkspace]));

        if (manifestUri is not { } uri)
            return null;

        return await ImportFromFileAsync(uri, ct);
    }

    public async Task<ManagedWorkspaceRecord?> ImportFromFileAsync(ResourceUri manifestUri, CancellationToken ct = default)
    {
        WorkspaceManifest manifest;
        try
        {
            manifest = await ReadManifestFromFileAsync(manifestUri, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or NotSupportedException)
        {
            notifications.Post(localization[L10n.WorkspaceInvalidManifestTitle], ex.Message, NotificationSeverity.Error);
            return null;
        }

        return await workspace.ImportManifestAsync(manifest, localVariables: null, activate: false, ct);
    }

    public async Task<bool> ExportWorkspaceAsync(WorkspaceId workspaceId, CancellationToken ct = default)
    {
        var record = workspace.FindWorkspace(workspaceId);
        if (record is null)
            return false;

        var manifest = BuildExportManifest(record);

        var defaultFileName = record.Name.EndsWith(product.WorkspaceFileExtension, StringComparison.OrdinalIgnoreCase)
            ? record.Name
            : record.Name + product.WorkspaceFileExtension;

        var initialTarget = new ResourceUri(ResourceScheme.File, UPath.Root / defaultFileName);

        var targetUri = await pathPicker.PickAsync(
            new PathPickerRequest(
                localization[L10n.WorkspacePickerExportManifest],
                new SaveFile(initialTarget),
                ConfirmText: localization[L10n.WorkspaceConfirmExportWorkspace]));

        if (targetUri is not { } saveUri)
            return false;

        try
        {
            await WriteManifestToFileAsync(saveUri, manifest, ct).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            notifications.Post(localization[L10n.WorkspaceSaveManifestFailedTitle], ex.Message, NotificationSeverity.Error);
            return false;
        }
    }

    internal static WorkspaceManifest BuildExportManifest(ManagedWorkspaceRecord record)
    {
        var hints = ImmutableDictionary.CreateBuilder<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var mount in record.Mounts)
        {
            foreach (var varName in mount.Source.Variables)
            {
                if (!hints.ContainsKey(varName) &&
                    record.VariableHints.TryGetValue(varName, out var existingHint) &&
                    !string.IsNullOrWhiteSpace(existingHint))
                {
                    hints[varName] = existingHint;
                }
            }
        }

        return new WorkspaceManifest(
            WorkspaceContract.CurrentManifestVersion,
            record.Name,
            hints.ToImmutable(),
            record.Mounts,
            record.Excludes);
    }

    private async Task<WorkspaceManifest> ReadManifestFromFileAsync(ResourceUri manifestUri, CancellationToken ct)
    {
        if (fileSystems.TryGet(manifestUri.Scheme) is not { } fs)
            throw new FileNotFoundException($"No filesystem registered for scheme '{manifestUri.Scheme}'.");

        if (!await fs.FileExistsAsync(manifestUri.Path, ct).ConfigureAwait(false))
            throw new FileNotFoundException($"Workspace manifest '{manifestUri}' was not found.");

        var json = await fs.ReadAllTextAsync(manifestUri.Path, Encoding.UTF8, ct).ConfigureAwait(false);
        return WorkspaceManifestCodec.Parse(json, manifestUri.Path.GetNameWithoutExtension());
    }

    private async Task WriteManifestToFileAsync(ResourceUri manifestUri, WorkspaceManifest manifest, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var fs = fileSystems.GetRequired(manifestUri.Scheme);
        var dir = manifestUri.Path.GetParentOrRoot();
        if (dir != UPath.Root)
            await fs.CreateDirectoryAsync(dir, ct).ConfigureAwait(false);

        await fs.WriteAllTextAsync(manifestUri.Path, WorkspaceManifestCodec.Serialize(manifest), Encoding.UTF8, ct).ConfigureAwait(false);
    }
}
