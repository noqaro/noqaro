using System.Runtime.CompilerServices;
using System.Threading.Channels;
using R3;

namespace Noqaro.Workbench.Runtime;

public static class ReactivePrimitives
{
    extension(Observable<Unit> source)
    {
        public IDisposable SubscribeSwitchAsync(
            Func<CancellationToken, ValueTask> operation,
            Action<Exception>? onError = null) =>
            source.SubscribeAwait(
                async (_, ct) =>
                {
                    try
                    {
                        await operation(ct).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                    }
                    catch (Exception ex)
                    {
                        if (onError is not null)
                            onError(ex);
                        else
                            ObservableSystem.GetUnhandledExceptionHandler().Invoke(ex);
                    }
                },
                AwaitOperation.Switch);
    }

    extension<T>(Observable<T> source)
    {
        public async IAsyncEnumerable<T> ToChannelAsyncEnumerable(
            bool unbounded = false,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            var channel = unbounded
                ? Channel.CreateUnbounded<T>(new UnboundedChannelOptions { SingleReader = true })
                : Channel.CreateBounded<T>(new BoundedChannelOptions(64)
                {
                    SingleReader = true,
                    FullMode = BoundedChannelFullMode.DropOldest
                });

            using var sub = source.Subscribe(
                item => channel.Writer.TryWrite(item),
                result => channel.Writer.TryComplete(result.Exception));

            await foreach (var item in channel.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
                yield return item;
        }
    }

    extension(Task task)
    {
        /// <summary>Observes background tasks and forwards unobserved exceptions to <paramref name="onError"/> or the global handler.</summary>
        public void ObserveBackground(Action<Exception>? onError = null)
        {
            if (task.IsCompletedSuccessfully)
                return;

            _ = AwaitAndReportAsync(task, onError);

            static async Task AwaitAndReportAsync(Task pending, Action<Exception>? handler)
            {
                try
                {
                    await pending.ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                }
                catch (Exception ex)
                {
                    if (handler is not null)
                        handler(ex);
                    else
                        ObservableSystem.GetUnhandledExceptionHandler().Invoke(ex);
                }
            }
        }
    }

    extension(ValueTask task)
    {
        public void ObserveBackground(Action<Exception>? onError = null)
        {
            if (task.IsCompletedSuccessfully)
                return;

            task.AsTask().ObserveBackground(onError);
        }
    }

    extension<T>(ValueTask<T> task)
    {
        public void ObserveBackground(Action<Exception>? onError = null)
        {
            if (task.IsCompletedSuccessfully)
                return;

            task.AsTask().ObserveBackground(onError);
        }
    }
}

public sealed class AsyncDebouncer : IDisposable
{
    private readonly Subject<Unit> _triggers = new();
    private readonly IDisposable _subscription;
    private int _disposed;

    public AsyncDebouncer(
        TimeSpan delay,
        Action action,
        Action<Exception>? onError = null,
        TimeProvider? timeProvider = null)
    {
        _subscription = _triggers
            .Debounce(delay, timeProvider ?? ObservableSystem.DefaultTimeProvider)
            .Subscribe(_ =>
            {
                try
                {
                    action();
                }
                catch (Exception ex)
                {
                    if (onError is not null)
                        onError(ex);
                    else
                        ObservableSystem.GetUnhandledExceptionHandler().Invoke(ex);
                }
            });
    }

    public AsyncDebouncer(
        TimeSpan delay,
        Func<CancellationToken, Task> asyncAction,
        Action<Exception>? onError = null,
        TimeProvider? timeProvider = null)
    {
        _subscription = _triggers
            .Debounce(delay, timeProvider ?? ObservableSystem.DefaultTimeProvider)
            .SubscribeSwitchAsync(ct => new ValueTask(asyncAction(ct)), onError);
    }

    public void Trigger()
    {
        if (Volatile.Read(ref _disposed) == 0)
            _triggers.OnNext(Unit.Default);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        _triggers.OnCompleted();
        _subscription.Dispose();
        _triggers.Dispose();
    }
}
