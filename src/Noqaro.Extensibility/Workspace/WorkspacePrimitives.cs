using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using Zio;

namespace Noqaro.Extensibility;

public sealed record MountReady(ResourceUri Root, bool IsReadOnly, bool IsCaseSensitive);

public sealed record MountUnavailable(string Reason);

public union MountStatus(MountReady, MountUnavailable);

public sealed record WorkspaceMount(
    MountId Id,
    UPath Path,
    MountStatus Status)
{
    public string Name => Path.GetName();

    public bool TryGetWorkspacePath(ResourceUri resource, out UPath workspacePath)
    {
        workspacePath = UPath.Empty;
        if (Status.Value is not MountReady ready || ready.Root.Scheme != resource.Scheme)
            return false;

        var comparison = ready.IsCaseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        var root = ready.Root.Path.FullName;
        var candidate = resource.Path.FullName;

        if (string.Equals(root, candidate, comparison))
        {
            workspacePath = Path;
            return true;
        }

        var prefix = root == "/" ? "/" : root + "/";
        if (!candidate.StartsWith(prefix, comparison))
            return false;

        var suffix = candidate[prefix.Length..];
        workspacePath = string.IsNullOrEmpty(suffix) ? Path : Path / suffix;
        return true;
    }

    public bool TryGetResource(UPath workspacePath, out ResourceUri resource)
    {
        resource = default;
        if (Status.Value is not MountReady ready || workspacePath.IsNull || !workspacePath.IsAbsolute)
            return false;

        var comparison = ready.IsCaseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        var mountPrefix = Path.FullName;
        var candidate = workspacePath.FullName;

        if (string.Equals(candidate, mountPrefix, comparison))
        {
            resource = ready.Root;
            return true;
        }

        var prefixWithSlash = mountPrefix + "/";
        if (!candidate.StartsWith(prefixWithSlash, comparison))
            return false;

        var relative = candidate[prefixWithSlash.Length..];
        resource = new ResourceUri(
            ready.Root.Scheme,
            string.IsNullOrEmpty(relative) ? ready.Root.Path : ready.Root.Path / relative);
        return true;
    }
}

public sealed record NoWorkspace
{
    private NoWorkspace() { }
    public static NoWorkspace Instance { get; } = new();
}

public sealed record OpenWorkspace(
    WorkspaceId Id,
    string Name,
    ImmutableArray<WorkspaceMount> Mounts,
    ImmutableArray<string> Excludes,
    IExtensionStorage Storage)
{
    public ImmutableArray<WorkspaceMount> Mounts { get; init; } = Mounts.IsDefault ? [] : Mounts;
    public ImmutableArray<string> Excludes { get; init; } = Excludes.IsDefault ? [] : Excludes;
    public IExtensionStorage Storage { get; init; } = Storage ?? throw new ArgumentNullException(nameof(Storage));

    public bool Equals(OpenWorkspace? other) =>
        other is not null &&
        Id == other.Id &&
        string.Equals(Name, other.Name, StringComparison.Ordinal) &&
        Mounts.SequenceEqual(other.Mounts) &&
        Excludes.SequenceEqual(other.Excludes, StringComparer.OrdinalIgnoreCase);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Id);
        hash.Add(Name, StringComparer.Ordinal);
        foreach (var mount in Mounts)
            hash.Add(mount);
        foreach (var exclude in Excludes)
            hash.Add(exclude, StringComparer.OrdinalIgnoreCase);
        return hash.ToHashCode();
    }

    public bool TryFindMount(MountId id, [NotNullWhen(true)] out WorkspaceMount? mount)
    {
        foreach (var candidate in Mounts)
        {
            if (candidate.Id == id)
            {
                mount = candidate;
                return true;
            }
        }

        mount = null;
        return false;
    }

    public bool TryFindMount(UPath workspacePath, [NotNullWhen(true)] out WorkspaceMount? mount)
    {
        if (!workspacePath.IsNull && workspacePath.IsAbsolute)
        {
            foreach (var candidate in Mounts)
            {
                if (candidate.TryGetResource(workspacePath, out _))
                {
                    mount = candidate;
                    return true;
                }
            }
        }

        mount = null;
        return false;
    }

    public bool TryFindMount(ResourceUri resource, [NotNullWhen(true)] out WorkspaceMount? mount)
    {
        WorkspaceMount? best = null;
        var bestLen = -1;
        foreach (var candidate in Mounts)
        {
            if (candidate.Status.Value is MountReady ready &&
                candidate.TryGetWorkspacePath(resource, out _) &&
                ready.Root.Path.FullName.Length > bestLen)
            {
                best = candidate;
                bestLen = ready.Root.Path.FullName.Length;
            }
        }

        mount = best;
        return mount is not null;
    }

    public bool TryGetWorkspacePath(ResourceUri resource, out UPath workspacePath)
    {
        if (TryFindMount(resource, out var mount) && mount.TryGetWorkspacePath(resource, out workspacePath))
            return true;

        workspacePath = UPath.Empty;
        return false;
    }

    public bool TryGetResource(UPath workspacePath, out ResourceUri resource)
    {
        if (TryFindMount(workspacePath, out var mount) && mount.TryGetResource(workspacePath, out resource))
            return true;

        resource = default;
        return false;
    }
}

