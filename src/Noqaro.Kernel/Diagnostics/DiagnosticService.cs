using System.Collections.Immutable;
using Noqaro.Extensibility;
using Noqaro.Kernel.FileSystem;
using R3;

namespace Noqaro.Kernel.Diagnostics;

public sealed class DiagnosticService : IDiagnostics, IDisposable
{
    public const int DefaultMaxDiagnosticsPerResource = 500;
    public const int DefaultMaxDiagnosticsPerSource = 5_000;

    private readonly Lock _gate = new();
    private readonly IEqualityComparer<ResourceUri> _resourceComparer;
    private readonly int _maxPerResource;
    private readonly int _maxPerSource;
    private readonly Dictionary<DiagnosticSourceId, Dictionary<ResourceUri, ImmutableArray<DiagnosticEntry>>> _bySource = [];
    private readonly SynchronizedReactiveProperty<ImmutableArray<DiagnosticEntry>> _all = new([]);
    private readonly Subject<ResourceUri> _resourceChanged = new();
    private bool _disposed;

    public DiagnosticService(
        FileSystemRegistry? fileSystems = null,
        int maxDiagnosticsPerResource = DefaultMaxDiagnosticsPerResource,
        int maxDiagnosticsPerSource = DefaultMaxDiagnosticsPerSource)
    {
        _resourceComparer = fileSystems?.ResourceComparer ?? EqualityComparer<ResourceUri>.Default;
        _maxPerResource = Math.Max(1, maxDiagnosticsPerResource);
        _maxPerSource = Math.Max(_maxPerResource, maxDiagnosticsPerSource);
    }

    public ReadOnlyReactiveProperty<ImmutableArray<DiagnosticEntry>> All => _all;
    public Observable<ResourceUri> ResourceChanged => _resourceChanged;

    public ImmutableArray<DiagnosticEntry> GetForResource(ResourceUri resource)
    {
        if (!resource.IsInitialized)
            return [];

        lock (_gate)
        {
            var builder = ImmutableArray.CreateBuilder<DiagnosticEntry>();
            foreach (var resourceMap in _bySource.Values)
            {
                if (resourceMap.TryGetValue(resource, out var entries))
                    builder.AddRange(entries);
            }
            return builder.ToImmutable();
        }
    }

    public void Publish(
        DiagnosticSourceId sourceId,
        ResourceUri resource,
        ImmutableArray<Diagnostic> diagnostics)
    {
        if (!sourceId.IsInitialized || !resource.IsInitialized)
            return;

        ImmutableArray<DiagnosticEntry> snapshot;
        bool changed = false;

        lock (_gate)
        {
            if (_disposed)
                return;

            if (diagnostics.IsDefaultOrEmpty)
            {
                if (_bySource.TryGetValue(sourceId, out var resourceMap) && resourceMap.Remove(resource))
                {
                    if (resourceMap.Count == 0)
                        _bySource.Remove(sourceId);
                    changed = true;
                }
            }
            else
            {
                if (!_bySource.TryGetValue(sourceId, out var resourceMap))
                {
                    resourceMap = new Dictionary<ResourceUri, ImmutableArray<DiagnosticEntry>>(_resourceComparer);
                    _bySource[sourceId] = resourceMap;
                }

                var existingTotalExcludingResource = 0;
                foreach (var (uri, list) in resourceMap)
                {
                    if (!_resourceComparer.Equals(uri, resource))
                        existingTotalExcludingResource += list.Length;
                }

                var remainingBudget = Math.Max(0, _maxPerSource - existingTotalExcludingResource);
                var takeCount = Math.Min(diagnostics.Length, Math.Min(_maxPerResource, remainingBudget));

                if (takeCount == 0)
                {
                    if (resourceMap.Remove(resource))
                    {
                        if (resourceMap.Count == 0)
                            _bySource.Remove(sourceId);
                        changed = true;
                    }
                }
                else
                {
                    var wrapped = ImmutableArray.CreateBuilder<DiagnosticEntry>(takeCount);
                    for (var i = 0; i < takeCount; i++)
                        wrapped.Add(new DiagnosticEntry(sourceId, diagnostics[i]));

                    resourceMap[resource] = wrapped.MoveToImmutable();
                    changed = true;
                }
            }

            if (!changed)
                return;

            snapshot = FlattenLocked();
        }

        _all.Value = snapshot;
        _resourceChanged.OnNext(resource);
    }

    public void ClearResource(ResourceUri resource)
    {
        if (!resource.IsInitialized)
            return;

        ImmutableArray<DiagnosticEntry> snapshot;
        bool changed = false;

        lock (_gate)
        {
            if (_disposed)
                return;

            foreach (var (sourceId, resourceMap) in _bySource.ToArray())
            {
                if (resourceMap.Remove(resource))
                {
                    changed = true;
                    if (resourceMap.Count == 0)
                        _bySource.Remove(sourceId);
                }
            }

            if (!changed)
                return;

            snapshot = FlattenLocked();
        }

        _all.Value = snapshot;
        _resourceChanged.OnNext(resource);
    }

    public void ClearSource(DiagnosticSourceId sourceId)
    {
        if (!sourceId.IsInitialized)
            return;

        ResourceUri[] affected;
        ImmutableArray<DiagnosticEntry> snapshot;

        lock (_gate)
        {
            if (_disposed || !_bySource.Remove(sourceId, out var removedMap))
                return;

            affected = [.. removedMap.Keys];
            snapshot = FlattenLocked();
        }

        _all.Value = snapshot;
        foreach (var res in affected)
            _resourceChanged.OnNext(res);
    }

    public void ClearOwner(ExtensionId owner)
    {
        if (!owner.IsInitialized)
            return;

        List<ResourceUri>? affected = null;
        ImmutableArray<DiagnosticEntry> snapshot = [];

        lock (_gate)
        {
            if (_disposed)
                return;

            foreach (var (sourceId, map) in _bySource.ToArray())
            {
                if (sourceId.Owner == owner)
                {
                    (affected ??= []).AddRange(map.Keys);
                    _bySource.Remove(sourceId);
                }
            }

            if (affected is null)
                return;

            snapshot = FlattenLocked();
        }

        _all.Value = snapshot;
        foreach (var res in affected.Distinct(_resourceComparer))
            _resourceChanged.OnNext(res);
    }

    private ImmutableArray<DiagnosticEntry> FlattenLocked()
    {
        var builder = ImmutableArray.CreateBuilder<DiagnosticEntry>();
        foreach (var resourceMap in _bySource.Values)
        {
            foreach (var entries in resourceMap.Values)
                builder.AddRange(entries);
        }

        builder.Sort(static (a, b) =>
        {
            int sev = b.Diagnostic.Severity.CompareTo(a.Diagnostic.Severity);
            return sev != 0
                ? sev
                : string.Compare(a.Resource.ToString(), b.Resource.ToString(), StringComparison.OrdinalIgnoreCase);
        });

        return builder.ToImmutable();
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;
            _bySource.Clear();
        }

        _resourceChanged.OnCompleted();
        _resourceChanged.Dispose();
        _all.Dispose();
    }
}
