# 05 · Messaging & Async Workflows

Cross-extension RPC and `IAsyncEnumerable<T>` event streaming via `IServiceBroker`, typed `Channel<T>` actor, live progress notifications, URI callbacks, and OpenTelemetry instrumentation.

## Demonstrated APIs

- `NoqaroExtension.Configure(IExtensionApplicationBuilder)`, `builder.AddBrokeredService<ISyncWorkflowRpc, SyncWorkflowActor>(localName, BrokeredServiceOptions)`, `builder.AddBrokeredClient<ISyncWorkflowRpc>(ServiceMoniker)`, `builder.Commands.Add<...>(...)`, and `BackgroundService`
- Direct DI injection of `ISyncWorkflowRpc` (and low-level `IServiceBroker.RentAsync<T>`) with `[JsonRpcContract, GenerateShape]` contract and `[GenerateShape]` record payloads (`GetStatusAsync` + `WatchEventsAsync` `IAsyncEnumerable<SyncEvent>` stream)
- Single-writer `Channel<T>` actor running a `(State, Intent) -> (State, Effects)` state machine
- `INotifications.Track` (`ILiveNotification : IProgress<NotificationProgress>`) cancellable progress + `builder.AddUriHandler<T>()` & `IUriCallbacks` (`Create` returning `IDisposable` `UriCallbackRegistration`)
- `ActivitySource`, `Meter`, and `[LoggerMessage]` telemetry
