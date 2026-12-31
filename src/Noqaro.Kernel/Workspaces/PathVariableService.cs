using System.Collections.Immutable;
using Noqaro.Extensibility;
using Noqaro.Kernel.FileSystem;
using Noqaro.Kernel.Settings;
using R3;
using Zio;

namespace Noqaro.Kernel.Workspaces;

public sealed class WorkspaceAccessPolicy : IDisposable
{
    private readonly SynchronizedReactiveProperty<HostWorkspaceState> _state =
        new(NoHostWorkspace.Instance);

    public Observable<Unit> Changed => _state.Skip(1).Select(static _ => Unit.Default);
    public ReadOnlyReactiveProperty<HostWorkspaceState> State => _state;
    public HostWorkspaceState HostState => _state.CurrentValue;

    public ImmutableArray<WorkspaceMount> PublicMounts =>
        [.. _state.CurrentValue.Mounts.Select(static m => m.ToPublicMount())];

    internal ImmutableDictionary<string, string> ActiveLocalVariables => _state.CurrentValue.LocalVariables;

    internal void Update(HostWorkspaceState state) => _state.Value = state;

    public bool IsReadOnly(ResourceUri resource) =>
        HostState.TryFindMountForSource(resource, out var mount) && mount.IsReadOnly;

    public UPath? GetRelativePath(ResourceUri resource) =>
        HostState.TryResolveWorkspacePath(resource, out var workspacePath)
            ? workspacePath.ToRelativePath()
            : (UPath?)null;

    public void Dispose() => _state.Dispose();
}

public sealed class PathVariableService : IDisposable
{
    private readonly ISettings _settings;
    private readonly FileSystemRegistry _fileSystems;
    private readonly WorkspaceAccessPolicy _accessPolicy;
    private readonly SynchronizedReactiveProperty<ImmutableDictionary<string, string>> _globalEntries;
    private readonly IDisposable _settingsSub;
    private int _disposed;

    public PathVariableService(
        ISettings settings,
        FileSystemRegistry fileSystems,
        WorkspaceAccessPolicy accessPolicy)
    {
        _settings = settings;
        _fileSystems = fileSystems;
        _accessPolicy = accessPolicy;

        _globalEntries = new SynchronizedReactiveProperty<ImmutableDictionary<string, string>>(
            NormalizeDictionary(settings.Get(KernelSettings.PathVariables)));

        _settingsSub = settings.Observe(KernelSettings.PathVariables).Subscribe(raw =>
        {
            _globalEntries.Value = NormalizeDictionary(raw);
        });
    }

    public ReadOnlyReactiveProperty<ImmutableDictionary<string, string>> GlobalEntries => _globalEntries;

    public PathVariableExpandResult Expand(
        ResourceLocation location,
        ImmutableDictionary<string, string>? localVariables = null)
    {
        var locals = WorkspaceManifest.NormalizeCaseInsensitive(localVariables ?? _accessPolicy.ActiveLocalVariables);
        var globals = _globalEntries.CurrentValue;

        var evalResult = location.Template.Evaluate(name =>
        {
            if (locals.TryGetValue(name, out var localVal))
                return localVal;
            if (globals.TryGetValue(name, out var globalVal))
                return globalVal;
            return null;
        });

        return evalResult switch
        {
            TemplateMissingVariables missing => new PathVariableMissing(missing.Names),
            TemplateEvaluated evaluated => EvaluateResolved(evaluated.Value),
        };

        static PathVariableExpandResult EvaluateResolved(string raw)
        {
            var trimmed = raw.Trim();
            if (ResourceLocation.ContainsParentTraversal(trimmed))
                return new PathVariableInvalidResult(trimmed, $"Resolved path '{trimmed}' contains disallowed relative traversal.");

            if (!ResourceUri.TryParse(trimmed, out var uri))
                return new PathVariableInvalidResult(trimmed, $"Resolved value '{trimmed}' is not a valid ResourceUri.");

            return new PathVariableResolved(uri);
        }
    }

    public bool TrySuggestVariableLocation(
        ResourceUri uri,
        ImmutableDictionary<string, string>? localVariables,
        out ResourceLocation suggested)
    {
        var locals = WorkspaceManifest.NormalizeCaseInsensitive(localVariables ?? _accessPolicy.ActiveLocalVariables);
        var globals = _globalEntries.CurrentValue;
        var comparison = _fileSystems.IsCaseSensitive(uri.Scheme)
            ? StringComparison.Ordinal
            : StringComparison.OrdinalIgnoreCase;

        string? bestName = null;
        var bestBaseLen = -1;
        var bestIsLocal = false;
        string? bestSubPath = null;

        ConsiderPool(locals, isLocal: true);
        ConsiderPool(globals, isLocal: false);

        if (bestName is not null && TryBuildCollapsedLocation(bestName, bestSubPath, out suggested))
            return true;

        suggested = default;
        return false;

        void ConsiderPool(ImmutableDictionary<string, string> pool, bool isLocal)
        {
            if (pool.Count == 0)
                return;

            foreach (var (name, rawValue) in pool)
            {
                if (!isLocal && locals.ContainsKey(name))
                    continue;

                if (!TryMatchVariablePrefix(uri, rawValue, comparison, out var rootLen, out var subPath))
                    continue;

                if (rootLen > bestBaseLen || (rootLen == bestBaseLen && isLocal && !bestIsLocal))
                {
                    bestName = name;
                    bestBaseLen = rootLen;
                    bestIsLocal = isLocal;
                    bestSubPath = subPath;
                }
            }
        }
    }

