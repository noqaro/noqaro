namespace Noqaro.Workbench.Platform.Activation;

internal interface ISingleInstanceTransport : IDisposable
{
    Task AcceptOnceAsync(Func<Stream, CancellationToken, Task> handleConnectionAsync, CancellationToken cancellationToken);
}
