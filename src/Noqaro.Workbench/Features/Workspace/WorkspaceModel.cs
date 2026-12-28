using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization;
using Generator.Equals;
using Noqaro.Extensibility;
using Noqaro.Workbench.Primitives;
using Zio;

namespace Noqaro.Workbench.Workspace;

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
