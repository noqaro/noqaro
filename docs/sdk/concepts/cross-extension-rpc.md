# 跨扩展 RPC

不同扩展运行在相互隔离的 `PluginLoadContext` 里，不能直接把对方的对象强转成自己的 CLR 类型。跨扩展的服务调用、服务发现与契约导出统一走 `IServiceBroker`。

```mermaid
flowchart LR
    Cons["消费方扩展<br/>AddBrokeredClient / RentAsync&lt;T&gt;"] --> Broker{"是否同一 ALC？"}
    Broker -- 是 --> Direct["直接返回服务端实例<br/>零序列化"] --> Prov["提供方扩展<br/>AddBrokeredService&lt;T, TImpl&gt;"]
    Broker -- 否 --> Pipe["FullDuplexStream 内存管道<br/>StreamJsonRpc + Nerdbank.MessagePack + PolyType"] <--> Prov
```

## 传输分流与结构化契约

- **同上下文直连**：在同一个 `PluginLoadContext` 内调用时，Broker 直接返回服务端实例，不走管道也不做序列化。
- **跨上下文管道**：跨越不同 `PluginLoadContext` 时，Broker 建立内存双工管道（`FullDuplexStream`），基于 `StreamJsonRpc`、`Nerdbank.MessagePack` 和 `PolyType` 转发普通调用以及 `IAsyncEnumerable<T>` 流式返回。
- **自省与诊断**：`AddBrokeredService` 会把服务限定在当前扩展的命名空间下（`<extension-id>/<local-name>`），同时从 `PolyType` 类型形状提取 `BrokeredServiceDescriptor` 和标准 OpenRPC 1.3.2 文档（`ExportOpenRpcDocument`）。在工作台打开 **帮助 → 服务诊断**，可以同屏看文档、在线调试或订阅流、开启 **强制跨管道序列化** 自检，还能直接复制客户端 C# 接口或导出 `openrpc.json`。

跨上下文通信按消息结构匹配，不依赖共享 CLR 类型身份，所以消费方不用引用提供方的 DLL。两边各自声明签名与字段结构一致的接口和 DTO（也可以直接从 **服务诊断** 的 **C#** 标签页复制），再用 `ServiceMoniker`（`BrokeredServiceId` 加可选 `Version`）对接即可。

## 常见契约错误

- 契约接口只标了 `[JsonRpcContract]`、漏掉 `[GenerateShape(IncludeMethods = MethodShapeFlags.PublicInstance)]` 或没写成 `partial interface`，会触发编译错误 `CS0311`，或在注册时因为缺少方法形状被拒绝。
- 参数和返回值里的自定义记录或类必须标注 `[GenerateShape]` 并声明为 `partial`；不能在跨扩展契约里传递 Avalonia `Control`、已打开的 `Stream` 或委托实例。
- 手动调用 `IServiceBroker.RentAsync<T>` 或 `RentJsonRpcAsync` 拿到 `ServiceRented<T>` 后，记得对 `rented.Lease`（`ServiceLease<T>`）使用 `await using`，及时释放底层 RPC 管道。

完整写法见 [Service Broker 指南](../guides/service-broker.md)。
