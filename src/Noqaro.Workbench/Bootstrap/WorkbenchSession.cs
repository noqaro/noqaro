namespace Noqaro.Workbench.Bootstrap;

internal sealed class WorkbenchSession(
    WorkbenchRuntimeHost runtimeHost,
    ActivationCoordinator activation,
    IDisposable appearanceSubscription) : IAsyncDisposable
{
    private int _disposed;

    public WorkbenchRuntimeHost RuntimeHost { get; } = runtimeHost;
    public ActivationCoordinator Activation { get; } = activation;

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        appearanceSubscription.Dispose();
        await Activation.DisposeAsync().ConfigureAwait(false);
        await RuntimeHost.DisposeAsync().ConfigureAwait(false);
    }
}
