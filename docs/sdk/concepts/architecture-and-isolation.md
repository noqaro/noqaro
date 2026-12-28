# 架构与隔离边界

每个已启用的扩展都运行在宿主进程内，各自拥有一个独立的、非可回收的 `PluginLoadContext`（继承自 `AssemblyLoadContext`）。核心契约和 UI 框架程序集由宿主统一共享，扩展自己的业务代码和第三方依赖则留在各自的加载上下文里，互不干扰。

```mermaid
flowchart TB
    subgraph HostALC["Host Default ALC（宿主共享程序集）"]
        Shared["Noqaro.Extensibility / Jewel / Avalonia / CommunityToolkit.Mvvm / R3 / Zio / StreamJsonRpc / PolyType / Microsoft.Extensions"]
    end

    subgraph DevLink["Dev-Link 影子目录"]
        Shadow["bin/Debug/net11.0 → 隔离副本（避免编译期 DLL 文件锁）"]
    end

    subgraph ExtA["PluginLoadContext A（非可回收）"]
        Prov["Provider Extension<br/>AddBrokeredService&lt;TContract, TImpl&gt;"]
        DepsA["私有依赖 v1.x"]
    end

    subgraph ExtB["PluginLoadContext B（非可回收）"]
        Cons["Consumer Extension<br/>AddBrokeredClient&lt;TContract&gt;"]
        DepsB["私有依赖 v2.x"]
    end

    Broker{"IServiceBroker"}
    Direct["同上下文直连"]
    Pipe["跨上下文双工内存管道<br/>StreamJsonRpc + Nerdbank.MessagePack + PolyType"]

    Shared -. 统一解析 .-> ExtA
    Shared -. 统一解析 .-> ExtB
    Shadow -. 加载 .-> ExtA

    Cons --> Broker
    Broker -- 同一 ALC --> Direct --> Prov
    Broker -- 跨 ALC --> Pipe <--> Prov
```

## 共享程序集版本规则与编译诊断

共享清单由宿主统一维护（完整列表见 [宿主共享程序集参考](../reference/host-shared-assemblies.md)）。打包 `.noqaro-ext` 时，MSBuild 任务会自动剔除清单里的 DLL，运行时统一绑定到宿主默认上下文中的实例。

如果扩展显式引用了与宿主不兼容的共享包版本，构建阶段会直接报出诊断：

| 诊断码 | 级别 | 触发条件与处理方式 |
| :--- | :---: | :--- |
| [`NQSDK1001`](../reference/diagnostics.md#nqsdk1001) | Error | 共享程序集主版本与宿主不一致，或次版本高于宿主。删掉显式高版本 `PackageReference`，改回与 `Noqaro.Sdk` 一致的基线版本。 |
| [`NQSDK1002`](../reference/diagnostics.md#nqsdk1002) | Warning | 显式引用了低于宿主次版本的共享程序集。运行时仍会绑定到宿主的高次版本，建议删掉显式降级引用。 |

不在共享清单里的 NuGet 包都会打进 `.noqaro-ext` 的 `lib/` 目录，由扩展自己的 `PluginLoadContext` 独立加载。不同扩展依赖同一个库的不同主版本也不会冲突。

## 生效时机

在桌面 UI 场景里，Avalonia 视觉树、编译期 XAML 静态元数据和原生句柄会长期持有类型引用，可回收上下文（collectible ALC）只要残留一个委托就无法卸载。因此 Noqaro 采用启动期一次性激活、运行期冻结的非可回收模型，各项变更的生效时机如下：

| 操作 | 生效时机 |
| :--- | :--- |
| 安装 `.noqaro-ext`、加载本地开发文件夹（Dev-Link）或替换已有版本 | 立即校验清单并解压到独立版本目录，下次启动应用时激活 |
| 启用、禁用或卸载扩展 | 记录目标状态（重启前可以随时撤销或再改），下次启动时生效；待清理的旧版本目录与数据会在加载程序集前统一删掉 |
| 重新编译已加载的本地开发扩展 | 宿主跑在影子副本上，构建输出目录没有 DLL 文件锁；下次启动应用时同步最新产物 |

## 依赖关系与激活顺序

不同扩展的 `PluginLoadContext` 始终彼此隔离，声明依赖不会合并或共享双方的程序集，跨扩展交互统一通过 [`IServiceBroker`](cross-extension-rpc.md) 完成。

宿主在启动期按 `[ExtensionDependency]` 声明的必需依赖关系计算拓扑顺序，并按以下规则激活与销毁扩展：

- **前置校验与阻断**：先静态校验清单格式、`NoqaroSdkRange` 与可选的 `RuntimeIdentifier`。任一必需依赖未安装、已停用、静态校验未通过、在启动期抛出异常，或必需依赖之间形成环路时，依赖方均不会加载。
- **确定性激活与逆序退出**：满足前置条件的扩展按依赖先后顺序依次激活（无依赖关系的扩展按内置优先及 `ExtensionId` 字典序排列）；轮到当前扩展激活时，其所有必需依赖的贡献项、`IServiceBroker` 服务及 `IHostedService.StartAsync` 均已就绪。应用退出时，宿主严格按激活的逆序停止后台服务并释放容器。
- **启动与停机时限**：`NoqaroExtension.Configure` 应仅做内存注册，避免同步磁盘或网络 I/O；单个扩展的启动初始化与退出清理均受宿主超时约束，长耗时后台任务应继承 `BackgroundService` 异步执行。
- **推荐关系解耦**：`[ExtensionRecommendation]` 仅用于展示搭配建议，不影响加载顺序。对于非核心依赖能力，优先声明 `[ExtensionRecommendation]` 并在运行期按需调用 `IServiceBroker.RentAsync` 处理服务未就绪分支，避免扩展间形成双向必需依赖。
