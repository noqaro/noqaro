using System.Collections.Concurrent;
using Noqaro.Extensibility;
using Noqaro.Extensibility.Modules;
using R3;

namespace Noqaro.Workbench.Shell.ToolWindows;

internal readonly record struct ToolWindowVisibilityRequest(ToolWindowId Id, bool Show);

internal sealed class ToolWindowContextRegistry : IToolWindowContextResolver, IDisposable
{
    private readonly ConcurrentDictionary<ToolWindowId, ToolWindowSlotContext> _toolWindows = new();
    private readonly ConcurrentDictionary<ContextualToolWindowId, ContextualToolWindowSlotContext> _contextualToolWindows = new();
    private readonly Subject<ToolWindowVisibilityRequest> _requests = new();
    private int _disposed;

    internal Observable<ToolWindowVisibilityRequest> Requests => _requests;

    public ToolWindowSlotContext GetOrCreateToolWindow(ToolWindowId id, ToolWindowLocation location) =>
        _toolWindows.GetOrAdd(id, key => new ToolWindowSlotContext(key, location, this));

    public ContextualToolWindowSlotContext GetOrCreateContextualToolWindow(ContextualToolWindowId id) =>
        _contextualToolWindows.GetOrAdd(id, static key => new ContextualToolWindowSlotContext(key));

    public IToolWindowContext ResolveToolWindow(ToolWindowId id, ToolWindowLocation location) =>
        GetOrCreateToolWindow(id, location);

    public IContextualToolWindowContext ResolveContextualToolWindow(ContextualToolWindowId id) =>
        GetOrCreateContextualToolWindow(id);

    internal void RequestShow(ToolWindowId id)
    {
        if (Volatile.Read(ref _disposed) == 0)
            _requests.OnNext(new ToolWindowVisibilityRequest(id, Show: true));
    }

    internal void RequestHide(ToolWindowId id)
    {
        if (Volatile.Read(ref _disposed) == 0)
            _requests.OnNext(new ToolWindowVisibilityRequest(id, Show: false));
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        _requests.OnCompleted();
        _requests.Dispose();

        foreach (var slot in _toolWindows.Values)
            slot.Dispose();
        _toolWindows.Clear();

        foreach (var slot in _contextualToolWindows.Values)
            slot.Dispose();
        _contextualToolWindows.Clear();
    }
}

internal abstract class ToolWindowSlotContextBase : IDisposable
{
    private readonly ReactiveProperty<bool> _isOpen = new(false);
    private readonly CancellationTokenSource _closedCts = new();
    private int _disposed;

    public ReadOnlyReactiveProperty<bool> IsOpen => _isOpen;
    public ToolWindowChrome Chrome { get; } = new();
    public CancellationToken Closed => _closedCts.Token;

    internal void SetOpen(bool isOpen)
    {
        if (Volatile.Read(ref _disposed) == 0)
            _isOpen.Value = isOpen;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        _closedCts.Cancel();
        _closedCts.Dispose();
        _isOpen.Dispose();
    }
}

internal sealed class ToolWindowSlotContext(
    ToolWindowId id,
    ToolWindowLocation location,
    ToolWindowContextRegistry owner) : ToolWindowSlotContextBase, IToolWindowContext
{
    public ToolWindowId Id { get; } = id;
    public ToolWindowLocation Location { get; } = location;

    public void Show() => owner.RequestShow(Id);
    public void Hide() => owner.RequestHide(Id);
}

internal sealed class ContextualToolWindowSlotContext(ContextualToolWindowId id)
    : ToolWindowSlotContextBase, IContextualToolWindowContext
{
    public ContextualToolWindowId Id { get; } = id;
}