    public bool TryCollapseWithVariable(
        ResourceUri uri,
        string variableName,
        string variableRawValue,
        out ResourceLocation collapsed)
    {
        if (TemplateVariableName.IsValid(variableName))
        {
            var comparison = _fileSystems.IsCaseSensitive(uri.Scheme)
                ? StringComparison.Ordinal
                : StringComparison.OrdinalIgnoreCase;

            if (TryMatchVariablePrefix(uri, variableRawValue, comparison, out _, out var subPath) &&
                TryBuildCollapsedLocation(variableName, subPath, out collapsed))
            {
                return true;
            }
        }

        collapsed = default;
        return false;
    }

    private static bool TryMatchVariablePrefix(
        ResourceUri uri,
        string variableRawValue,
        StringComparison comparison,
        out int rootLength,
        out string? subPath)
    {
        rootLength = 0;
        subPath = null;

        if (!ResourceUri.TryParse(variableRawValue, out var root) || root.Scheme != uri.Scheme)
            return false;

        var rootFull = NormalizeComparablePath(root.Path);
        var targetFull = NormalizeComparablePath(uri.Path);

        if (string.Equals(targetFull, rootFull, comparison))
        {
            rootLength = rootFull.Length;
            return true;
        }

        var prefix = rootFull == "/" ? "/" : rootFull + "/";
        if (!targetFull.StartsWith(prefix, comparison))
            return false;

        rootLength = rootFull.Length;
        subPath = targetFull[prefix.Length..];
        return true;
    }

    private static bool TryBuildCollapsedLocation(
        string variableName,
        string? subPath,
        out ResourceLocation location)
    {
        var expr = string.IsNullOrEmpty(subPath)
            ? $"${{{variableName}}}"
            : $"${{{variableName}}}/{subPath}";
        return ResourceLocation.TryParse(expr, out location);
    }

    public bool IsVariableInUse(string name) =>
        GetActiveMountPathsUsingVariable(name).Length > 0;

    public bool IsGlobalVariableInUse(string name)
    {
        if (_accessPolicy.HostState.IsEmpty || _accessPolicy.ActiveLocalVariables.ContainsKey(name))
            return false;

        return IsVariableInUse(name);
    }

    public ImmutableArray<UPath> GetActiveMountPathsUsingVariable(string name)
    {
        var state = _accessPolicy.HostState;
        if (state.IsEmpty || state.Mounts.IsDefaultOrEmpty)
            return [];

        var builder = ImmutableArray.CreateBuilder<UPath>();
        foreach (var mount in state.Mounts)
        {
            if (mount.Resolution.Value is HostMountUnresolvedVariables)
                continue;

            foreach (var referenced in mount.Source.Variables)
            {
                if (string.Equals(referenced, name, StringComparison.OrdinalIgnoreCase))
                {
                    builder.Add(mount.MountPath);
                    break;
                }
            }
        }

        return builder.ToImmutable();
    }

    public async Task<PathVariableMutationResult> SetGlobalAsync(
        string name,
        string value,
        CancellationToken cancellationToken = default)
    {
        if (!TemplateVariableName.IsValid(name))
            return new PathVariableInvalid($"Invalid variable name '{name}'.");

        var trimmed = value?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(trimmed))
            return new PathVariableInvalid("Variable value cannot be empty.");

        if (IsGlobalVariableInUse(name))
            return new PathVariableInUse(name, GetActiveMountPathsUsingVariable(name));

        var current = NormalizeDictionary(_settings.Get(KernelSettings.PathVariables));
        var updated = current.Remove(name).SetItem(name, trimmed);
        await _settings.SetAsync(KernelSettings.PathVariables, updated, cancellationToken).ConfigureAwait(false);
        return new PathVariableUpdated();
    }

    public async Task<PathVariableMutationResult> RemoveGlobalAsync(
        string name,
        CancellationToken cancellationToken = default)
    {
        if (!TemplateVariableName.IsValid(name))
            return new PathVariableInvalid($"Invalid variable name '{name}'.");

        if (IsGlobalVariableInUse(name))
            return new PathVariableInUse(name, GetActiveMountPathsUsingVariable(name));

        var current = NormalizeDictionary(_settings.Get(KernelSettings.PathVariables));
        if (!current.ContainsKey(name))
            return new PathVariableUpdated();

        await _settings.SetAsync(KernelSettings.PathVariables, current.Remove(name), cancellationToken).ConfigureAwait(false);
        return new PathVariableUpdated();
    }

    internal static ImmutableDictionary<string, string> NormalizeDictionary(
        ImmutableDictionary<string, string>? raw)
    {
        var builder = ImmutableDictionary.CreateBuilder<string, string>(StringComparer.OrdinalIgnoreCase);
        if (raw is not null)
        {
            foreach (var (k, v) in raw)
            {
                var trimmed = v?.Trim();
                if (TemplateVariableName.IsValid(k) && !string.IsNullOrEmpty(trimmed))
                    builder[k] = trimmed;
            }
        }
        return builder.ToImmutable();
    }

    private static string NormalizeComparablePath(UPath path)
    {
        var trimmed = path.FullName.TrimEnd('/');
        return trimmed.Length == 0 ? "/" : trimmed;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        _settingsSub.Dispose();
        _globalEntries.Dispose();
    }
}
