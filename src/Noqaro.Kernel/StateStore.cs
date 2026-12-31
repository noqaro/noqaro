using System.Runtime.CompilerServices;
using System.Threading.Channels;
using R3;

namespace Noqaro.Kernel;

public sealed class FifoPublisher<T>(Lock gate, Action<T> publish) : IDisposable
{
    private readonly Queue<T> _pending = new();
    private bool _draining;
    private int _disposed;

    public bool EnqueueUnderLock(T item)
    {
        if (Volatile.Read(ref _disposed) != 0)
            return false;

        _pending.Enqueue(item);
        return !_draining;
    }

    public void Publish(T item)
    {
        bool shouldDrain;
        lock (gate)
            shouldDrain = EnqueueUnderLock(item);

        if (shouldDrain)
            Drain();
    }

    public void Drain()
    {
        lock (gate)
        {
            if (_draining || _pending.Count == 0 || Volatile.Read(ref _disposed) != 0)
                return;

            _draining = true;
        }

        try
        {
            while (true)
            {
                T next;
                lock (gate)
                {
                    if (_pending.Count == 0 || Volatile.Read(ref _disposed) != 0)
                    {
                        _pending.Clear();
                        _draining = false;
                        return;
                    }

                    next = _pending.Dequeue();
                }

                publish(next);
            }
        }
        catch
        {
            lock (gate)
                _draining = false;
            throw;
        }
    }

    public void ClearUnderLock() => _pending.Clear();

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        lock (gate)
            _pending.Clear();
    }
}

public sealed class StateStore<TState> : IDisposable
    where TState : notnull
{
    private readonly Lock _gate = new();
    private readonly SynchronizedReactiveProperty<TState> _property;
    private readonly FifoPublisher<TState> _publisher;
    private TState _current;
    private int _disposed;

    public StateStore(TState initialState)
    {
        ArgumentNullException.ThrowIfNull(initialState);
        _current = initialState;
        _property = new SynchronizedReactiveProperty<TState>(initialState);
        _publisher = new FifoPublisher<TState>(_gate, next => _property.Value = next);
    }

    public TState Current
    {
        get
        {
            lock (_gate)
                return _current;
        }
    }

    public ReadOnlyReactiveProperty<TState> State => _property;

    public Observable<TState> Changes => _property;

    public TState Update(Func<TState, TState> transform)
    {
        ArgumentNullException.ThrowIfNull(transform);
        TState next;
        var shouldDrain = false;

        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            var current = _current;
            next = transform(current);
            if (!EqualityComparer<TState>.Default.Equals(next, current))
            {
                _current = next;
                shouldDrain = _publisher.EnqueueUnderLock(next);
            }
        }

        if (shouldDrain)
            _publisher.Drain();

        return next;
    }

    public TResult Update<TResult>(Func<TState, (TState NextState, TResult Result)> transform)
    {
        ArgumentNullException.ThrowIfNull(transform);
        TResult result;
        var shouldDrain = false;

        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            var current = _current;
            (var next, result) = transform(current);
            if (!EqualityComparer<TState>.Default.Equals(next, current))
            {
                _current = next;
                shouldDrain = _publisher.EnqueueUnderLock(next);
            }
        }

        if (shouldDrain)
            _publisher.Drain();

        return result;
    }

    public IDisposable Subscribe(Action<TState> onNext, bool emitCurrent = true)
    {
        ArgumentNullException.ThrowIfNull(onNext);
        return (emitCurrent ? _property.AsObservable() : _property.Skip(1)).Subscribe(onNext);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        _publisher.Dispose();
        _property.Dispose();
    }
}

public sealed class AsyncDebouncer : IDisposable
{
    private readonly SignalStream<Unit> _triggers = new();
    private readonly IDisposable _subscription;
    private int _disposed;

    public AsyncDebouncer(
        TimeSpan delay,
        Action action,
        Action<Exception>? onError = null,
        TimeProvider? timeProvider = null)
    {
        _subscription = _triggers
            .AsObservable()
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
            .AsObservable()
            .Debounce(delay, timeProvider ?? ObservableSystem.DefaultTimeProvider)
            .SubscribeSwitchAsync(ct => new ValueTask(asyncAction(ct)), onError);
    }

    public void Trigger() => _triggers.Emit(Unit.Default);

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        _triggers.Dispose();
        _subscription.Dispose();
    }
}

public static class ReactiveExtensions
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
}
