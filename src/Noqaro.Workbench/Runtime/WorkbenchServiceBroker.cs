using System.Collections.Concurrent;
using System.IO.Pipelines;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Nerdbank.Streams;
using Noqaro.Extensibility;
using Noqaro.Extensibility.Modules;
using PolyType;
using R3;
using StreamJsonRpc;

namespace Noqaro.Workbench.Runtime;

internal sealed class WorkbenchServiceBroker : IServiceBroker, IDisposable
{
    private sealed record ProfferedEntry(
        ExtensionId Owner,
        ServiceMoniker Moniker,
        string? Description,
        ITypeShape ContractShape,
        BrokeredServiceDescriptor Descriptor,
        Func<object> ResolveServer,
        Func<IDuplexPipe, object, bool, JsonRpc> AttachServerPipe);

    private readonly ConcurrentDictionary<(BrokeredServiceId Id, int Major), ProfferedEntry> _entries = new();
    private readonly Subject<Unit> _changed = new();
    private readonly Func<bool>? _inspectPayloadsAsJson;
    private int _disposed;

    public WorkbenchServiceBroker(Func<bool>? inspectPayloadsAsJson = null)
    {
        _inspectPayloadsAsJson = inspectPayloadsAsJson;
    }

    internal bool ForceRpcPipe { get; set; }

    public int RegisteredServiceCount => _entries.Count;

    public Observable<Unit> Changed => _changed;

    public IServiceBroker CreateScoped(ExtensionId caller) =>
        new ScopedServiceBroker(this, caller);

    public void Register(ExtensionId owner, ProfferedRpcRegistration registration, IServiceProvider provider)
    {
        ArgumentNullException.ThrowIfNull(registration);
        ArgumentNullException.ThrowIfNull(provider);

        if (registration.Moniker.Id.Owner != owner)
        {
            throw new InvalidOperationException(
                $"Extension '{owner}' cannot proffer service '{registration.Moniker.Id}' owned by '{registration.Moniker.Id.Owner}'.");
        }

        var descriptor = BrokeredContractIntrospector.BuildDescriptor(
            registration.Moniker,
            registration.Description,
            registration.ContractShape);

        var entry = new ProfferedEntry(
            owner,
            registration.Moniker,
            registration.Description,
            registration.ContractShape,
            descriptor,
            () => registration.ResolveServer(provider),
            registration.AttachServerPipe);

        var major = (registration.Moniker.Version ?? new Version(1, 0)).Major;
        if (!_entries.TryAdd((registration.Moniker.Id, major), entry))
            throw new InvalidOperationException($"RPC service '{registration.Moniker.Id}' (major version {major}) is already proffered.");

        NotifyChanged();
    }

    public void Register<TContract, TService>(
        ExtensionId owner,
        ServiceMoniker moniker,
        TService instance,
        string? description = null)
        where TContract : class, IShapeable<TContract>
        where TService : class, TContract
    {
        ArgumentNullException.ThrowIfNull(moniker);
        ArgumentNullException.ThrowIfNull(instance);

        if (moniker.Id.Owner != owner)
        {
            throw new InvalidOperationException(
                $"Extension '{owner}' cannot proffer service '{moniker.Id}' owned by '{moniker.Id.Owner}'.");
        }

        var shape = TContract.GetTypeShape();
        var descriptor = BrokeredContractIntrospector.BuildDescriptor(moniker, description, shape);
        var entry = new ProfferedEntry(
            owner,
            moniker,
            description,
            shape,
            descriptor,
            () => instance,
            (pipe, target, debugJson) =>
            {
                IJsonRpcMessageFormatter formatter = debugJson
                    ? CreateJsonFormatter()
                    : new NerdbankMessagePackFormatter { TypeShapeProvider = shape.Provider };
                var rpc = new JsonRpc(new LengthHeaderMessageHandler(pipe, formatter));
                rpc.AddLocalRpcTarget(RpcTargetMetadata.FromShape(shape), target, null);
                rpc.StartListening();
                return rpc;
            });

        var major = (moniker.Version ?? new Version(1, 0)).Major;
        if (!_entries.TryAdd((moniker.Id, major), entry))
            throw new InvalidOperationException($"RPC service '{moniker.Id}' (major version {major}) is already proffered.");

        NotifyChanged();
    }

    public void UnregisterOwner(ExtensionId owner)
    {
        var removed = false;
        foreach (var (key, entry) in _entries)
        {
            if (entry.Owner == owner && _entries.TryRemove(new KeyValuePair<(BrokeredServiceId Id, int Major), ProfferedEntry>(key, entry)))
                removed = true;
        }

        if (removed)
            NotifyChanged();
    }

