using R3;

namespace Noqaro.Workbench.Runtime;

/// <summary>
/// Publishes queued notifications in FIFO order outside <paramref name="gate"/> while preventing re-entrant draining.
/// </summary>
public sealed class FifoPublisher<T>(Lock gate, Action<T> publish) : IDisposable
{
    private readonly Queue<T> _pending = new();
    private bool _draining;
    private int _disposed;

    /// <summary>
    /// Must be called while holding <c>gate</c>. Returns <see langword="true"/> when the caller must call <see cref="Drain"/> after releasing the lock.
    /// </summary>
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

/// <summary>
/// Thread-safe reactive state container that computes transitions under <see cref="Lock"/>
/// and publishes notifications in FIFO order outside the lock.
/// </summary>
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

    public ReadOnlyReactiveProperty<TState> Property => _property;

    public Observable<TState> Changes => _property;

    public TState Update(Func<TState, TState> transform)
    {
        ArgumentNullException.ThrowIfNull(transform);
        TState next;
        bool shouldDrain = false;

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
        bool shouldDrain = false;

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
