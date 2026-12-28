using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Noqaro.Extensibility;
using Noqaro.Workbench.Platform.Unix.Activation;
using Noqaro.Workbench.Platform.Windows.Activation;
using R3;

namespace Noqaro.Workbench.Platform.Activation;

public sealed class SingleInstanceActivationBridge : IAsyncDisposable, IDisposable
{
    public const int MaxPayloadBytes = 65_536;
    private const int MaxConnectionsPerWindow = 32;
    private static readonly TimeSpan RateLimitWindow = TimeSpan.FromSeconds(5);
    private static readonly byte[] AckBytes = PlatformIntegrationSpec.SingleInstanceAckFrame.ToArray();

    private readonly CancellationTokenSource _lifetime = new();
    private readonly Queue<string?> _pendingPayloads = new();
    private readonly Subject<string?> _activations = new();
    private readonly Lock _activationGate = new();
    private readonly Lock _rateGate = new();
    private readonly Queue<DateTimeOffset> _recentConnections = new();
    private readonly ISingleInstanceTransport _transport;
    private readonly TimeProvider _time;

    private bool _hasSubscriber;
    private Task? _acceptLoopTask;
    private int _disposed;

    /// <summary>
    /// Stream of incoming activation payloads from secondary instances.
    /// Any payloads received before the first subscription are replayed in FIFO order on subscribe.
    /// </summary>
    public Observable<string?> Activations => Observable.Create<string?>(observer =>
    {
        List<string?> backlog;
        IDisposable liveSub;
        lock (_activationGate)
        {
            backlog = [];
            while (_pendingPayloads.Count > 0)
                backlog.Add(_pendingPayloads.Dequeue());

            _hasSubscriber = true;
            liveSub = _activations.Subscribe(observer);
        }

        foreach (var item in backlog)
            observer.OnNext(item);

        return liveSub;
    });

    private SingleInstanceActivationBridge(ISingleInstanceTransport transport, TimeProvider timeProvider)
    {
        _transport = transport;
        _time = timeProvider;
        _acceptLoopTask = Task.Run(() => RunAcceptLoopAsync(_lifetime.Token));
    }

    public static async Task<(SingleInstanceActivationBridge? Primary, bool Forwarded)> TryAcquirePrimaryOrForwardAsync(
        string homeRootPath,
        ProductIdentity product,
        string? activationPayload = null,
        TimeProvider? timeProvider = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(homeRootPath);
        ArgumentNullException.ThrowIfNull(product);
        var normalizedHome = NormalizeHomePath(homeRootPath);
        Directory.CreateDirectory(normalizedHome);
        var key = ComputeHomeHash(normalizedHome);
        var time = timeProvider ?? TimeProvider.System;

        Task SendAsync(Stream stream, CancellationToken ct) =>
            SendFrameAndAwaitAckAsync(stream, activationPayload, ct);

        var (transport, forwarded) = OperatingSystem.IsWindows()
            ? await WindowsPipeSingleInstanceTransport.TryAcquireOrForwardAsync(product, key, SendAsync, cancellationToken).ConfigureAwait(false)
            : await UnixSocketSingleInstanceTransport.TryAcquireOrForwardAsync(product, normalizedHome, key, SendAsync, cancellationToken).ConfigureAwait(false);

        return transport is not null
            ? (new SingleInstanceActivationBridge(transport, time), false)
            : (null, forwarded);
    }

    private static async Task SendFrameAndAwaitAckAsync(Stream stream, string? payload, CancellationToken ct)
    {
        var utf8 = string.IsNullOrEmpty(payload) ? [] : Encoding.UTF8.GetBytes(payload);
        if (utf8.Length > MaxPayloadBytes)
            throw new InvalidOperationException($"Activation payload exceeds maximum size of {MaxPayloadBytes} bytes.");

        var header = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(header, utf8.Length);
        await stream.WriteAsync(header, ct).ConfigureAwait(false);
        if (utf8.Length > 0)
            await stream.WriteAsync(utf8, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);

        var ack = new byte[AckBytes.Length];
        await stream.ReadExactlyAsync(ack, ct).ConfigureAwait(false);
    }

    private void EnqueuePayload(string? payload)
    {
        lock (_activationGate)
        {
            if (!_hasSubscriber)
            {
                _pendingPayloads.Enqueue(payload);
                return;
            }
        }

        if (Volatile.Read(ref _disposed) == 0)
            _activations.OnNext(payload);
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

        string? payload = null;
        if (payloadLen > 0)
        {
            var payloadBuf = new byte[payloadLen];
            await stream.ReadExactlyAsync(payloadBuf, ct).ConfigureAwait(false);
            payload = Encoding.UTF8.GetString(payloadBuf);
        }

        await stream.WriteAsync(AckBytes, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
        EnqueuePayload(payload);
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

        _lifetime.Cancel();
        _transport.Dispose();
        _activations.OnCompleted();
        _activations.Dispose();
        _lifetime.Dispose();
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
