using System.IO.Pipes;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using Noqaro.Extensibility;
using Noqaro.Workbench.Platform.Activation;

namespace Noqaro.Workbench.Platform.Windows.Activation;

[SupportedOSPlatform("windows")]
internal sealed class WindowsPipeSingleInstanceTransport : ISingleInstanceTransport
{
    private readonly Mutex _mutex;
    private readonly string _pipeName;

    private WindowsPipeSingleInstanceTransport(Mutex mutex, string pipeName)
    {
        _mutex = mutex;
        _pipeName = pipeName;
    }

    public static async Task<TransportAcquireResult> TryAcquireOrForwardAsync(
        ProductIdentity product,
        string key,
        Func<Stream, CancellationToken, Task> sendFrameAsync,
        CancellationToken cancellationToken)
    {
        var mutexName = $"{product.WindowsMutexPrefix}{key}";
        var pipeName = $"{product.WindowsPipePrefix}{key}";

        var mutex = new Mutex(initiallyOwned: false, mutexName, out var createdNew);
        if (createdNew)
            return new TransportAcquired(new WindowsPipeSingleInstanceTransport(mutex, pipeName));

        mutex.Dispose();
        var forwarded = await ForwardAsync(pipeName, sendFrameAsync, cancellationToken).ConfigureAwait(false);
        return forwarded ? TransportForwarded.Instance : TransportContended.Instance;
    }

    public async Task AcceptOnceAsync(
        Func<Stream, CancellationToken, Task> handleConnectionAsync,
        CancellationToken cancellationToken)
    {
        var security = new PipeSecurity();
        if (WindowsIdentity.GetCurrent().User is { } currentUser)
            security.AddAccessRule(new PipeAccessRule(currentUser, PipeAccessRights.FullControl, AccessControlType.Allow));

        await using var server = NamedPipeServerStreamAcl.Create(
            _pipeName,
            PipeDirection.InOut,
            NamedPipeServerStream.MaxAllowedServerInstances,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous,
            inBufferSize: 4096,
            outBufferSize: 256,
            security);

        await server.WaitForConnectionAsync(cancellationToken).ConfigureAwait(false);
        await handleConnectionAsync(server, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<bool> ForwardAsync(
        string pipeName,
        Func<Stream, CancellationToken, Task> sendFrameAsync,
        CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < 25; attempt++)
        {
            try
            {
                await using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
                await client.ConnectAsync(200, cancellationToken).ConfigureAwait(false);
                await sendFrameAsync(client, cancellationToken).ConfigureAwait(false);
                return true;
            }
            catch (TimeoutException)
            {
                await Task.Delay(50, cancellationToken).ConfigureAwait(false);
            }
            catch (IOException)
            {
                await Task.Delay(50, cancellationToken).ConfigureAwait(false);
            }
        }

        return false;
    }

    public void Dispose() => _mutex.Dispose();
}
