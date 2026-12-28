using Avalonia.Threading;
using R3;

namespace Noqaro.Workbench.Shell.Threading;

public interface IUiDispatcher
{
    bool CheckAccess();
    void VerifyAccess();
    void Post(Action action);
    Task InvokeAsync(Action action);
    Task InvokeAsync(Func<Task> action);
    Task<T> InvokeAsync<T>(Func<T> func);
    Task<T> InvokeAsync<T>(Func<Task<T>> action);

    Action<T> OnUi<T>(Action<T> handler) =>
        value => Post(() => handler(value));

    /// <summary>
    /// Subscribes to a reactive state property and coalesces rapid updates so the UI callback
    /// runs at most once per turn with the latest <see cref="ReadOnlyReactiveProperty{T}.CurrentValue"/>,
    /// never replaying stale intermediate snapshots.
    /// </summary>
    IDisposable SubscribeState<T>(ReadOnlyReactiveProperty<T> source, Action<T> apply)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(apply);

        int scheduled = 0;
        int disposed = 0;

        void ScheduleFlush()
        {
            if (Volatile.Read(ref disposed) != 0)
                return;

            if (Interlocked.Exchange(ref scheduled, 1) != 0)
                return;

            Post(() =>
            {
                Volatile.Write(ref scheduled, 0);
                if (Volatile.Read(ref disposed) == 0)
                    apply(source.CurrentValue);
            });
        }

        var subscription = source.Subscribe(_ => ScheduleFlush());
        return Disposable.Create(() =>
        {
            if (Interlocked.Exchange(ref disposed, 1) == 0)
                subscription.Dispose();
        });
    }
}

public sealed class AvaloniaUiDispatcher : IUiDispatcher, IDisposable
{
    private readonly Lock _gate = new();
    private readonly Queue<Action> _pending = new();
    private bool _draining;
    private bool _drainScheduled;
    private bool _disposed;

    public bool CheckAccess() => Dispatcher.UIThread.CheckAccess();

    public void VerifyAccess() => Dispatcher.UIThread.VerifyAccess();

    /// <summary>
    /// Runs inline on the UI thread only when idle and nothing is queued ahead of it; otherwise queues in strict FIFO order.
    /// Each scheduled drain processes a bounded snapshot batch so re-entrant posts yield cleanly back to the Avalonia dispatcher.
    /// </summary>
    public void Post(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);

        bool runInline = false;
        bool scheduleDrain = false;
        lock (_gate)
        {
            if (_disposed)
                return;

            if (!_draining && _pending.Count == 0 && Dispatcher.UIThread.CheckAccess())
            {
                runInline = true;
            }
            else
            {
                _pending.Enqueue(action);
                if (!_drainScheduled)
                {
                    _drainScheduled = true;
                    scheduleDrain = true;
                }
            }
        }

        if (runInline)
        {
            action();
            return;
        }

        if (scheduleDrain)
            Dispatcher.UIThread.Post(Drain);
    }

    private void Drain()
    {
        int budget;
        lock (_gate)
        {
            _drainScheduled = false;
            if (_disposed || _pending.Count == 0)
            {
                _pending.Clear();
                return;
            }

            budget = _pending.Count;
            _draining = true;
        }

        try
        {
            for (int i = 0; i < budget; i++)
            {
                Action? next;
                lock (_gate)
                {
                    if (_disposed || !_pending.TryDequeue(out next))
                    {
                        if (_disposed)
                            _pending.Clear();
                        break;
                    }
                }

                next();
            }
        }
        finally
        {
            bool reschedule = false;
            lock (_gate)
            {
                _draining = false;
                if (_disposed)
                {
                    _pending.Clear();
                }
                else if (_pending.Count > 0 && !_drainScheduled)
                {
                    _drainScheduled = true;
                    reschedule = true;
                }
            }

            if (reschedule)
                Dispatcher.UIThread.Post(Drain);
        }
    }

    public Task InvokeAsync(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        if (Dispatcher.UIThread.CheckAccess())
        {
            action();
            return Task.CompletedTask;
        }

        return Dispatcher.UIThread.InvokeAsync(action).GetTask();
    }

    public Task InvokeAsync(Func<Task> action)
    {
        ArgumentNullException.ThrowIfNull(action);
        return Dispatcher.UIThread.CheckAccess()
            ? action()
            : Dispatcher.UIThread.InvokeAsync(action);
    }

    public Task<T> InvokeAsync<T>(Func<T> func)
    {
        ArgumentNullException.ThrowIfNull(func);
        return Dispatcher.UIThread.CheckAccess()
            ? Task.FromResult(func())
            : Dispatcher.UIThread.InvokeAsync(func).GetTask();
    }

    public Task<T> InvokeAsync<T>(Func<Task<T>> action)
    {
        ArgumentNullException.ThrowIfNull(action);
        return Dispatcher.UIThread.CheckAccess()
            ? action()
            : Dispatcher.UIThread.InvokeAsync(action);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            _pending.Clear();
        }
    }
}

public sealed class ImmediateUiDispatcher : IUiDispatcher
{
    public static ImmediateUiDispatcher Instance { get; } = new();

    public bool CheckAccess() => true;

    public void VerifyAccess()
    {
    }

    public void Post(Action action) => action();

    public Task InvokeAsync(Action action)
    {
        action();
        return Task.CompletedTask;
    }

    public Task InvokeAsync(Func<Task> action) => action();

    public Task<T> InvokeAsync<T>(Func<T> func) => Task.FromResult(func());

    public Task<T> InvokeAsync<T>(Func<Task<T>> action) => action();
}
