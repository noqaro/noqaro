using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using Generator.Equals;
using Noqaro.Extensibility;
using Zio;

namespace Noqaro.Workbench.Primitives;

public static class WorkspaceContract
{
    public const int CurrentManifestVersion = HostContractVersion.WorkspaceSchemaVersion;

    public static ImmutableArray<string> DefaultExcludes { get; } =
        [".git", ".vs", ".idea", "bin", "obj", "node_modules", ".venv", "TestResults"];
}

public enum MountMode
{
    ReadWrite,

    ReadOnly
}

public static class MountPath
{
    public static UPath Normalize(UPath rawPath)
    {
        if (rawPath.IsNull || !rawPath.IsAbsolute || rawPath == UPath.Root)
            throw new ArgumentException($"Mount path must be a single-segment absolute path such as '/app', got '{rawPath}'.", nameof(rawPath));

        if (rawPath.FullName.IndexOf('/', 1) >= 0)
            throw new ArgumentException($"Mount path must be a single-segment root path such as '/app', got '{rawPath}'.", nameof(rawPath));

        return rawPath;
    }

    public static bool TryNormalize(string? nameOrPath, out UPath mountPath)
    {
        mountPath = UPath.Empty;
        if (string.IsNullOrWhiteSpace(nameOrPath))
            return false;

        var normalized = nameOrPath.Trim();
        if (!normalized.StartsWith('/'))
            normalized = "/" + normalized;

        if (!UPath.TryParse(normalized, out var parsed) ||
            parsed.IsNull ||
            !parsed.IsAbsolute ||
            parsed == UPath.Root ||
            parsed.FullName.IndexOf('/', 1) >= 0)
        {
            return false;
        }

        mountPath = parsed;
        return true;
    }

    public static string DeriveMountName(ResourceUri source)
    {
        var rawName = source.Path.GetName();
        return !string.IsNullOrWhiteSpace(rawName) ? rawName : source.Scheme.Value;
    }

    public static string DeriveMountName(ResourceLocation source)
    {
        if (!source.HasVariables &&
            source.Template.Evaluate(static _ => null).Value is TemplateEvaluated eval &&
            ResourceUri.TryParse(eval.Value, out var uri))
        {
            return DeriveMountName(uri);
        }

        var parts = source.Raw.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        for (var i = parts.Length - 1; i >= 0; i--)
        {
            var part = parts[i].Trim();
            if (part.Length == 0 || part.Contains(':'))
                continue;

            if (part.StartsWith("${", StringComparison.Ordinal) && part.EndsWith('}') && part.Length > 3)
            {
                var inner = part[2..^1];
                if (TemplateVariableName.IsValid(inner))
                    return inner;
            }

            if (!part.Contains("${", StringComparison.Ordinal))
                return part;
        }

        return source.Variables.Length > 0 ? source.Variables[^1] : "root";
    }
}

public sealed record MountDefinition(
    UPath MountPath,
    ResourceLocation Source,
    MountMode Mode = MountMode.ReadWrite,
    ExtensionId? ProviderExtensionId = null);

public sealed record HostMountReady(ResourceUri ResolvedSource, MountMode EffectiveMode, bool IsCaseSensitive);

public sealed record HostMountConnectionRequired(ResourceUri Target, FileSystemConnectionState State);

public sealed record HostMountUnresolvedVariables(ImmutableArray<string> VariableNames);

public sealed record HostMountMissingFileSystem(ResourceScheme Scheme, ExtensionId? ProviderExtensionId, bool IsExtensionInstalledDisabled = false);

public sealed record HostMountAmbiguousFileSystem(ResourceUri Target, ImmutableArray<ExtensionId> ProviderIds);

public sealed record HostMountTargetUnavailable(string Reason);

public sealed record HostMountConflict(string Reason);

public union HostMountResolution(
    HostMountReady,
    HostMountConnectionRequired,
    HostMountUnresolvedVariables,
    HostMountMissingFileSystem,
    HostMountAmbiguousFileSystem,
    HostMountTargetUnavailable,
    HostMountConflict);

