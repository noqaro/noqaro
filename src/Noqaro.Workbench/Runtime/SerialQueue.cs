namespace Noqaro.Workbench.Runtime;

public sealed class SerialQueue : IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly CancellationTokenSource _disposeCts = new();
    private int _disposed;

    public async Task<TResult> EnqueueAsync<TResult>(
        Func<CancellationToken, Task<TResult>> operation,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        cancellationToken.ThrowIfCancellationRequested();

        using var linked = cancellationToken.CanBeCanceled
            ? CancellationTokenSource.CreateLinkedTokenSource(_disposeCts.Token, cancellationToken)
            : null;
        var effectiveToken = linked?.Token ?? _disposeCts.Token;

        await _gate.WaitAsync(effectiveToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            return await operation(effectiveToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public Task EnqueueAsync(
        Func<CancellationToken, Task> operation,
        CancellationToken cancellationToken = default) =>
        EnqueueAsync(
            async ct =>
            {
                await operation(ct).ConfigureAwait(false);
                return true;
            },
            cancellationToken);

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        _disposeCts.Cancel();
        _disposeCts.Dispose();
    }
}
