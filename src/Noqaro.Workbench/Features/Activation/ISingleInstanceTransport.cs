namespace Noqaro.Workbench.Platform.Activation;

internal interface ISingleInstanceTransport : IDisposable
{
    Task AcceptOnceAsync(Func<Stream, CancellationToken, Task> handleConnectionAsync, CancellationToken cancellationToken);
}

internal sealed record TransportAcquired(ISingleInstanceTransport Transport);

internal sealed record TransportForwarded
{
    private TransportForwarded() { }
    public static TransportForwarded Instance { get; } = new();
}

internal sealed record TransportContended
{
    private TransportContended() { }
    public static TransportContended Instance { get; } = new();
}

internal union TransportAcquireResult(
    TransportAcquired,
    TransportForwarded,
    TransportContended);
