using System.Collections.Immutable;
using Noqaro.Extensibility;
using NuGet.Versioning;

namespace Noqaro.Workbench.Extensibility;

public sealed record ExtensionBootPlan(
    ImmutableArray<CatalogExtensionEntry> ActivationOrder,
    ImmutableDictionary<ExtensionId, ExtensionBootEntry> ImmediateEntries);

public static class ExtensionActivationPlanner
{
    private sealed class ActivationTieBreaker : IComparer<CatalogExtensionEntry>
    {
        public static ActivationTieBreaker Instance { get; } = new();

        public int Compare(CatalogExtensionEntry? x, CatalogExtensionEntry? y)
        {
            if (ReferenceEquals(x, y))
                return 0;
            if (x is null)
                return -1;
            if (y is null)
                return 1;

            var bundledCmp = y.IsBundled.CompareTo(x.IsBundled);
            return bundledCmp != 0
                ? bundledCmp
                : string.CompareOrdinal(x.Id.Value, y.Id.Value);
        }
    }

    public static ExtensionBootPlan PlanBoot(
        IEnumerable<CatalogExtensionEntry> candidates,
        NuGetVersion hostSdkVersion,
        string? hostPortableRid = null,
        string? hostExactRid = null)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentNullException.ThrowIfNull(hostSdkVersion);

        var allById = new Dictionary<ExtensionId, CatalogExtensionEntry>();
        foreach (var entry in candidates)
            allById[entry.Id] = entry;

        var immediate = ImmutableDictionary.CreateBuilder<ExtensionId, ExtensionBootEntry>();
        var surviving = new Dictionary<ExtensionId, CatalogExtensionEntry>();

        // Step 1: Static filter (disabled, manifest schema/format, SDK version range, target RID).
        foreach (var entry in allById.Values)
        {
            if (!entry.IsEnabled)
            {
                immediate[entry.Id] = new ExtensionBootEntry(entry, RuntimeInactive.Instance);
                continue;
            }

            var compat = ExtensionCompatibilityEvaluator.Evaluate(
                entry.Manifest,
                hostSdkVersion,
                hostPortableRid,
                hostExactRid);

            switch (compat.Value)
            {
                case CompatibleExtension:
                    surviving[entry.Id] = entry;
                    break;

                case IncompatibleSdkVersion or IncompatiblePlatform:
                    immediate[entry.Id] = new ExtensionBootEntry(
                        entry,
                        new RuntimeIncompatible(ExtensionCompatibilityEvaluator.DescribeFailure(compat)));
                    break;

                case InvalidExtensionManifest invalid:
                    immediate[entry.Id] = new ExtensionBootEntry(
                        entry,
                        new RuntimeFaulted(invalid.Reason));
                    break;
            }
        }

        // Step 2: Iterative transitive pruning of missing, disabled, or statically failed required dependencies.
        bool prunedAny;
        do
        {
            prunedAny = false;
            var toPrune = new List<(CatalogExtensionEntry Entry, string Reason)>();

            foreach (var entry in surviving.Values)
            {
                List<string>? unmetReasons = null;
                foreach (var dep in entry.Manifest.Dependencies)
                {
                    if (surviving.ContainsKey(dep.Id))
                        continue;

                    unmetReasons ??= [];
                    if (!allById.TryGetValue(dep.Id, out var target))
                        unmetReasons.Add($"Required extension '{dep.Id}' is not installed.");
                    else if (!target.IsEnabled)
                        unmetReasons.Add($"Required extension '{dep.Id}' is disabled.");
                    else
                        unmetReasons.Add($"Required extension '{dep.Id}' is unavailable.");
                }

                if (unmetReasons is { Count: > 0 })
                    toPrune.Add((entry, string.Join(" ", unmetReasons)));
            }

            foreach (var (entry, reason) in toPrune)
            {
                surviving.Remove(entry.Id);
                immediate[entry.Id] = new ExtensionBootEntry(entry, new RuntimeBlocked(reason));
                prunedAny = true;
            }
        }
        while (prunedAny);

