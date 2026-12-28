using System.Collections.Immutable;
using System.Text.Json.Nodes;
using PolyType;
using StreamJsonRpc;

namespace Noqaro.Extensibility;

public sealed record ServiceMoniker
{
    public ServiceMoniker(BrokeredServiceId id, Version? version = null)
    {
        if (!id.IsInitialized)
            throw new ArgumentException("The service identifier must be initialized.", nameof(id));
        Id = id;
        Version = version;
    }

    public ServiceMoniker(string id, Version? version = null)
        : this(new BrokeredServiceId(id), version)
    {
    }

    public BrokeredServiceId Id { get; }
    public Version? Version { get; }

    public override string ToString() => Version is null ? Id.Value : $"{Id.Value}@{Version}";
}

public sealed record BrokeredServiceOptions
{
    public Version Version { get; init; } = new(1, 0);
    public string? Description { get; init; }
}

public enum BrokeredMethodKind
{
    Call,
    Void,
    Stream
}

public sealed record BrokeredParameterDescriptor(
    string Name,
    string TypeDisplayName,
    bool IsRequired,
    JsonNode? DefaultValue = null,
    string? Description = null);

public sealed record BrokeredMethodDescriptor(
    string Name,
    BrokeredMethodKind Kind,
    string ReturnTypeDisplayName,
    ImmutableArray<BrokeredParameterDescriptor> Parameters,
    string? Description = null);

public sealed record BrokeredServiceDescriptor(
    BrokeredServiceId Id,
    Version Version,
    ImmutableArray<BrokeredMethodDescriptor> Methods,
    string? Description = null)
{
    public ExtensionId Owner => Id.Owner;
    public ServiceMoniker Moniker => new(Id, Version);
}

/// <summary>Disposing the lease releases the client connection.</summary>
public sealed class ServiceLease<TClient>(TClient client, IAsyncDisposable? pipeLifetime = null)
    : IAsyncDisposable
    where TClient : class
{
    private IAsyncDisposable? _pipeLifetime = pipeLifetime;

    public TClient Client { get; } = client ?? throw new ArgumentNullException(nameof(client));

    public ValueTask DisposeAsync()
    {
        var lifetime = Interlocked.Exchange(ref _pipeLifetime, null);
        return lifetime is null ? ValueTask.CompletedTask : lifetime.DisposeAsync();
    }
}

public sealed record ServiceRented<TClient>(ServiceLease<TClient> Lease) where TClient : class;
public sealed record ServiceUnavailable(ServiceMoniker Moniker);
public sealed record ServiceVersionIncompatible(ServiceMoniker Requested, Version? Offered);

public union ServiceRentResult<TClient>(
    ServiceRented<TClient>,
    ServiceUnavailable,
    ServiceVersionIncompatible)
    where TClient : class;

public interface IServiceBroker
{
    IReadOnlyList<BrokeredServiceDescriptor> GetServices();

    JsonObject? ExportOpenRpcDocument(BrokeredServiceId id);

    Task<ServiceRentResult<TClient>> RentAsync<TClient>(
        ServiceMoniker moniker,
        CancellationToken cancellationToken = default)
        where TClient : class, IShapeable<TClient>;

    Task<ServiceRentResult<TClient>> RentAsync<TClient>(
        BrokeredServiceId id,
        CancellationToken cancellationToken = default)
        where TClient : class, IShapeable<TClient> =>
        RentAsync<TClient>(new ServiceMoniker(id), cancellationToken);

    Task<ServiceRentResult<JsonRpc>> RentJsonRpcAsync(
        ServiceMoniker moniker,
        CancellationToken cancellationToken = default);
}
