using System.Collections.Concurrent;
using System.ComponentModel;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using PolyType;
using StreamJsonRpc;

namespace Noqaro.Extensibility;

[EditorBrowsable(EditorBrowsableState.Never)]
public class BrokeredClientProxy<TContract> : DispatchProxy, IAsyncDisposable
    where TContract : class, IShapeable<TContract>
{
    private delegate object? ProxyInvoker(
        BrokeredClientProxy<TContract> proxy,
        MethodInfo method,
        object?[] args,
        CancellationToken ct);

    private static readonly ConcurrentDictionary<MethodInfo, ProxyInvoker> Invokers = new();

    private readonly SemaphoreSlim _leaseLock = new(1, 1);
    private IServiceBroker? _broker;
    private ServiceMoniker? _moniker;
    private ServiceLease<TContract>? _cachedLease;
    private int _disposed;

    public static TContract Create(IServiceBroker broker, ServiceMoniker moniker)
    {
        if (typeof(IDisposable).IsAssignableFrom(typeof(TContract)))
            throw new NotSupportedException($"Brokered contract '{typeof(TContract).Name}' must not implement IDisposable; use IAsyncDisposable.");

        var proxy = Create<TContract, BrokeredClientProxy<TContract>>();
        var impl = (BrokeredClientProxy<TContract>)(object)proxy;
        impl._broker = broker;
        impl._moniker = moniker;
        return proxy;
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        ArgumentNullException.ThrowIfNull(targetMethod);

        if (targetMethod.DeclaringType == typeof(IAsyncDisposable) && targetMethod.Name == nameof(IAsyncDisposable.DisposeAsync))
            return DisposeAsync();

        var invokeArgs = args ?? [];
        var ct = ExtractCancellationToken(invokeArgs);
        var invoker = Invokers.GetOrAdd(targetMethod, static m => BuildInvoker(m));
        return invoker(this, targetMethod, invokeArgs, ct);
    }

    private static ProxyInvoker BuildInvoker(MethodInfo targetMethod)
    {
        var returnType = targetMethod.ReturnType;

        if (returnType == typeof(ValueTask))
            return static (proxy, method, args, ct) => proxy.InvokeValueTaskAsync(method, args, ct);

        if (returnType.IsGenericType && returnType.GetGenericTypeDefinition() == typeof(ValueTask<>))
            return CreateGenericInvoker(nameof(InvokeValueTaskResultBoxed), returnType.GetGenericArguments()[0]);

        if (returnType == typeof(Task))
            return static (proxy, method, args, ct) => proxy.InvokeTaskAsync(method, args, ct);

        if (returnType.IsGenericType && returnType.GetGenericTypeDefinition() == typeof(Task<>))
            return CreateGenericInvoker(nameof(InvokeTaskResultBoxed), returnType.GetGenericArguments()[0]);

        if (returnType.IsGenericType && returnType.GetGenericTypeDefinition() == typeof(IAsyncEnumerable<>))
            return CreateGenericInvoker(nameof(InvokeAsyncEnumerableBoxed), returnType.GetGenericArguments()[0]);

        throw new NotSupportedException(
            $"Brokered RPC client method '{typeof(TContract).Name}.{targetMethod.Name}' has unsupported return type '{returnType.Name}'.");
    }

    private static ProxyInvoker CreateGenericInvoker(string methodName, Type typeArg) =>
        typeof(BrokeredClientProxy<TContract>)
            .GetMethod(methodName, BindingFlags.Static | BindingFlags.NonPublic)!
            .MakeGenericMethod(typeArg)
            .CreateDelegate<ProxyInvoker>();

    private static object InvokeValueTaskResultBoxed<TResult>(
        BrokeredClientProxy<TContract> proxy, MethodInfo method, object?[] args, CancellationToken ct) =>
        proxy.InvokeValueTaskResultAsync<TResult>(method, args, ct);

    private static object InvokeTaskResultBoxed<TResult>(
        BrokeredClientProxy<TContract> proxy, MethodInfo method, object?[] args, CancellationToken ct) =>
        proxy.InvokeTaskResultAsync<TResult>(method, args, ct);

    private static object InvokeAsyncEnumerableBoxed<TItem>(
        BrokeredClientProxy<TContract> proxy, MethodInfo method, object?[] args, CancellationToken ct) =>
        proxy.InvokeAsyncEnumerable<TItem>(method, args, ct);

    private static object? InvokeClient(MethodInfo method, TContract client, object?[] args)
    {
        try
        {
            return method.Invoke(client, args);
        }
        catch (TargetInvocationException ex) when (ex.InnerException is not null)
        {
            ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
            throw;
        }
    }

    private async ValueTask<ServiceLease<TContract>> GetOrRentLeaseAsync(CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        if (Volatile.Read(ref _cachedLease) is { } existing)
            return existing;

        await _leaseLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            if (_cachedLease is not null)
                return _cachedLease;

            var broker = _broker ?? throw new InvalidOperationException("BrokeredClientProxy is not initialized.");
            var moniker = _moniker ?? throw new InvalidOperationException("BrokeredClientProxy is not initialized.");
            var rentResult = await broker.RentAsync<TContract>(moniker, ct).ConfigureAwait(false);
            var lease = rentResult switch
            {
                ServiceRented<TContract> rented => rented.Lease,
                ServiceVersionIncompatible incompatible => throw new InvalidOperationException(
                    $"Brokered service '{moniker}' is version-incompatible (offered: {incompatible.Offered?.ToString() ?? "unversioned"})."),
                ServiceUnavailable => throw new InvalidOperationException($"Brokered service '{moniker}' is not available.")
            };
            Volatile.Write(ref _cachedLease, lease);
            return lease;
        }
        finally
        {
            _leaseLock.Release();
        }
    }

    private async ValueTask InvalidateLeaseAsync(ServiceLease<TContract> broken)
    {
        await _leaseLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (ReferenceEquals(_cachedLease, broken))
            {
                Volatile.Write(ref _cachedLease, null);
                await broken.DisposeAsync().ConfigureAwait(false);
            }
        }
        finally
        {
            _leaseLock.Release();
        }
    }

    private async ValueTask InvokeValueTaskAsync(MethodInfo method, object?[] args, CancellationToken ct)
    {
        var lease = await GetOrRentLeaseAsync(ct).ConfigureAwait(false);
        try
        {
            await ((ValueTask)InvokeClient(method, lease.Client, args)!).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is ConnectionLostException or ObjectDisposedException)
        {
            await InvalidateLeaseAsync(lease).ConfigureAwait(false);
            lease = await GetOrRentLeaseAsync(ct).ConfigureAwait(false);
            await ((ValueTask)InvokeClient(method, lease.Client, args)!).ConfigureAwait(false);
        }
    }

    private async ValueTask<TResult> InvokeValueTaskResultAsync<TResult>(MethodInfo method, object?[] args, CancellationToken ct)
    {
        var lease = await GetOrRentLeaseAsync(ct).ConfigureAwait(false);
        try
        {
            return await ((ValueTask<TResult>)InvokeClient(method, lease.Client, args)!).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is ConnectionLostException or ObjectDisposedException)
        {
            await InvalidateLeaseAsync(lease).ConfigureAwait(false);
            lease = await GetOrRentLeaseAsync(ct).ConfigureAwait(false);
            return await ((ValueTask<TResult>)InvokeClient(method, lease.Client, args)!).ConfigureAwait(false);
        }
    }

    private async Task InvokeTaskAsync(MethodInfo method, object?[] args, CancellationToken ct)
    {
        var lease = await GetOrRentLeaseAsync(ct).ConfigureAwait(false);
        try
        {
            await ((Task)InvokeClient(method, lease.Client, args)!).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is ConnectionLostException or ObjectDisposedException)
        {
            await InvalidateLeaseAsync(lease).ConfigureAwait(false);
            lease = await GetOrRentLeaseAsync(ct).ConfigureAwait(false);
            await ((Task)InvokeClient(method, lease.Client, args)!).ConfigureAwait(false);
        }
    }

    private async Task<TResult> InvokeTaskResultAsync<TResult>(MethodInfo method, object?[] args, CancellationToken ct)
    {
        var lease = await GetOrRentLeaseAsync(ct).ConfigureAwait(false);
        try
        {
            return await ((Task<TResult>)InvokeClient(method, lease.Client, args)!).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is ConnectionLostException or ObjectDisposedException)
        {
            await InvalidateLeaseAsync(lease).ConfigureAwait(false);
            lease = await GetOrRentLeaseAsync(ct).ConfigureAwait(false);
            return await ((Task<TResult>)InvokeClient(method, lease.Client, args)!).ConfigureAwait(false);
        }
    }

    private async IAsyncEnumerable<TItem> InvokeAsyncEnumerable<TItem>(
        MethodInfo method,
        object?[] args,
        [EnumeratorCancellation] CancellationToken ct)
    {
        var lease = await GetOrRentLeaseAsync(ct).ConfigureAwait(false);
        var stream = (IAsyncEnumerable<TItem>)InvokeClient(method, lease.Client, args)!;
        await foreach (var item in stream.WithCancellation(ct).ConfigureAwait(false))
            yield return item;
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        var lease = Interlocked.Exchange(ref _cachedLease, null);
        if (lease is not null)
            await lease.DisposeAsync().ConfigureAwait(false);
        _leaseLock.Dispose();
    }

    private static CancellationToken ExtractCancellationToken(object?[] args)
    {
        for (var i = args.Length - 1; i >= 0; i--)
        {
            if (args[i] is CancellationToken ct)
                return ct;
        }

        return CancellationToken.None;
    }
}