        // Step 3: Single-in-degree Kahn topological sort on the closed surviving subgraph + cycle pruning.
        var inDegree = new Dictionary<ExtensionId, int>(surviving.Count);
        var dependents = new Dictionary<ExtensionId, List<ExtensionId>>(surviving.Count);

        foreach (var id in surviving.Keys)
        {
            inDegree[id] = 0;
            dependents[id] = [];
        }

        foreach (var entry in surviving.Values)
        {
            var uniqueDeps = new HashSet<ExtensionId>();
            foreach (var dep in entry.Manifest.Dependencies)
            {
                if (uniqueDeps.Add(dep.Id))
                {
                    inDegree[entry.Id]++;
                    dependents[dep.Id].Add(entry.Id);
                }
            }
        }

        var ready = new SortedSet<CatalogExtensionEntry>(ActivationTieBreaker.Instance);
        foreach (var (id, deg) in inDegree)
        {
            if (deg == 0)
                ready.Add(surviving[id]);
        }

        var activationOrder = ImmutableArray.CreateBuilder<CatalogExtensionEntry>(surviving.Count);
        while (ready.Count > 0)
        {
            var next = ready.Min!;
            ready.Remove(next);
            activationOrder.Add(next);

            foreach (var dependentId in dependents[next.Id])
            {
                var remaining = --inDegree[dependentId];
                if (remaining == 0)
                    ready.Add(surviving[dependentId]);
            }
        }

        if (activationOrder.Count < surviving.Count)
        {
            var scheduled = activationOrder.Select(static e => e.Id).ToHashSet();
            foreach (var entry in surviving.Values.OrderBy(static e => e.Id.Value, StringComparer.Ordinal))
            {
                if (scheduled.Contains(entry.Id))
                    continue;

                var cycleDeps = entry.Manifest.Dependencies
                    .Select(static d => d.Id)
                    .Where(id => !scheduled.Contains(id))
                    .Select(static id => id.Value);
                immediate[entry.Id] = new ExtensionBootEntry(
                    entry,
                    new RuntimeBlocked($"Circular dependency detected involving '{entry.Id}' ({string.Join(", ", cycleDeps)})."));
            }
        }

        return new ExtensionBootPlan(activationOrder.ToImmutable(), immediate.ToImmutable());
    }

    public static ImmutableArray<ExtensionId> FindEnabledTransitiveDependents(
        ExtensionId targetId,
        IEnumerable<(ExtensionId Id, bool IsEnabled, ImmutableArray<ExtensionDependency> Dependencies)> extensions)
    {
        ArgumentNullException.ThrowIfNull(extensions);

        var reverseEdges = new Dictionary<ExtensionId, List<ExtensionId>>();
        foreach (var (id, isEnabled, deps) in extensions)
        {
            if (!isEnabled || id == targetId || deps.IsDefaultOrEmpty)
                continue;

            foreach (var dep in deps)
            {
                if (!reverseEdges.TryGetValue(dep.Id, out var list))
                {
                    list = [];
                    reverseEdges[dep.Id] = list;
                }

                list.Add(id);
            }
        }

        if (!reverseEdges.ContainsKey(targetId))
            return [];

        var visited = new HashSet<ExtensionId>();
        var queue = new Queue<ExtensionId>();
        queue.Enqueue(targetId);

        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            if (!reverseEdges.TryGetValue(current, out var directDependents))
                continue;

            foreach (var depId in directDependents)
            {
                if (depId != targetId && visited.Add(depId))
                    queue.Enqueue(depId);
            }
        }

        return [.. visited.OrderBy(static id => id.Value, StringComparer.Ordinal)];
    }

    public static ImmutableArray<ExtensionId> FindUnmetDependencies(
        ExtensionManifest manifest,
        Func<ExtensionId, bool> isInstalledAndEnabled)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(isInstalledAndEnabled);

        if (manifest.Dependencies.IsDefaultOrEmpty)
            return [];

        var missing = ImmutableArray.CreateBuilder<ExtensionId>();
        foreach (var dep in manifest.Dependencies)
        {
            if (!isInstalledAndEnabled(dep.Id))
                missing.Add(dep.Id);
        }

        return missing.ToImmutable();
    }
}