public sealed record HostWorkspaceMount(
    MountId Id,
    MountDefinition Definition,
    HostMountResolution Resolution)
{
    public UPath MountPath => Definition.MountPath;

    public ResourceLocation Source => Definition.Source;

    public ResourceUri? ResolvedSource => Resolution.Value is HostMountReady ready ? ready.ResolvedSource : null;

    public ResourceUri? TargetSource => Resolution.Value switch
    {
        HostMountReady ready => ready.ResolvedSource,
        HostMountConnectionRequired conn => conn.Target,
        HostMountAmbiguousFileSystem amb => amb.Target,
        _ => null
    };

    public MountMode Mode => Definition.Mode;

    public MountMode EffectiveMode => Resolution.Value is HostMountReady ready ? ready.EffectiveMode : Definition.Mode;

    public bool IsReady => Resolution.Value is HostMountReady;

    public bool IsConnecting => Resolution.Value is HostMountConnectionRequired { State.Value: FileSystemConnecting };

    public bool IsConnectionRequired => Resolution.Value is HostMountConnectionRequired;

    public bool IsReadOnly => EffectiveMode == MountMode.ReadOnly;

    public bool IsCaseSensitive => Resolution.Value is not HostMountReady ready || ready.IsCaseSensitive;

    public string Label => Definition.MountPath.GetName();

    public bool ContainsSource(ResourceUri sourceResource, bool isCaseSensitive = false)
    {
        if (TargetSource is not { } target || target.Scheme != sourceResource.Scheme)
            return false;

        var comparison = Resolution.Value is HostMountReady ready
            ? (ready.IsCaseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase)
            : (isCaseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);

        var root = target.Path.FullName;
        var candidate = sourceResource.Path.FullName;
        if (string.Equals(root, candidate, comparison))
            return true;

        var prefix = root == "/" ? "/" : root + "/";
        return candidate.StartsWith(prefix, comparison);
    }

    public WorkspaceMount ToPublicMount()
    {
        MountStatus status = Resolution.Value switch
        {
            HostMountReady ready => new MountReady(ready.ResolvedSource, ready.EffectiveMode == MountMode.ReadOnly, ready.IsCaseSensitive),
            HostMountConnectionRequired conn => new MountUnavailable(conn.State.Value switch
            {
                FileSystemConnecting => $"Connecting to '{conn.Target.Scheme}://'...",
                FileSystemDisconnected { Reason: { Length: > 0 } reason } => reason,
                FileSystemDisconnected { RequiresInteraction: true } => $"Additional steps are required to connect '{conn.Target.Scheme}://'.",
                _ => $"File system '{conn.Target.Scheme}://' is disconnected."
            }),
            HostMountUnresolvedVariables missing => new MountUnavailable($"Unresolved variable(s): {string.Join(", ", missing.VariableNames.Select(static v => $"${{{v}}}"))}"),
            HostMountMissingFileSystem missingFs => new MountUnavailable($"File system '{missingFs.Scheme}://' is unavailable."),
            HostMountAmbiguousFileSystem ambFs => new MountUnavailable($"Multiple extensions provide '{ambFs.Target.Scheme}://'. Select a default provider."),
            HostMountTargetUnavailable unavailable => new MountUnavailable(unavailable.Reason),
            HostMountConflict conflict => new MountUnavailable(conflict.Reason),
            _ => new MountUnavailable("Mount is unavailable.")
        };

        return new WorkspaceMount(Id, MountPath, status);
    }

    public bool TryMapFromSource(ResourceUri sourceResource, out UPath workspacePath) =>
        ToPublicMount().TryGetWorkspacePath(sourceResource, out workspacePath);

    public bool TryMapToSource(UPath workspacePath, out ResourceUri sourceResource) =>
        ToPublicMount().TryGetResource(workspacePath, out sourceResource);
}

public sealed record NoHostWorkspace
{
    private NoHostWorkspace() { }
    public static NoHostWorkspace Instance { get; } = new();
}

