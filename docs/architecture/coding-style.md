# 代码风格与工程约定

面向 Noqaro 核心贡献者与扩展开发者的 .NET 11 / C# 14 工程约定。

## 1. 错误与结果建模

| 场景 | 推荐写法 | 避免 |
| :--- | :--- | :--- |
| 多分支预期结果 | `union`（`public union SaveResult(Saved, Conflict, Denied);`） | 用异常控制正常业务流；返回 `(bool Ok, string? Error)` 元组 |
| 有或无 | `T?` 或 `bool Try*(..., out T value)` | 公开 API 返回 `-1`、`""` 等魔数哨兵 |
| 契约违反 / 编程错误 | 标准异常（`ArgumentNullException.ThrowIfNull`、`InvalidOperationException`） | 发明冗长的自定义异常继承体系 |

## 2. 可空性与校验边界

- 全项目开启 `<Nullable>enable</Nullable>`。
- **仅在外部/公开边界校验空值**（公开构造函数、公开 API 入口、反序列化、平台互操作）。
- 内部方法充分信任非空契约，不堆砌冗余判空。

## 3. 并发与响应式

| 需求 | 选用 | 避免 |
| :--- | :--- | :--- |
| 持有当前值的状态 | `ReadOnlyReactiveProperty<T>`（R3） | 手写 `event EventHandler` |
| 推模式事件流 | `Observable<T>`（R3） | 业务层原生 C# `event` |
| 拉模式异步批量流 | `IAsyncEnumerable<T>` | 无界缓冲进 `List<T>` |
| 同步互斥 | `System.Threading.Lock` | `object _lock = new()` |
| 异步串行互斥 | `SemaphoreSlim(1, 1)` 或 `SerialQueue` | `.Wait()` / `.Result` 同步阻塞 |
| 生产者-消费者 | `Channel<T>` / `ActorMailbox<T>` | 手写锁 + `Queue<T>` 轮询 |
| 后台任务 | 显式异常观测（`ObserveBackground`）或 `IHostedService` | 孤儿 `_ = Task.Run(...)` |

## 4. 依赖注入、MVVM 与资源释放

- 所有 DI 容器开启 `ValidateOnBuild = true` 与 `ValidateScopes = true`。
- 坚持构造函数注入：禁用 Service Locator（含 `CommunityToolkit.Mvvm` 的 `Ioc.Default`），禁止 `Attach*` / `Initialize*` 两阶段初始化。
- ViewModel 与 UI 命令统一使用宿主共享的 `CommunityToolkit.Mvvm`（`ObservableObject`、`[ObservableProperty]`、`[RelayCommand]`）配合 AXAML。
- 测试覆盖服务注册使用 `services.Replace(...)`。
- 禁止为 `IAsyncDisposable` 接口添加默认空实现（DIM），要求实现方显式实现 `DisposeAsync()`。

## 5. 注释与对外文本

- **注释只解释 *为什么*，不复述 *是什么***：记录非显而易见的不变量、并发顺序约束或平台/DPI 陷阱；删除复述签名的注释。
- **公开文本不暴露内部实现**：XML Doc、NuGet `<Description>` 与用户文案不出现内部术语（如 `ALC`、DI 作用域、底层第三方库名或历史迁移描述）。
- **代码里不留排期与待办**：开放事项进工单系统，不写 `TODO` 或分期编号。

## 6. 极简与测试

- 立即删除死代码、单实现空壳接口与历史兼容层。
- 优先复用 .NET BCL 与成熟类库（`NuGet.Versioning`、`Microsoft.Extensions.Options`、`Zio`）。
- 测试聚焦核心不变量（结合 `CsCheck` 属性测试）、架构守门测试、跨 ALC RPC 与关键端到端流程。
