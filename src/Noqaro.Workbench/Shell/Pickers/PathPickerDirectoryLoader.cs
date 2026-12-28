using System.Collections.Immutable;
using System.Security;
using Noqaro.Extensibility;
using Noqaro.Workbench.FileSystem;
using Noqaro.Workbench.Workspace;
using Zio;
using Zio.FileSystems;

namespace Noqaro.Workbench.Shell.Pickers;

internal sealed record PathPickerListingLoaded(DirectoryListing Listing);

internal sealed record PathPickerListingFailed(PathPickerErrorKind Kind, string Message);

internal union PathPickerReadResult(
    PathPickerListingLoaded,
    PathPickerListingFailed);

internal static class PathPickerDirectoryLoader
{
    public static async Task<PathPickerReadResult> ReadListingAsync(
        FileSystemRegistry fileSystems,
        ILocalization localization,
        ResourceScheme scheme,
        UPath path,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (fileSystems.TryGet(scheme) is not { } fs)
        {
            return new PathPickerListingFailed(
                PathPickerErrorKind.UnknownScheme,
                localization.Format(L10n.PathPickerErrorUnknownScheme, ("scheme", scheme.Value)));
        }

        try
        {
            if (path != UPath.Root)
            {
                if (await fs.FileExistsAsync(path, ct).ConfigureAwait(false))
                {
                    return new PathPickerListingFailed(
                        PathPickerErrorKind.NotDirectory,
                        localization.Format(L10n.PathPickerErrorNotDirectory, ("path", path.FullName)));
                }

                if (!await fs.DirectoryExistsAsync(path, ct).ConfigureAwait(false))
                {
                    return new PathPickerListingFailed(
                        PathPickerErrorKind.DirectoryNotFound,
                        localization.Format(L10n.PathPickerErrorDirectoryNotFound, ("path", path.FullName)));
                }
            }

            var fsReadOnly = fileSystems.IsReadOnly(scheme);
            var ignoreDirectoryReadOnlyBit = OperatingSystem.IsWindows() && fs is PhysicalFileSystemAsync;
            var entries = ImmutableArray.CreateBuilder<FileSystemEntryItem>();

            await foreach (var item in fs.EnumerateItemsAsync(path, SearchOption.TopDirectoryOnly, cancellationToken: ct).ConfigureAwait(false))
            {
                ct.ThrowIfCancellationRequested();
                var name = item.GetName();
                var childPath = path / name;
                var isHidden = item.IsHidden || (name.Length > 1 && name[0] == '.');
                var attrReadOnly = item.Attributes.HasFlag(FileAttributes.ReadOnly) &&
                                   !(item.IsDirectory && ignoreDirectoryReadOnlyBit);

                entries.Add(new FileSystemEntryItem(
                    childPath,
                    name,
                    item.IsDirectory,
                    item.IsDirectory ? null : item.Length,
                    PathPickerFormatting.ToNullableDateTime(item.CreationTime),
                    PathPickerFormatting.ToNullableDateTime(item.LastWriteTime),
                    PathPickerFormatting.ToNullableDateTime(item.LastAccessTime),
                    item.Attributes,
                    isHidden,
                    fsReadOnly || attrReadOnly));
            }

            return new PathPickerListingLoaded(new DirectoryListing(
                new ResourceUri(scheme, path),
                fsReadOnly,
                PathPickerPathParser.BuildBreadcrumbs(path),
                entries.ToImmutable()));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException or NotSupportedException)
        {
            return new PathPickerListingFailed(PathPickerErrorKind.AccessDenied, ex.Message);
        }
        catch (Exception ex) when (ex is DirectoryNotFoundException or FileNotFoundException)
        {
            return new PathPickerListingFailed(PathPickerErrorKind.DirectoryNotFound, ex.Message);
        }
        catch (Exception ex) when (ex is PathTooLongException or IOException or ObjectDisposedException)
        {
            return new PathPickerListingFailed(PathPickerErrorKind.ReadFailed, ex.Message);
        }
    }
}