public sealed record OpenHostWorkspace(
    WorkspaceId Id,
    string Name,
    ImmutableArray<HostWorkspaceMount> Mounts,
    ImmutableDictionary<string, string> LocalVariables,
    ImmutableArray<string> Excludes)
{
    public ImmutableArray<HostWorkspaceMount> Mounts { get; init; } = Mounts.IsDefault ? [] : Mounts;

    public ImmutableDictionary<string, string> LocalVariables { get; init; } =
        WorkspaceManifest.NormalizeCaseInsensitive(LocalVariables);

    public ImmutableArray<string> Excludes { get; init; } = Excludes.IsDefault ? [] : Excludes;

    public OpenWorkspace ToPublicWorkspace(IExtensionStorage storage) =>
        new(Id, Name, [.. Mounts.Select(static m => m.ToPublicMount())], Excludes, storage);
}

public union HostWorkspaceState(NoHostWorkspace, OpenHostWorkspace);

public static class HostWorkspaceStateExtensions
{
    extension(HostWorkspaceState state)
    {
        public bool IsEmpty => state.Value is NoHostWorkspace;

        public WorkspaceId? Id => state.Value is OpenHostWorkspace open ? open.Id : null;

        public string Name => state.Value is OpenHostWorkspace open ? open.Name : "No Workspace";

        public ImmutableArray<HostWorkspaceMount> Mounts =>
            state.Value is OpenHostWorkspace open ? open.Mounts : [];

        public ImmutableDictionary<string, string> LocalVariables =>
            state.Value is OpenHostWorkspace open
                ? open.LocalVariables
                : ImmutableDictionary<string, string>.Empty.WithComparers(StringComparer.OrdinalIgnoreCase);

        public ImmutableArray<string> Excludes =>
            state.Value is OpenHostWorkspace open ? open.Excludes : WorkspaceContract.DefaultExcludes;

        public WorkspaceState ToPublicState(Func<WorkspaceId, IExtensionStorage> resolveStorage) =>
            state.Value is OpenHostWorkspace open
                ? open.ToPublicWorkspace(resolveStorage(open.Id))
                : NoWorkspace.Instance;

        public bool TryFindMountById(MountId mountId, [NotNullWhen(true)] out HostWorkspaceMount? mount)
        {
            foreach (var candidate in state.Mounts)
            {
                if (candidate.Id == mountId)
                {
                    mount = candidate;
                    return true;
                }
            }

            mount = null;
            return false;
        }

        public bool TryFindMountByPath(UPath workspacePath, [NotNullWhen(true)] out HostWorkspaceMount? mount)
        {
            if (!workspacePath.IsNull && workspacePath.IsAbsolute)
            {
                foreach (var candidate in state.Mounts)
                {
                    if (candidate.TryMapToSource(workspacePath, out _))
                    {
                        mount = candidate;
                        return true;
                    }
                }
            }

            mount = null;
            return false;
        }

        public bool TryFindMountForSource(ResourceUri source, [NotNullWhen(true)] out HostWorkspaceMount? mount)
        {
            HostWorkspaceMount? best = null;
            var bestLen = -1;
            foreach (var candidate in state.Mounts)
            {
                if (candidate.ResolvedSource is { } resolved &&
                    candidate.TryMapFromSource(source, out _) &&
                    resolved.Path.FullName.Length > bestLen)
                {
                    best = candidate;
                    bestLen = resolved.Path.FullName.Length;
                }
            }

            mount = best;
            return mount is not null;
        }

        public bool TryResolveWorkspacePath(ResourceUri source, out UPath workspacePath)
        {
            if (state.TryFindMountForSource(source, out var mount) &&
                mount.TryMapFromSource(source, out workspacePath))
            {
                return true;
            }

            workspacePath = UPath.Empty;
            return false;
        }

        public bool TryResolveSourceUri(UPath workspacePath, out ResourceUri source)
        {
            if (state.TryFindMountByPath(workspacePath, out var mount) &&
                mount.TryMapToSource(workspacePath, out source))
            {
                return true;
            }

            source = default;
            return false;
        }

