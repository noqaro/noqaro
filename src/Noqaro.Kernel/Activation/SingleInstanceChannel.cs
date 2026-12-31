using System.Buffers.Binary;
using System.Collections.Immutable;
using System.IO.Pipes;
using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;

using R3;

namespace Noqaro.Kernel.Activation;

public closed record ActivationMessage
{
    public sealed record FocusWindow : ActivationMessage
    {
        private FocusWindow() { }
        public static FocusWindow Instance { get; } = new();
    }

    public sealed record OpenTargets(ImmutableArray<string> Targets) : ActivationMessage;
}

public sealed record PrimaryAcquired(SingleInstanceChannel Channel);

public sealed record ForwardedToPrimary
{
    private ForwardedToPrimary() { }
    public static ForwardedToPrimary Instance { get; } = new();
}

public sealed record PrimaryContended
{
    private PrimaryContended() { }
    public static PrimaryContended Instance { get; } = new();
}

public union SingleInstanceResult(
    PrimaryAcquired,
    ForwardedToPrimary,
    PrimaryContended);

internal interface ISingleInstanceTransport : IDisposable
{
    Task AcceptOnceAsync(Func<Stream, CancellationToken, Task> handleConnectionAsync, CancellationToken cancellationToken);
}

internal sealed record TransportAcquired(ISingleInstanceTransport Transport);
internal sealed record TransportForwarded { public static TransportForwarded Instance { get; } = new(); }
internal sealed record TransportContended { public static TransportContended Instance { get; } = new(); }
internal union TransportAcquireResult(TransportAcquired, TransportForwarded, TransportContended);

public sealed class SingleInstanceChannel : IAsyncDisposable, IDisposable
{
    public const int MaxPayloadBytes = 65_536;
    private const char TargetDelimiter = '\0';
    private const int MaxConnectionsPerWindow = 32;
    private static readonly TimeSpan RateLimitWindow = TimeSpan.FromSeconds(5);
    private static readonly byte[] AckBytes = ProductIdentityExtensions.SingleInstanceAckFrame.ToArray();

    private readonly LifetimeDefinition _lifetime = new();
    private readonly Queue<ActivationMessage> _pendingMessages = new();
    private readonly SignalStream<ActivationMessage> _activations = new();
    private readonly Lock _activationGate = new();
    private readonly Lock _rateGate = new();
    private readonly Queue<DateTimeOffset> _recentConnections = new();
    private readonly ISingleInstanceTransport _transport;
    private readonly TimeProvider _time;

    private bool _hasSubscriber;
    private Task? _acceptLoopTask;
    private int _disposed;

    public Observable<ActivationMessage> Activations => Observable.Create<ActivationMessage>(observer =>
    {
        List<ActivationMessage> backlog;
        IDisposable liveSub;
        lock (_activationGate)
        {
            backlog = [];
            while (_pendingMessages.Count > 0)
                backlog.Add(_pendingMessages.Dequeue());

            _hasSubscriber = true;
            liveSub = _activations.Subscribe(observer);
        }

        foreach (var item in backlog)
            observer.OnNext(item);

        return liveSub;
    });

    private SingleInstanceChannel(ISingleInstanceTransport transport, TimeProvider timeProvider)
    {
        _transport = transport;
        _time = timeProvider;
        _acceptLoopTask = Task.Run(() => RunAcceptLoopAsync(_lifetime.Lifetime.Token));
    }

    public static async Task<SingleInstanceResult> TryAcquireOrForwardAsync(
        string homeRootPath,
        ProductIdentity product,
        ImmutableArray<string> targets = default,
        TimeProvider? timeProvider = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(homeRootPath);
        ArgumentNullException.ThrowIfNull(product);
        var normalizedHome = NormalizeHomePath(homeRootPath);
        Directory.CreateDirectory(normalizedHome);
        var key = ComputeHomeHash(normalizedHome);
        var time = timeProvider ?? TimeProvider.System;
        var frameBytes = EncodeTargetsFrame(targets);

        Task SendAsync(Stream stream, CancellationToken ct) =>
            SendFrameAndAwaitAckAsync(stream, frameBytes, ct);

        var result = OperatingSystem.IsWindows()
            ? await WindowsPipeTransport.TryAcquireOrForwardAsync(product, key, SendAsync, cancellationToken).ConfigureAwait(false)
            : await UnixSocketTransport.TryAcquireOrForwardAsync(product, normalizedHome, key, SendAsync, cancellationToken).ConfigureAwait(false);

        return result switch
        {
            TransportAcquired(var transport) => new PrimaryAcquired(new SingleInstanceChannel(transport, time)),
            TransportForwarded => ForwardedToPrimary.Instance,
            TransportContended => PrimaryContended.Instance
        };
    }

    public static byte[] EncodeTargetsFrame(ImmutableArray<string> targets)
    {
        if (targets.IsDefaultOrEmpty)
            return [];

        var sanitized = new List<string>(targets.Length);
        foreach (var raw in targets)
        {
            if (string.IsNullOrWhiteSpace(raw))
                continue;

            var trimmed = raw.Trim();
            if (trimmed.Contains(TargetDelimiter))
                throw new ArgumentException("Activation target cannot contain NUL characters.", nameof(targets));

            sanitized.Add(trimmed);
        }

        if (sanitized.Count == 0)
            return [];

        var utf8 = Encoding.UTF8.GetBytes(string.Join(TargetDelimiter, sanitized));
        if (utf8.Length > MaxPayloadBytes)
            throw new InvalidOperationException($"Activation payload exceeds maximum size of {MaxPayloadBytes} bytes.");

        return utf8;
    }