public union WorkspaceState(NoWorkspace, OpenWorkspace);

public static class WorkspaceExtensions
{
    extension(WorkspaceState state)
    {
        public bool IsOpen => state.Value is OpenWorkspace;

        public ImmutableArray<WorkspaceMount> Mounts =>
            state.Value is OpenWorkspace open ? open.Mounts : [];

        public bool TryFindMount(MountId id, [NotNullWhen(true)] out WorkspaceMount? mount)
        {
            if (state.Value is OpenWorkspace open)
                return open.TryFindMount(id, out mount);

            mount = null;
            return false;
        }

        public bool TryFindMount(UPath workspacePath, [NotNullWhen(true)] out WorkspaceMount? mount)
        {
            if (state.Value is OpenWorkspace open)
                return open.TryFindMount(workspacePath, out mount);

            mount = null;
            return false;
        }

        public bool TryFindMount(ResourceUri resource, [NotNullWhen(true)] out WorkspaceMount? mount)
        {
            if (state.Value is OpenWorkspace open)
                return open.TryFindMount(resource, out mount);

            mount = null;
            return false;
        }

        public bool TryGetWorkspacePath(ResourceUri resource, out UPath workspacePath)
        {
            if (state.Value is OpenWorkspace open)
                return open.TryGetWorkspacePath(resource, out workspacePath);

            workspacePath = UPath.Empty;
            return false;
        }

        public bool TryGetResource(UPath workspacePath, out ResourceUri resource)
        {
            if (state.Value is OpenWorkspace open)
                return open.TryGetResource(workspacePath, out resource);

            resource = default;
            return false;
        }
    }

    extension(IWorkspace workspace)
    {
        public bool IsOpen => workspace.State.CurrentValue.IsOpen;

        public ImmutableArray<WorkspaceMount> Mounts => workspace.State.CurrentValue.Mounts;

        public bool TryFindMount(MountId id, [NotNullWhen(true)] out WorkspaceMount? mount) =>
            workspace.State.CurrentValue.TryFindMount(id, out mount);

        public bool TryFindMount(UPath workspacePath, [NotNullWhen(true)] out WorkspaceMount? mount) =>
            workspace.State.CurrentValue.TryFindMount(workspacePath, out mount);

        public bool TryFindMount(ResourceUri resource, [NotNullWhen(true)] out WorkspaceMount? mount) =>
            workspace.State.CurrentValue.TryFindMount(resource, out mount);

        public bool TryGetWorkspacePath(ResourceUri resource, out UPath workspacePath) =>
            workspace.State.CurrentValue.TryGetWorkspacePath(resource, out workspacePath);

        public bool TryGetResource(UPath workspacePath, out ResourceUri resource) =>
            workspace.State.CurrentValue.TryGetResource(workspacePath, out resource);
    }
}
