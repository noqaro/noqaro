namespace Noqaro.Kernel;

public sealed class AsyncLock : IDisposable
{
    private readonly SemaphoreSlim _semaphore = new(1, 1);
    private readonly CancellationTokenSource _disposeCts = new();
    private readonly CancellationToken _disposeToken;
    private int _disposed;

    public AsyncLock()
    {
        _disposeToken = _disposeCts.Token;
    }

    public ValueTask<Scope> AcquireAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        cancellationToken.ThrowIfCancellationRequested();

        if (!cancellationToken.CanBeCanceled && _semaphore.Wait(0))
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                _semaphore.Release();
                throw new ObjectDisposedException(nameof(AsyncLock));
            }

            return new ValueTask<Scope>(new Scope(_semaphore));
        }

        return AcquireSlowAsync(cancellationToken);
    }

    private async ValueTask<Scope> AcquireSlowAsync(CancellationToken cancellationToken)
    {
        using var linked = cancellationToken.CanBeCanceled
            ? CancellationTokenSource.CreateLinkedTokenSource(_disposeToken, cancellationToken)
            : null;
        var effectiveToken = linked?.Token ?? _disposeToken;

        await _semaphore.WaitAsync(effectiveToken).ConfigureAwait(false);
        if (Volatile.Read(ref _disposed) != 0)
        {
            _semaphore.Release();
            throw new ObjectDisposedException(nameof(AsyncLock));
        }

        return new Scope(_semaphore);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        _disposeCts.Cancel();
        _disposeCts.Dispose();
    }

    public struct Scope : IDisposable
    {
        private SemaphoreSlim? _semaphore;

        internal Scope(SemaphoreSlim semaphore) => _semaphore = semaphore;

        public void Dispose() => Interlocked.Exchange(ref _semaphore, null)?.Release();
    }
}
