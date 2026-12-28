using System.Collections.Immutable;
using Generator.Equals;
using Noqaro.Extensibility;
using Noqaro.Workbench.Primitives;
using Zio;

namespace Noqaro.Workbench.Shell.Chrome;

internal sealed record NavigationTarget(
    UPath? WorkspacePath,
    ResourceUri? SourceUri,
    bool IsDirectory);

public sealed record BreadcrumbSegment(
    string Name,
    UPath? WorkspacePath,
    ResourceUri? SourceUri,
    bool IsDirectory,
    bool ShowIcon,
    IconSource Icon,
    bool IsLast);

internal sealed record DirectoryPopupItem(
    string Name,
    UPath WorkspacePath,
    ResourceUri SourceUri,
    bool IsDirectory,
    IconSource Icon);

[Equatable]
internal sealed partial record BreadcrumbSnapshot(
    [property: OrderedEquality] ImmutableArray<BreadcrumbSegment> Segments)
{
    public static BreadcrumbSnapshot Empty { get; } = new([]);
}

internal static class BreadcrumbBuilder
{
    public static BreadcrumbSnapshot BuildSegments(
        NavigationTarget? target,
        HostWorkspaceState workspace,
        Func<ResourceUri, IconSource> resolveFileEditorIcon)
    {
        if (target is null)
            return BreadcrumbSnapshot.Empty;

        var resolvedWorkspacePath = target.WorkspacePath;
        if (resolvedWorkspacePath is null &&
            target.SourceUri is { } src &&
            workspace.TryResolveWorkspacePath(src, out var mappedPath))
        {
            resolvedWorkspacePath = mappedPath;
        }

        if (resolvedWorkspacePath is { } wsPath)
            return BuildWorkspaceSegments(wsPath, target, workspace, resolveFileEditorIcon);

        if (target.SourceUri is { } externalUri)
            return BuildExternalSegments(externalUri, target.IsDirectory, resolveFileEditorIcon);

        return BreadcrumbSnapshot.Empty;
    }

    private static BreadcrumbSnapshot BuildWorkspaceSegments(
        UPath workspacePath,
        NavigationTarget target,
        HostWorkspaceState workspace,
        Func<ResourceUri, IconSource> resolveFileEditorIcon)
    {
        var parts = workspacePath.FullName.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
            return BreadcrumbSnapshot.Empty;

        var builder = ImmutableArray.CreateBuilder<BreadcrumbSegment>(parts.Length);
        var current = UPath.Root;

        for (var i = 0; i < parts.Length; i++)
        {
            current /= parts[i];
            var isFirst = i == 0;
            var isLast = i == parts.Length - 1;
            var isDirectory = !isLast || target.IsDirectory;
            var segmentSource = isLast && target.SourceUri is not null
                ? target.SourceUri
                : workspace.TryResolveSourceUri(current, out var mappedSource)
                    ? mappedSource
                    : null;

            var showIcon = isFirst || isLast;
            var icon = showIcon
                ? ResourceIcons.ForEntry(isDirectory, segmentSource, resolveFileEditorIcon)
                : IconSource.None;

            builder.Add(new BreadcrumbSegment(
                parts[i],
                current,
                segmentSource,
                isDirectory,
                showIcon,
                icon,
                isLast));
        }

        return new BreadcrumbSnapshot(builder.MoveToImmutable());
    }

    private static BreadcrumbSnapshot BuildExternalSegments(
        ResourceUri resource,
        bool isTargetDirectory,
        Func<ResourceUri, IconSource> resolveFileEditorIcon)
    {
        var parts = resource.Path.FullName.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
            parts = [resource.ToString()];

        var builder = ImmutableArray.CreateBuilder<BreadcrumbSegment>(parts.Length);
        for (var i = 0; i < parts.Length; i++)
        {
            var isFirst = i == 0;
            var isLast = i == parts.Length - 1;
            var isDirectory = !isLast || isTargetDirectory;
            var showIcon = isFirst || isLast;
            var icon = showIcon
                ? ResourceIcons.ForEntry(isDirectory, isLast ? resource : null, resolveFileEditorIcon)
                : IconSource.None;

            builder.Add(new BreadcrumbSegment(
                parts[i],
                WorkspacePath: null,
                SourceUri: isLast ? resource : null,
                IsDirectory: isDirectory,
                ShowIcon: showIcon,
                Icon: icon,
                IsLast: isLast));
        }

        return new BreadcrumbSnapshot(builder.MoveToImmutable());
    }
}