    public static ActivationMessage DecodeTargetsFrame(ReadOnlySpan<byte> utf8)
    {
        if (utf8.IsEmpty)
            return ActivationMessage.FocusWindow.Instance;

        var decoded = Encoding.UTF8.GetString(utf8);
        var parts = decoded.Split(TargetDelimiter, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return parts.Length == 0
            ? ActivationMessage.FocusWindow.Instance
            : new ActivationMessage.OpenTargets([.. parts]);
    }

    private static async Task SendFrameAndAwaitAckAsync(Stream stream, byte[] utf8, CancellationToken ct)
    {
        var header = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(header, utf8.Length);
        await stream.WriteAsync(header, ct).ConfigureAwait(false);
        if (utf8.Length > 0)
            await stream.WriteAsync(utf8, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);

        var ack = new byte[AckBytes.Length];
        await stream.ReadExactlyAsync(ack, ct).ConfigureAwait(false);
    }

    private void EnqueueMessage(ActivationMessage message)
    {
        lock (_activationGate)
        {
            if (!_hasSubscriber)
            {
                _pendingMessages.Enqueue(message);
                return;
            }
        }

        _activations.Emit(message);
    }

    private async Task RunAcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && Volatile.Read(ref _disposed) == 0)
        {
            try
            {
                await _transport.AcceptOnceAsync(HandleConnectionAsync, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch
            {
                try
                {
                    await Task.Delay(50, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    break;
                }
            }
        }
    }

    private async Task HandleConnectionAsync(Stream stream, CancellationToken ct)
    {
        if (!AllowIncomingConnection())
            return;

        var lenBuf = new byte[4];
        try
        {
            await stream.ReadExactlyAsync(lenBuf, ct).ConfigureAwait(false);
        }
        catch (EndOfStreamException)
        {
            return;
        }

        var payloadLen = BinaryPrimitives.ReadInt32LittleEndian(lenBuf);
        if (payloadLen < 0 || payloadLen > MaxPayloadBytes)
            return;

        ActivationMessage message;
        if (payloadLen == 0)
        {
            message = ActivationMessage.FocusWindow.Instance;
        }
        else
        {
            var payloadBuf = new byte[payloadLen];
            await stream.ReadExactlyAsync(payloadBuf, ct).ConfigureAwait(false);
            message = DecodeTargetsFrame(payloadBuf);
        }

        await stream.WriteAsync(AckBytes, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
        EnqueueMessage(message);
    }

    private bool AllowIncomingConnection()
    {
        var now = _time.GetUtcNow();
        lock (_rateGate)
        {
            while (_recentConnections.Count > 0 && now - _recentConnections.Peek() > RateLimitWindow)
                _recentConnections.Dequeue();

            if (_recentConnections.Count >= MaxConnectionsPerWindow)
                return false;

            _recentConnections.Enqueue(now);
            return true;
        }
    }

    private static string NormalizeHomePath(string rawPath)
    {
        var full = Path.GetFullPath(rawPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return OperatingSystem.IsWindows() ? full.ToUpperInvariant() : full;
    }

    private static string ComputeHomeHash(string normalizedPath)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(normalizedPath));
        return Convert.ToHexString(hash.AsSpan(0, 12)).ToLowerInvariant();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        _lifetime.Dispose();
        _transport.Dispose();
        _activations.Dispose();
    }

    public async ValueTask DisposeAsync()
    {
        var acceptTask = _acceptLoopTask;
        _acceptLoopTask = null;
        Dispose();
        if (acceptTask is not null)
        {
            try { await acceptTask.WaitAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false); }
            catch (OperationCanceledException) { }
            catch (TimeoutException) { }
        }
    }
}

[SupportedOSPlatform("windows")]
internal sealed class WindowsPipeTransport : ISingleInstanceTransport
{
    private readonly Mutex _mutex;
    private readonly string _pipeName;

    private WindowsPipeTransport(Mutex mutex, string pipeName)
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
            return new TransportAcquired(new WindowsPipeTransport(mutex, pipeName));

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
            catch (Exception ex) when (ex is TimeoutException or IOException)
            {
                await Task.Delay(50, cancellationToken).ConfigureAwait(false);
            }
        }

        return false;
    }

    public void Dispose() => _mutex.Dispose();
}

[UnsupportedOSPlatform("windows")]
internal sealed class UnixSocketTransport : ISingleInstanceTransport
{
    private const int MaxSocketPathBytes = 100;

    private readonly FileStream _lockStream;
    private readonly string _socketPath;
    private readonly Socket _listener;

    private UnixSocketTransport(FileStream lockStream, string socketPath, Socket listener)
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

            return new TransportAcquired(new UnixSocketTransport(lockStream, sockPath, listener));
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
            catch (Exception ex) when (ex is SocketException or IOException)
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
