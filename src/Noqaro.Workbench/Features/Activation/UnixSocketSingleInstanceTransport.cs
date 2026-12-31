using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Text;
using Noqaro.Extensibility;
using Noqaro.Workbench.Home;
using Noqaro.Workbench.Platform.Activation;

namespace Noqaro.Workbench.Platform.Unix.Activation;

[UnsupportedOSPlatform("windows")]
internal sealed class UnixSocketSingleInstanceTransport : ISingleInstanceTransport
{
    // Stay safely below sockaddr_un.sun_path limits (104 bytes on macOS, 108 bytes on Linux, including NUL).
    private const int MaxSocketPathBytes = 100;

    private readonly FileStream _lockStream;
    private readonly string _socketPath;
    private readonly Socket _listener;

    private UnixSocketSingleInstanceTransport(FileStream lockStream, string socketPath, Socket listener)
    {
        _lockStream = lockStream;
        _socketPath = socketPath;
        _listener = listener;
    }

    public static async Task<TransportAcquireResult> TryAcquireOrForwardAsync(
        ProductIdentity product,
        string normalizedHome,
        string key,
        Func<Stream, CancellationToken, Task> sendFrameAsync,
        CancellationToken cancellationToken)
    {
        var stateDir = Path.Combine(normalizedHome, AppHomeLayout.StateZone);
        Directory.CreateDirectory(stateDir);
        var lockPath = Path.Combine(stateDir, $"{product.UnixInstanceFilePrefix}{key}.lock");
        var sockPath = ResolveSocketPath(stateDir, $"{product.UnixInstanceFilePrefix}{key}.sock");

        FileStream? lockStream = null;
        try
        {
            lockStream = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException)
        {
            lockStream = null;
        }

        if (lockStream is not null)
        {
            if (File.Exists(sockPath))
                File.Delete(sockPath);

            var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            listener.Bind(new UnixDomainSocketEndPoint(sockPath));
            listener.Listen(8);
            File.SetUnixFileMode(sockPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);

            return new TransportAcquired(new UnixSocketSingleInstanceTransport(lockStream, sockPath, listener));
        }

        var forwarded = await ForwardAsync(sockPath, sendFrameAsync, cancellationToken).ConfigureAwait(false);
        return forwarded ? TransportForwarded.Instance : TransportContended.Instance;
    }

    public async Task AcceptOnceAsync(
        Func<Stream, CancellationToken, Task> handleConnectionAsync,
        CancellationToken cancellationToken)
    {
        using var client = await _listener.AcceptAsync(cancellationToken).ConfigureAwait(false);
        await using var stream = new NetworkStream(client, ownsSocket: false);
        await handleConnectionAsync(stream, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<bool> ForwardAsync(
        string sockPath,
        Func<Stream, CancellationToken, Task> sendFrameAsync,
        CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < 25; attempt++)
        {
            try
            {
                using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                await socket.ConnectAsync(new UnixDomainSocketEndPoint(sockPath), cancellationToken).ConfigureAwait(false);
                await using var stream = new NetworkStream(socket, ownsSocket: false);
                await sendFrameAsync(stream, cancellationToken).ConfigureAwait(false);
                return true;
            }
            catch (SocketException)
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

    private static string ResolveSocketPath(string stateDir, string fileName)
    {
        var preferred = Path.Combine(stateDir, fileName);
        if (Encoding.UTF8.GetByteCount(preferred) <= MaxSocketPathBytes)
            return preferred;

        var xdgRuntimeDir = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
        if (!string.IsNullOrWhiteSpace(xdgRuntimeDir) && Directory.Exists(xdgRuntimeDir))
        {
            var runtimeCandidate = Path.Combine(xdgRuntimeDir, fileName);
            if (Encoding.UTF8.GetByteCount(runtimeCandidate) <= MaxSocketPathBytes)
                return runtimeCandidate;
        }

        var tempCandidate = Path.Combine(Path.GetTempPath(), fileName);
        if (Encoding.UTF8.GetByteCount(tempCandidate) <= MaxSocketPathBytes)
            return tempCandidate;

        return Path.Combine("/tmp", fileName);
    }

    public void Dispose()
    {
        _listener.Dispose();
        _lockStream.Dispose();
        if (File.Exists(_socketPath))
        {
            try { File.Delete(_socketPath); } catch (IOException) { }
        }
    }
}