    public IReadOnlyList<BrokeredServiceDescriptor> GetServices()
    {
        if (Volatile.Read(ref _disposed) != 0)
            return [];

        return [.. _entries.Values
            .Select(static e => e.Descriptor)
            .OrderBy(static d => d.Id)
            .ThenBy(static d => d.Version)];
    }

    private ProfferedEntry? TryFindLatestEntry(BrokeredServiceId id) =>
        _entries.Values
            .Where(e => e.Moniker.Id == id)
            .OrderByDescending(static e => e.Moniker.Version)
            .FirstOrDefault();

    private (ProfferedEntry? Matched, Version? BestIncompatible) ResolveEntry(ServiceMoniker moniker)
    {
        if (moniker.Version is null)
        {
            var latest = TryFindLatestEntry(moniker.Id);
            return (latest, null);
        }

        if (_entries.TryGetValue((moniker.Id, moniker.Version.Major), out var sameMajor))
        {
            return IsVersionCompatible(moniker.Version, sameMajor.Moniker.Version)
                ? (sameMajor, null)
                : (null, sameMajor.Moniker.Version);
        }

        var anyOther = TryFindLatestEntry(moniker.Id);
        return (null, anyOther?.Moniker.Version);
    }

    public JsonObject? ExportOpenRpcDocument(BrokeredServiceId id)
    {
        if (Volatile.Read(ref _disposed) != 0 || TryFindLatestEntry(id) is not { } entry)
            return null;

        return BrokeredContractIntrospector.ExportOpenRpcDocument(
            entry.Moniker,
            entry.Description,
            entry.ContractShape);
    }

    public string? GenerateCSharpContractSource(BrokeredServiceId id)
    {
        if (Volatile.Read(ref _disposed) != 0 || TryFindLatestEntry(id) is not { } entry)
            return null;

        return BrokeredContractIntrospector.GenerateCSharpContractSource(
            entry.Moniker,
            entry.Description,
            entry.ContractShape);
    }

    public string BuildDefaultParametersJson(BrokeredServiceId id, string methodName)
    {
        if (Volatile.Read(ref _disposed) != 0 || TryFindLatestEntry(id) is not { } entry)
            return "{}";

        return BrokeredContractIntrospector.BuildDefaultParametersJson(entry.ContractShape, methodName);
    }

    internal System.Collections.Immutable.ImmutableArray<BrokeredContractIntrospector.BrokeredMemberDoc> InspectReturnMembers(
        BrokeredServiceId id,
        string methodName)
    {
        if (Volatile.Read(ref _disposed) != 0 || TryFindLatestEntry(id) is not { } entry)
            return [];

        return BrokeredContractIntrospector.InspectReturnMembers(entry.ContractShape, methodName);
    }

    public Task<ServiceRentResult<TClient>> RentAsync<TClient>(
        ServiceMoniker moniker,
        CancellationToken ct = default)
        where TClient : class, IShapeable<TClient>
    {
        ArgumentNullException.ThrowIfNull(moniker);
        ct.ThrowIfCancellationRequested();

        if (Volatile.Read(ref _disposed) != 0)
            return Task.FromResult<ServiceRentResult<TClient>>(new ServiceUnavailable(moniker));

        var (entry, incompatibleVersion) = ResolveEntry(moniker);
        if (entry is null)
        {
            return Task.FromResult<ServiceRentResult<TClient>>(incompatibleVersion is not null
                ? new ServiceVersionIncompatible(moniker, incompatibleVersion)
                : new ServiceUnavailable(moniker));
        }

        var serverInstance = entry.ResolveServer();

        if (!ForceRpcPipe && serverInstance is TClient direct)
            return Task.FromResult<ServiceRentResult<TClient>>(new ServiceRented<TClient>(new ServiceLease<TClient>(direct)));

        var debugJson = _inspectPayloadsAsJson?.Invoke() == true;
        var (serverPipe, clientPipe) = FullDuplexStream.CreatePipePair();

        JsonRpc? serverRpc = null;
        JsonRpc? clientRpc = null;
        try
        {
            serverRpc = entry.AttachServerPipe(serverPipe, serverInstance, debugJson);
            var clientShape = TClient.GetTypeShape();
            IJsonRpcMessageFormatter clientFormatter = debugJson
                ? CreateJsonFormatter()
                : new NerdbankMessagePackFormatter { TypeShapeProvider = clientShape.Provider };

            clientRpc = new JsonRpc(new LengthHeaderMessageHandler(clientPipe, clientFormatter));
            var clientProxy = clientRpc.Attach<TClient>();
            clientRpc.StartListening();

            var lease = new ServiceLease<TClient>(clientProxy, new RpcPipeLifetime(clientRpc, serverRpc, clientPipe, serverPipe));
            return Task.FromResult<ServiceRentResult<TClient>>(new ServiceRented<TClient>(lease));
        }
        catch
        {
            CleanupBrokenPipes(clientRpc, serverRpc, clientPipe, serverPipe);
            throw;
        }
    }

