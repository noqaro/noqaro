using Avalonia.Threading;

namespace Noqaro.Workbench.Shell;

public sealed class AvaloniaUiDispatcher : IUiDispatcher, IDisposable
{
    private readonly Lock _gate = new();
    private readonly Queue<Action> _pending = new();
    private bool _draining;
    private bool _drainScheduled;
    private bool _disposed;

    public bool CheckAccess() => Dispatcher.UIThread.CheckAccess();

    public void VerifyAccess() => Dispatcher.UIThread.VerifyAccess();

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

internal static class UiTaskExtensions
{
    public static void ObserveUi(this Task task, Action<Exception>? onError = null)
    {
        ArgumentNullException.ThrowIfNull(task);
        if (task.IsCompletedSuccessfully)
            return;

        _ = ObserveCoreAsync(task, onError);
    }

    private static async Task ObserveCoreAsync(Task task, Action<Exception>? onError)
    {
        try
        {
            await task.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            if (onError is not null)
                onError(ex);
            else
                R3.ObservableSystem.GetUnhandledExceptionHandler().Invoke(ex);
        }
    }
}