        public bool ContainsSource(ResourceUri source, Func<ResourceScheme, bool>? isCaseSensitive = null)
        {
            var cs = isCaseSensitive?.Invoke(source.Scheme) ?? OperatingSystem.IsLinux();
            foreach (var candidate in state.Mounts)
            {
                if (candidate.ContainsSource(source, cs))
                    return true;
            }

            return false;
        }
    }
}

[Equatable]
public sealed partial record WorkspaceManifest(
    int SchemaVersion,
    string Name,
    ImmutableDictionary<string, string> VariableHints,
    ImmutableArray<MountDefinition> Mounts,
    ImmutableArray<string> Excludes)
{
    [UnorderedEquality]
    public ImmutableDictionary<string, string> VariableHints { get; init; } =
        NormalizeCaseInsensitive(VariableHints);

    [OrderedEquality]
    public ImmutableArray<MountDefinition> Mounts { get; init; } = Mounts.IsDefault ? [] : Mounts;

    [OrderedEquality]
    public ImmutableArray<string> Excludes { get; init; } = Excludes.IsDefault ? [] : Excludes;

    public static ImmutableArray<string> DefaultExcludes => WorkspaceContract.DefaultExcludes;

    internal static ImmutableDictionary<string, T> NormalizeCaseInsensitive<T>(ImmutableDictionary<string, T>? source)
    {
        if (source is null || source.Count == 0)
            return ImmutableDictionary<string, T>.Empty.WithComparers(StringComparer.OrdinalIgnoreCase);

        if (Equals(source.KeyComparer, StringComparer.OrdinalIgnoreCase))
            return source;

        var builder = ImmutableDictionary.CreateBuilder<string, T>(StringComparer.OrdinalIgnoreCase);
        foreach (var (k, v) in source)
            builder[k] = v;
        return builder.ToImmutable();
    }
}

public sealed record ManagedWorkspaceRecord(
    WorkspaceId Id,
    string Name,
    ImmutableArray<MountDefinition> Mounts,
    ImmutableDictionary<string, string> LocalVariables,
    ImmutableDictionary<string, string> VariableHints,
    ImmutableArray<string> Excludes,
    DateTimeOffset LastOpenedUtc,
    DateTimeOffset? ArchivedAtUtc = null)
{
    public bool IsArchived => ArchivedAtUtc is not null;

    public ImmutableArray<MountDefinition> Mounts { get; init; } = Mounts.IsDefault ? [] : Mounts;

    public ImmutableDictionary<string, string> LocalVariables { get; init; } =
        WorkspaceManifest.NormalizeCaseInsensitive(LocalVariables);

    public ImmutableDictionary<string, string> VariableHints { get; init; } =
        WorkspaceManifest.NormalizeCaseInsensitive(VariableHints);

    public ImmutableArray<string> Excludes { get; init; } = Excludes.IsDefault ? [] : Excludes;
}

public sealed record MountSucceeded(HostWorkspaceMount Mount);

public sealed record MountAlreadyExists(HostWorkspaceMount Existing);

public sealed record MountRejected(string Reason);

public union WorkspaceMountResult(MountSucceeded, MountAlreadyExists, MountRejected);

public sealed record PathVariableResolved(ResourceUri Uri);

public sealed record PathVariableMissing(ImmutableArray<string> VariableNames);

public sealed record PathVariableInvalidResult(string Evaluated, string Reason);

public union PathVariableExpandResult(PathVariableResolved, PathVariableMissing, PathVariableInvalidResult);

public sealed record PathVariableUpdated;

public sealed record PathVariableInUse(string Name, ImmutableArray<UPath> MountPaths);

public sealed record PathVariableInvalid(string Reason);

public union PathVariableMutationResult(PathVariableUpdated, PathVariableInUse, PathVariableInvalid);

public sealed record SourceUpdated(HostWorkspaceMount Mount);

public sealed record SourceAlreadyMounted(HostWorkspaceMount Existing);

public sealed record SourceNotEquivalent;

public sealed record SourceUpdateRejected(string Reason);

public union WorkspaceSourceUpdateResult(
    SourceUpdated,
    SourceAlreadyMounted,
    SourceNotEquivalent,
    SourceUpdateRejected);
