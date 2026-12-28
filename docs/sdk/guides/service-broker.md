# Service Broker（跨扩展 RPC）

`IServiceBroker` 负责跨 `PluginLoadContext` 的强类型 RPC、`IAsyncEnumerable<T>` 流式返回、OpenRPC 1.3.2 契约导出和运行时动态 `JsonRpc` 调用。底层传输分流机制见 [跨扩展 RPC](../concepts/cross-extension-rpc.md)。

## 1. 声明 RPC 契约

消息类型标注 `[GenerateShape]`，服务接口同时标注 `[JsonRpcContract]` 和 `[GenerateShape(IncludeMethods = MethodShapeFlags.PublicInstance)]`，两边都要声明为 `partial`。

你也可以在接口、方法、参数和消息属性上加 `System.ComponentModel.DescriptionAttribute`（位置记录的属性写法是 `[property: Description("...")]`），服务诊断的文档栏和导出的 OpenRPC 文档都会同步显示这些说明：

```csharp
using System.ComponentModel;
using System.Text.Json.Nodes;
using Noqaro.Extensibility;
using PolyType;
using StreamJsonRpc;

[GenerateShape]
public sealed partial record PingReply(
    [property: Description("Formatted greeting returned by the provider.")] string Message);

[JsonRpcContract, GenerateShape(IncludeMethods = MethodShapeFlags.PublicInstance)]
public partial interface IPingService
{
    [Description("Echoes a greeting from the provider extension.")]
    Task<PingReply> PingAsync(
        [Description("Caller display name.")] string name,
        CancellationToken ct = default);
}
```

## 2. 注册提供方与消费方

提供方传入本地名称注册服务，宿主将其限定为 `<extension-id>/<localName>`（对应 `BrokeredServiceId`）。消费方既可通过 `AddBrokeredClient<T>` 将代理注册到依赖注入容器，也可在运行期通过 `IServiceBroker` 按需租用强类型客户端或动态 `JsonRpc` 连接：

```csharp
public sealed class PingService : IPingService
{
    public Task<PingReply> PingAsync(string name, CancellationToken ct = default) =>
        Task.FromResult(new PingReply($"Pong, {name}"));
}

public static class PingRpc
{
    public static readonly BrokeredServiceId ServiceId = new("acme.ping/core");
    public static readonly ServiceMoniker Moniker = new(ServiceId, new Version(1, 0));

    public static void ConfigureProvider(IExtensionApplicationBuilder builder)
    {
        builder.AddBrokeredService<IPingService, PingService>("core", new BrokeredServiceOptions
        {
            Version = new Version(1, 0),
            Description = "Core greeting service."
        });
    }

    public static void ConfigureConsumer(IExtensionApplicationBuilder builder)
    {
        builder.AddBrokeredClient<IPingService>(Moniker);
    }

    public static async Task<string?> CallWithExplicitLeaseAsync(IServiceBroker broker, CancellationToken ct)
    {
        var rent = await broker.RentAsync<IPingService>(Moniker, ct);
        if (rent is not ServiceRented<IPingService> rented)
            return null; // ServiceUnavailable 或 ServiceVersionIncompatible

        await using ServiceLease<IPingService> lease = rented.Lease;
        var reply = await lease.Client.PingAsync("Noqaro", ct);
        return reply.Message;
    }

    public static JsonObject? InspectOpenRpcSchema(IServiceBroker broker) =>
        broker.ExportOpenRpcDocument(ServiceId);
}
```

## 选型与调试

- **必需依赖 vs 可选联动**：目标扩展为运行前提时，在入口类声明 `[ExtensionDependency]` 并使用 `AddBrokeredClient<T>` 注册代理，即可在命令类或 `BackgroundService` 中直接注入 `T`。若目标扩展仅为可选增强，应声明 `[ExtensionRecommendation]`（或不声明依赖），在运行期调用 `IServiceBroker.RentAsync<T>` 并处理 `ServiceUnavailable` 与 `ServiceVersionIncompatible` 分支。
- **多主版本平滑演进**：同一提供方扩展可对同一本地服务名多次调用 `AddBrokeredService`，只要各自的 `BrokeredServiceOptions.Version` 主版本号不同（例如同时提供 `1.0` 与 `2.0`）。升级契约主版本时保留旧主版本适配实现，可使既有消费方扩展无需同步发版即可继续调用。
- **及时释放租约**：`RentAsync` 和 `RentJsonRpcAsync` 返回的 `ServiceLease<T>` 持有跨上下文双工管道，单次调用或流式消费结束后要用 `await using` 释放。
- **用服务诊断在线自检**：打开菜单 **帮助 → 服务诊断**（或在命令面板搜索 **服务诊断**），可以在右侧文档栏同屏核对方法的**参数**、**返回值**和**所属服务**说明，用**表单视图**或 **JSON 视图**直接发起调用和流式订阅，也能在 **C#**、**OpenRPC** 标签页复制客户端契约代码或导出 `openrpc.json`。开发阶段建议打开左侧工具栏的 **强制跨管道序列化**，在同一扩展内提前测出跨上下文序列化问题。

完整示例：`samples/05-MessagingAndWorkflows`。
