using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization;
using Generator.Equals;
using Noqaro.Extensibility;
using Noqaro.Kernel.Settings;
using Zio;

namespace Noqaro.Kernel.Workspaces;

public static class WorkspaceContract
{
    public const int CurrentManifestVersion = HostContractVersion.WorkspaceSchemaVersion;

    public static ImmutableArray<string> DefaultExcludes => KernelSettings.DefaultWorkspaceExcludes;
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

    public ResourceUri? TargetSource => Resolution switch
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
        MountStatus status = Resolution switch
        {
            HostMountReady ready => new MountReady(ready.ResolvedSource, ready.EffectiveMode == MountMode.ReadOnly, ready.IsCaseSensitive),
            HostMountConnectionRequired conn => new MountUnavailable(conn.State switch
            {
                FileSystemConnecting => $"Connecting to '{conn.Target.Scheme}://'...",
                FileSystemDisconnected { Reason: { Length: > 0 } reason } => reason,
                FileSystemDisconnected { RequiresInteraction: true } => $"Additional steps are required to connect '{conn.Target.Scheme}://'.",
                FileSystemDisconnected or FileSystemConnected => $"File system '{conn.Target.Scheme}://' is disconnected."
            }),
            HostMountUnresolvedVariables missing => new MountUnavailable($"Unresolved variable(s): {string.Join(", ", missing.VariableNames.Select(static v => $"${{{v}}}"))}"),
            HostMountMissingFileSystem missingFs => new MountUnavailable($"File system '{missingFs.Scheme}://' is unavailable."),
            HostMountAmbiguousFileSystem ambFs => new MountUnavailable($"Multiple extensions provide '{ambFs.Target.Scheme}://'. Select a default provider."),
            HostMountTargetUnavailable unavailable => new MountUnavailable(unavailable.Reason),
            HostMountConflict conflict => new MountUnavailable(conflict.Reason)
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

[Equatable]
public sealed partial record WorkspaceOpenTabRecord(
    ResourceUri Resource,
    EditorId EditorId);

[Equatable]
public sealed partial record WorkspaceSessionRecord(
    WorkspaceId Id,
    [property: OrderedEquality] ImmutableArray<string> ExpandedPaths,
    [property: OrderedEquality] ImmutableArray<WorkspaceOpenTabRecord> OpenTabs,
    WorkspaceOpenTabRecord? ActiveTab);

internal sealed record WorkspaceMountJsonDto(
    string? At,
    string? Source,
    string? Mode,
    string? Provider)
{
    public static WorkspaceMountJsonDto FromDefinition(MountDefinition definition) =>
        new(
            definition.MountPath.FullName,
            definition.Source.ToString(),
            definition.Mode == MountMode.ReadOnly ? "readOnly" : null,
            definition.ProviderExtensionId?.Value);

    public bool TryToDefinition([NotNullWhen(true)] out MountDefinition? definition, out string? error)
    {
        definition = null;
        if (string.IsNullOrWhiteSpace(At) || !MountPath.TryNormalize(At, out var mountPath))
        {
            error = $"Invalid mount path '{At}'.";
            return false;
        }

        if (string.IsNullOrWhiteSpace(Source) || !ResourceLocation.TryParse(Source, out var source))
        {
            error = $"Invalid mount source '{Source}'. Expected 'scheme:/path' or '${{var}}/sub'.";
            return false;
        }

        var mode = string.Equals(Mode, "readOnly", StringComparison.OrdinalIgnoreCase)
            ? MountMode.ReadOnly
            : MountMode.ReadWrite;
        ExtensionId? provider = !string.IsNullOrWhiteSpace(Provider) && IdentifierGrammar.IsValidExtensionId(Provider)
            ? new ExtensionId(Provider)
            : null;

        definition = new MountDefinition(mountPath, source, mode, provider);
        error = null;
        return true;
    }
}

public static class WorkspacePathRules
{
    public static WorkspaceId EmptySessionId { get; } = new(Guid.Empty);

    public static UPath PickUniqueMountPath(string preferredName, IEnumerable<MountDefinition> existingMounts)
    {
        var baseName = SanitizeMountName(preferredName);
        var used = existingMounts
            .Select(static m => m.MountPath.GetName())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        if (!used.Contains(baseName))
            return new UPath("/" + baseName);

        var suffix = 2;
        while (used.Contains($"{baseName}-{suffix}"))
            suffix++;

        return new UPath($"/{baseName}-{suffix}");
    }

    public static bool IsExcluded(string pathOrName, ImmutableArray<string> excludes)
    {
        if (string.IsNullOrEmpty(pathOrName))
            return true;

        var normalizedPath = pathOrName.Replace('\\', '/').Trim('/');
        if (string.IsNullOrEmpty(normalizedPath))
            return true;

        var segments = normalizedPath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        foreach (var rawPattern in excludes)
        {
            if (string.IsNullOrWhiteSpace(rawPattern))
                continue;

            var pattern = rawPattern.Replace('\\', '/').Trim().Trim('/');
            var hasRecursivePrefix = pattern.StartsWith("**/", StringComparison.Ordinal);
            if (hasRecursivePrefix)
                pattern = pattern[3..];

            if (pattern.Contains('/'))
            {
                if (System.IO.Enumeration.FileSystemName.MatchesSimpleExpression(pattern, normalizedPath, ignoreCase: true) ||
                    (hasRecursivePrefix && System.IO.Enumeration.FileSystemName.MatchesSimpleExpression("*/" + pattern, normalizedPath, ignoreCase: true)))
                {
                    return true;
                }
                continue;
            }

            foreach (var segment in segments)
            {
                if (System.IO.Enumeration.FileSystemName.MatchesSimpleExpression(pattern, segment, ignoreCase: true))
                    return true;
            }
        }

        return false;
    }

    public static ImmutableArray<string> MergeExcludes(
        ImmutableArray<string> globalExcludes,
        ImmutableArray<string> workspaceExcludes)
    {
        var globalLen = globalExcludes.IsDefault ? 0 : globalExcludes.Length;
        var wsLen = workspaceExcludes.IsDefault ? 0 : workspaceExcludes.Length;
        if (globalLen == 0 && wsLen == 0)
            return [];

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var builder = ImmutableArray.CreateBuilder<string>(globalLen + wsLen);

        if (globalLen > 0)
        {
            foreach (var raw in globalExcludes)
            {
                if (!string.IsNullOrWhiteSpace(raw) && seen.Add(raw.Trim()))
                    builder.Add(raw.Trim());
            }
        }

        if (wsLen > 0)
        {
            foreach (var raw in workspaceExcludes)
            {
                if (!string.IsNullOrWhiteSpace(raw) && seen.Add(raw.Trim()))
                    builder.Add(raw.Trim());
            }
        }

        return builder.ToImmutable();
    }

    private static string SanitizeMountName(string name)
    {
        var trimmed = name.Trim().Trim('/');
        if (string.IsNullOrWhiteSpace(trimmed) || trimmed is "." or ".." || trimmed.Contains(':'))
            return "root";

        return trimmed.Replace('/', '_').Replace('\\', '_');
    }
}

public static partial class WorkspaceManifestCodec
{
    [JsonSourceGenerationOptions(
        WriteIndented = true,
        PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow)]
    [JsonSerializable(typeof(ManifestDto))]
    private sealed partial class ManifestJsonContext : JsonSerializerContext;

    private sealed record ManifestDto(
        int? SchemaVersion,
        string? Name,
        Dictionary<string, string>? Variables,
        List<WorkspaceMountJsonDto>? Mounts,
        List<string>? Excludes);

    public static WorkspaceManifest Parse(string json, string? fallbackName = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);
        var dto = JsonSerializer.Deserialize(json, ManifestJsonContext.Default.ManifestDto)
            ?? throw new InvalidDataException("Invalid workspace manifest JSON.");

        if (dto.SchemaVersion is not { } version)
            throw new InvalidDataException("Workspace manifest must specify 'schemaVersion'.");
        if (version != WorkspaceContract.CurrentManifestVersion)
            throw new InvalidDataException($"Unsupported workspace schema version '{version}'.");

        var variableHints = ImmutableDictionary.CreateBuilder<string, string>(StringComparer.OrdinalIgnoreCase);
        if (dto.Variables is { Count: > 0 })
        {
            foreach (var (rawKey, hint) in dto.Variables)
            {
                if (!TemplateVariableName.IsValid(rawKey))
                    throw new InvalidDataException($"Invalid path variable name '{rawKey}'.");

                variableHints[rawKey] = hint?.Trim() ?? string.Empty;
            }
        }

        var mounts = ImmutableArray.CreateBuilder<MountDefinition>();
        foreach (var item in dto.Mounts ?? [])
        {
            if (!item.TryToDefinition(out var def, out var err))
                throw new InvalidDataException(err);

            mounts.Add(def);
        }

        var defaultName = !string.IsNullOrWhiteSpace(fallbackName) ? fallbackName.Trim() : "Workspace";
        var name = string.IsNullOrWhiteSpace(dto.Name) ? defaultName : dto.Name.Trim();
        var excludes = dto.Excludes is { Count: > 0 }
            ? [.. dto.Excludes.Where(static e => !string.IsNullOrWhiteSpace(e)).Select(static e => e.Trim()).Distinct(StringComparer.OrdinalIgnoreCase)]
            : WorkspaceManifest.DefaultExcludes;

        return new WorkspaceManifest(version, name, variableHints.ToImmutable(), mounts.ToImmutable(), excludes);
    }

    public static string Serialize(WorkspaceManifest manifest)
    {
        var variables = manifest.VariableHints.Count > 0
            ? manifest.VariableHints.OrderBy(static kv => kv.Key, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(static kv => kv.Key, static kv => kv.Value)
            : null;

        var dto = new ManifestDto(
            manifest.SchemaVersion,
            manifest.Name,
            variables,
            manifest.Mounts.Select(WorkspaceMountJsonDto.FromDefinition).ToList(),
            manifest.Excludes.IsDefaultOrEmpty ? null : [.. manifest.Excludes]);

        return JsonSerializer.Serialize(dto, ManifestJsonContext.Default.ManifestDto);
    }
}