    public Task<ServiceRentResult<JsonRpc>> RentJsonRpcAsync(
        ServiceMoniker moniker,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(moniker);
        ct.ThrowIfCancellationRequested();

        if (Volatile.Read(ref _disposed) != 0)
            return Task.FromResult<ServiceRentResult<JsonRpc>>(new ServiceUnavailable(moniker));

        var (entry, incompatibleVersion) = ResolveEntry(moniker);
        if (entry is null)
        {
            return Task.FromResult<ServiceRentResult<JsonRpc>>(incompatibleVersion is not null
                ? new ServiceVersionIncompatible(moniker, incompatibleVersion)
                : new ServiceUnavailable(moniker));
        }

        var serverInstance = entry.ResolveServer();
        var (serverPipe, clientPipe) = FullDuplexStream.CreatePipePair();

        JsonRpc? serverRpc = null;
        JsonRpc? clientRpc = null;
        try
        {
            serverRpc = entry.AttachServerPipe(serverPipe, serverInstance, true);
            clientRpc = new JsonRpc(new LengthHeaderMessageHandler(clientPipe, CreateJsonFormatter()));
            clientRpc.StartListening();

            var lease = new ServiceLease<JsonRpc>(clientRpc, new RpcPipeLifetime(clientRpc, serverRpc, clientPipe, serverPipe));
            return Task.FromResult<ServiceRentResult<JsonRpc>>(new ServiceRented<JsonRpc>(lease));
        }
        catch
        {
            CleanupBrokenPipes(clientRpc, serverRpc, clientPipe, serverPipe);
            throw;
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        _entries.Clear();
        _changed.OnCompleted();
        _changed.Dispose();
    }

    private void NotifyChanged()
    {
        if (Volatile.Read(ref _disposed) == 0)
            _changed.OnNext(Unit.Default);
    }

    private static bool IsVersionCompatible(Version? required, Version? offered)
    {
        if (required is null)
            return true;

        return offered is not null &&
               offered.Major == required.Major &&
               offered >= required;
    }

    private static SystemTextJsonFormatter CreateJsonFormatter()
    {
        var formatter = new SystemTextJsonFormatter();
        formatter.JsonSerializerOptions.PropertyNameCaseInsensitive = true;
        formatter.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter());
        return formatter;
    }

    private static void CleanupBrokenPipes(
        JsonRpc? clientRpc,
        JsonRpc? serverRpc,
        IDuplexPipe clientPipe,
        IDuplexPipe serverPipe)
    {
        clientRpc?.Dispose();
        serverRpc?.Dispose();
        clientPipe.Input.Complete();
        clientPipe.Output.Complete();
        serverPipe.Input.Complete();
        serverPipe.Output.Complete();
    }

    private sealed class ScopedServiceBroker(WorkbenchServiceBroker inner, ExtensionId caller) : IServiceBroker
    {
        public ExtensionId Caller => caller;

        public IReadOnlyList<BrokeredServiceDescriptor> GetServices() => inner.GetServices();

        public JsonObject? ExportOpenRpcDocument(BrokeredServiceId id) => inner.ExportOpenRpcDocument(id);

        public Task<ServiceRentResult<TClient>> RentAsync<TClient>(
            ServiceMoniker moniker,
            CancellationToken cancellationToken = default)
            where TClient : class, IShapeable<TClient> =>
            inner.RentAsync<TClient>(moniker, cancellationToken);

        public Task<ServiceRentResult<JsonRpc>> RentJsonRpcAsync(
            ServiceMoniker moniker,
            CancellationToken cancellationToken = default) =>
            inner.RentJsonRpcAsync(moniker, cancellationToken);
    }

    private sealed class RpcPipeLifetime(
        JsonRpc clientRpc,
        JsonRpc serverRpc,
        IDuplexPipe clientPipe,
        IDuplexPipe serverPipe) : IAsyncDisposable, IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;

            clientRpc.Dispose();
            serverRpc.Dispose();
            clientPipe.Output.Complete();
            clientPipe.Input.Complete();
            serverPipe.Output.Complete();
            serverPipe.Input.Complete();
        }

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;

            clientRpc.Dispose();
            serverRpc.Dispose();
            await clientPipe.Output.CompleteAsync().ConfigureAwait(false);
            await clientPipe.Input.CompleteAsync().ConfigureAwait(false);
            await serverPipe.Output.CompleteAsync().ConfigureAwait(false);
            await serverPipe.Input.CompleteAsync().ConfigureAwait(false);
        }
    }
}
