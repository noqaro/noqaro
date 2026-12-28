using System.Collections.Immutable;
using Noqaro.Extensibility;
using Noqaro.Workbench.FileSystem;
using R3;

namespace Noqaro.Workbench.Features.Diagnostics;

public sealed class WorkbenchDiagnosticsService : IDiagnostics, IDisposable
{
    private readonly Lock _gate = new();
    private readonly IEqualityComparer<ResourceUri> _resourceComparer;
    private readonly Dictionary<DiagnosticSourceId, Dictionary<ResourceUri, ImmutableArray<DiagnosticEntry>>> _bySource = [];
    private readonly ReactiveProperty<ImmutableArray<DiagnosticEntry>> _all = new([]);
    private readonly Subject<ResourceUri> _resourceChanged = new();
    private bool _disposed;

    public WorkbenchDiagnosticsService(FileSystemRegistry? fileSystems = null)
    {
        _resourceComparer = fileSystems?.ResourceComparer ?? EqualityComparer<ResourceUri>.Default;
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

                var wrapped = diagnostics
                    .Select(d => new DiagnosticEntry(sourceId, d))
                    .ToImmutableArray();
                resourceMap[resource] = wrapped;
                changed = true;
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

        _resourceChanged.Dispose();
        _all.Dispose();
    }
}
