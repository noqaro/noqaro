using System.Collections.Immutable;
using System.Security;

using Noqaro.Extensibility;
using Noqaro.Workbench.FileSystem;
using Noqaro.Workbench.Primitives;
using Zio;
using Zio.FileSystems;

namespace Noqaro.Workbench.Workspace;

public sealed record WorkspaceEntryItem(
    UPath WorkspacePath,
    ResourceUri SourceUri,
    string Name,
    bool IsDirectory,
    bool IsReadOnly);

public sealed record DirectoryListed(ImmutableArray<WorkspaceEntryItem> Items);
public sealed record DirectoryAccessDenied(string Reason);
public sealed record DirectoryNotFound(string Reason);
public sealed record DirectoryReadFailed(string Reason);

public union DirectoryListResult(
    DirectoryListed,
    DirectoryAccessDenied,
    DirectoryNotFound,
    DirectoryReadFailed);

public sealed class WorkspaceFileService(
    WorkspaceService workspace,
    FileSystemRegistry fileSystems,
    IWorkspaceCloseGuard closeGuard,
    IDocuments documents,
    ISettings? settings = null,
    BuiltInHostSettings? hostSettings = null)
{
    public Task<DirectoryListResult> EnumerateChildrenAsync(
        UPath workspaceDirectory,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return workspace.Current.TryFindMountByPath(workspaceDirectory, out var mount)
            ? EnumerateChildrenAsync(mount, workspaceDirectory, applyExcludes: false, cancellationToken)
            : Task.FromResult<DirectoryListResult>(new DirectoryNotFound($"Path '{workspaceDirectory}' is not in an active mount."));
    }

    public async Task<DirectoryListResult> EnumerateChildrenAsync(
        HostWorkspaceMount mount,
        UPath workspaceDirectory,
        bool applyExcludes = false,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!mount.IsReady || !mount.TryMapToSource(workspaceDirectory, out var sourceDir))
            return new DirectoryNotFound($"Mount '{mount.MountPath}' is unavailable.");

        if (fileSystems.TryGet(sourceDir.Scheme) is not { } fs)
            return new DirectoryNotFound($"File system '{sourceDir.Scheme}' is not registered.");

        try
        {
            if (!await fs.DirectoryExistsAsync(sourceDir.Path, cancellationToken).ConfigureAwait(false))
                return new DirectoryNotFound($"Directory '{sourceDir.Path}' does not exist.");

            var globalExcludes = settings is not null && hostSettings is not null
                ? settings.Get(hostSettings.WorkspaceExcludes)
                : WorkspaceContract.DefaultExcludes;
            var excludes = WorkspacePathRules.MergeExcludes(globalExcludes, workspace.Current.Excludes);

            var entries = new List<FileSystemItemAsync>();
            await foreach (var item in fs.EnumerateItemsAsync(sourceDir.Path, SearchOption.TopDirectoryOnly, cancellationToken: cancellationToken).ConfigureAwait(false))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (applyExcludes && WorkspacePathRules.IsExcluded(item.GetName(), excludes))
                    continue;
                entries.Add(item);
            }

            entries.Sort(static (a, b) =>
            {
                var aDir = a.IsDirectory ? 0 : 1;
                var bDir = b.IsDirectory ? 0 : 1;
                var kindCmp = aDir.CompareTo(bDir);
                return kindCmp != 0 ? kindCmp : StringComparer.OrdinalIgnoreCase.Compare(a.GetName(), b.GetName());
            });

            var fsReadOnly = fileSystems.IsReadOnly(sourceDir.Scheme);
            var ignoreDirectoryReadOnlyBit = OperatingSystem.IsWindows() && fs is PhysicalFileSystemAsync;
            var builder = ImmutableArray.CreateBuilder<WorkspaceEntryItem>(entries.Count);
            foreach (var entry in entries)
            {
                var name = entry.GetName();
                var childPath = sourceDir.Path / name;
                var itemSource = new ResourceUri(sourceDir.Scheme, childPath);
                if (!mount.TryMapFromSource(itemSource, out var wsPath))
                    continue;

                var attrReadOnly = entry.Attributes.HasFlag(FileAttributes.ReadOnly) &&
                                   !(entry.IsDirectory && ignoreDirectoryReadOnlyBit);
                var isReadOnly = mount.IsReadOnly || fsReadOnly || attrReadOnly;
                builder.Add(new WorkspaceEntryItem(
                    wsPath,
                    itemSource,
                    name,
                    entry.IsDirectory,
                    isReadOnly));
            }

            return new DirectoryListed(builder.ToImmutable());
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException or NotSupportedException)
        {
            return new DirectoryAccessDenied(ex.Message);
        }
        catch (Exception ex) when (ex is DirectoryNotFoundException or FileNotFoundException)
        {
            return new DirectoryNotFound(ex.Message);
        }
        catch (Exception ex) when (ex is PathTooLongException or IOException or ObjectDisposedException)
        {
            return new DirectoryReadFailed(ex.Message);
        }
    }

    public Task<WorkspaceEntryItem> CreateFileAsync(
        UPath parentWorkspaceDir,
        string fileName,
        CancellationToken cancellationToken = default) =>
        CreateEntryAsync(parentWorkspaceDir, fileName, isDirectory: false, cancellationToken);

    public Task<WorkspaceEntryItem> CreateDirectoryAsync(
        UPath parentWorkspaceDir,
        string folderName,
        CancellationToken cancellationToken = default) =>
        CreateEntryAsync(parentWorkspaceDir, folderName, isDirectory: true, cancellationToken);

    private async Task<WorkspaceEntryItem> CreateEntryAsync(
        UPath parentWorkspaceDir,
        string name,
        bool isDirectory,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ValidateSegmentName(name);
        var trimmed = name.Trim();
        var (mount, fs, sourceParent) = RequireWritableMountAndSource(parentWorkspaceDir);
        var destination = sourceParent.Path / trimmed;

        if (await fs.FileExistsAsync(destination, cancellationToken).ConfigureAwait(false) ||
            await fs.DirectoryExistsAsync(destination, cancellationToken).ConfigureAwait(false))
        {
            throw new IOException($"An item named '{trimmed}' already exists.");
        }

        if (isDirectory)
        {
            await fs.CreateDirectoryAsync(destination, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await using (await fs.OpenFileAsync(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, cancellationToken).ConfigureAwait(false))
            {
            }
        }

        var sourceUri = new ResourceUri(sourceParent.Scheme, destination);
        mount.TryMapFromSource(sourceUri, out var wsPath);
        return new WorkspaceEntryItem(wsPath, sourceUri, trimmed, isDirectory, mount.IsReadOnly);
    }

    public async Task<bool> DeleteAsync(
        UPath itemWorkspacePath,
        CancellationToken cancellationToken = default)
    {
        var (mount, fs, source) = RequireWritableMountAndSource(itemWorkspacePath);
        if (itemWorkspacePath == mount.MountPath)
            throw new InvalidOperationException("Use Unmount to detach a workspace mount root.");

        var isDir = await fs.DirectoryExistsAsync(source.Path, cancellationToken).ConfigureAwait(false);
        if (!isDir && !await fs.FileExistsAsync(source.Path, cancellationToken).ConfigureAwait(false))
            return false;

        if (!await CloseAffectedDocumentsAsync(source, isDir, cancellationToken).ConfigureAwait(false))
            return false;

        if (isDir)
            await fs.DeleteDirectoryAsync(source.Path, isRecursive: true, cancellationToken).ConfigureAwait(false);
        else
            await fs.DeleteFileAsync(source.Path, cancellationToken).ConfigureAwait(false);

        return true;
    }

    private (HostWorkspaceMount Mount, IFileSystemAsync FileSystem, ResourceUri Source) RequireWritableMountAndSource(UPath workspacePath)
    {
        if (!workspace.Current.TryFindMountByPath(workspacePath, out var mount) ||
            !mount.TryMapToSource(workspacePath, out var source))
        {
            throw new DirectoryNotFoundException($"Path '{workspacePath}' does not belong to any active mount.");
        }

        if (!mount.IsReady)
            throw new IOException($"Mount '{mount.MountPath}' is currently unavailable.");

        if (mount.IsReadOnly)
            throw new UnauthorizedAccessException($"Mount '{mount.MountPath}' is read-only.");

        return (mount, fileSystems.GetRequired(source.Scheme), source);
    }

    private Task<bool> CloseAffectedDocumentsAsync(ResourceUri target, bool isDirectory, CancellationToken cancellationToken)
    {
        bool Matches(ResourceUri candidate)
        {
            if (fileSystems.AreSameResource(candidate, target))
                return true;

            if (!isDirectory || candidate.Scheme != target.Scheme)
                return false;

            var prefix = target.Path.FullName.TrimEnd('/') + "/";
            var comparison = fileSystems.IsCaseSensitive(target.Scheme)
                ? StringComparison.Ordinal
                : StringComparison.OrdinalIgnoreCase;
            return candidate.Path.FullName.StartsWith(prefix, comparison);
        }

        return WorkspaceDocumentCloser.CloseMatchingAsync(closeGuard, documents, Matches, cancellationToken);
    }

    private static void ValidateSegmentName(string name)
    {
        var trimmed = name.Trim();
        if (string.IsNullOrEmpty(trimmed) || trimmed is "." or ".." || trimmed.Contains('/') || trimmed.Contains('\\'))
            throw new ArgumentException($"Invalid file or folder name '{name}'.", nameof(name));
    }
}
