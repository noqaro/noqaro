using System.Threading.Channels;
using R3;

namespace Noqaro.Workbench.Runtime;

public sealed class ActorMailbox<TMessage> : IAsyncDisposable
{
    private static readonly TimeSpan ShutdownDrainTimeout = TimeSpan.FromSeconds(5);

    private readonly Channel<TMessage> _channel = Channel.CreateUnbounded<TMessage>(
        new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });
    private readonly Func<TMessage, Task> _handler;
    private readonly Action<Exception>? _onError;
    private readonly Action? _onCompleted;
    private readonly Task _pump;
    private int _disposed;

    public ActorMailbox(
        Func<TMessage, Task> handler,
        Action<Exception>? onError = null,
        Action? onCompleted = null)
    {
        ArgumentNullException.ThrowIfNull(handler);
        _handler = handler;
        _onError = onError;
        _onCompleted = onCompleted;
        _pump = Task.Run(PumpAsync);
    }

    public bool Post(TMessage message) =>
        Volatile.Read(ref _disposed) == 0 && _channel.Writer.TryWrite(message);

    /// <summary>Stops accepting new messages without blocking the caller; pending messages still drain cleanly.</summary>
    public void Complete()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        _channel.Writer.TryComplete();
    }

    private async Task PumpAsync()
    {
        var reader = _channel.Reader;
        try
        {
            while (await reader.WaitToReadAsync().ConfigureAwait(false))
            {
                while (reader.TryRead(out var msg))
                {
                    var current = msg;
                    msg = default!;
                    await DispatchMessageAsync(current).ConfigureAwait(false);
                    current = default!;
                }
            }
        }
        finally
        {
            _onCompleted?.Invoke();
        }
    }

    private async Task DispatchMessageAsync(TMessage msg)
    {
        try
        {
            await _handler(msg).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            if (_onError is not null)
                _onError(ex);
            else
                ObservableSystem.GetUnhandledExceptionHandler().Invoke(ex);
        }
    }

    public async ValueTask DisposeAsync()
    {
        Complete();
        try
        {
            await _pump.WaitAsync(ShutdownDrainTimeout).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
        }
    }
}
