using System.ComponentModel;
using Noqaro.Extensibility;
using PolyType;
using StreamJsonRpc;

namespace Noqaro.Samples.MessagingAndWorkflows;

[GenerateShape]
public sealed partial record SyncStatusSnapshot(
    [property: Description("Monotonic identifier of the sync run.")] int RunId,
    [property: Description("Current lifecycle phase of the run.")] string Phase,
    [property: Description("Human-readable status detail or callback path.")] string Detail);

[GenerateShape]
public sealed partial record SyncEvent(
    [property: Description("Identifier of the sync run emitting this event.")] int RunId,
    [property: Description("Transition kind (Started, Completed, or Canceled).")] string Kind,
    [property: Description("Context payload associated with the transition.")] string Detail);

[JsonRpcContract, GenerateShape(IncludeMethods = MethodShapeFlags.PublicInstance)]
public partial interface ISyncWorkflowRpc
{
    [Description("Returns the latest sync run snapshot, or null if idle.")]
    Task<SyncStatusSnapshot?> GetStatusAsync(CancellationToken ct = default);

    [Description("Streams real-time workflow state transitions.")]
    IAsyncEnumerable<SyncEvent> WatchEventsAsync(CancellationToken ct = default);
}

public static class SyncMessaging
{
    public const string ExtensionId = "samples.messaging-workflows";
    public const string ServiceLocalName = "sync";
    public static readonly Version ServiceVersion = new(1, 0);
    public static readonly ServiceMoniker ServiceMoniker = new($"{ExtensionId}/{ServiceLocalName}", ServiceVersion);
}
