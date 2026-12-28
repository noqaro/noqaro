# 生命周期与依赖注入

每个扩展拥有独立的 `ServiceProvider` 容器。扩展在 `NoqaroExtension.Configure(IExtensionApplicationBuilder)` 中完成服务与贡献点注册，容器构建时固定启用 `ValidateOnBuild = true` 与 `ValidateScopes = true`。

## 视图与服务的作用域

| 贡献类型 | 核心接口 | 可选注入上下文 | 实例存活期 |
| :--- | :--- | :--- | :--- |
| 常驻服务 / 全局命令 | `IHostedService`、`builder.Commands` 命令类 | — | 扩展激活至应用退出（Singleton） |
| 工具窗口 | `IToolWindow` | `IToolWindowContext` | 扩展激活至应用退出（Singleton） |
| 上下文工具窗口 | `IContextualToolWindow` | `IContextualToolWindowContext` | 扩展激活至应用退出（Singleton） |
| 文档 | `IDocument<TContent>` | `IDocumentContext<TContent>` | 单个资源打开至所有关联视图关闭（Scoped） |
| 视图标签页 | `IViewTab` | `IViewTabContext` | 单个标签页打开至关闭（Scoped） |
| 文档编辑器 | `IEditorSession` | `IEditorContext` + `TDocument` | 单个编辑器标签打开至关闭（Scoped） |
| 设置页 | `ISettingsPage` | `ISettingsPageContext` | 进入该设置页至切走或关闭窗口（Scoped） |

`IDocument<TContent>`、`IViewTab`、`IEditorSession` 和 `ISettingsPage` 都由宿主按槽位在独立 DI 作用域里实例化，不要把它们手动注册进 `builder.Services`（无状态的 `IDocumentFormat<TContent>` 会由 `AddDocument` 自动注册）。`IToolWindow` 和 `IContextualToolWindow` 会由 `AddToolWindow` / `AddContextualToolWindow` 自动注册为单例，同一个扩展里的命令可以直接注入它们。

单例服务（比如全局命令类或 `IToolWindow`）不能在构造函数里注入 Scoped 视图或上下文，否则启动时的 `ValidateScopes` 会直接报错。视图专属命令应该直接通过 `AddEditor` 或 `AddViewTab` 的 `commands` 参数挂到对应会话实例上；全局服务如果需要读取当前焦点编辑器或视图标签，注入单例 `IEditors`（读 `editors.Active`）或 `IViewTabs`（读 `viewTabs.Active`）即可。

常驻后台任务统一实现 `IHostedService`（或继承 `BackgroundService`），通过 `builder.Services.AddHostedService<T>()` 注册。注意区分两个取消令牌：`BackgroundService.StoppingToken` 在应用退出时触发，`IViewContext.Closed` 在单个页面关闭时触发。

---

## 视图调用顺序（`.ctor`、`IInitialize`、`IGuardClose`、`DisposeAsync`）

所有视图均在 UI 线程按以下顺序经历创建、交互与销毁，可按需实现 `IInitialize`（异步加载首屏数据）与 `IGuardClose`（拦截关闭）：

```mermaid
flowchart TD
    Start["打开页面（标签页 / 设置页 / 首次展开工具窗口）"] --> Ctor["1. new TViewModel(...)<br/>按需注入对应 I*Context"]
    Ctor --> HasInit{"实现 IInitialize?"}

    HasInit -- "否" --> ViewCtor["3. new TView()<br/>绑定 DataContext 并显示界面"]
    HasInit -- "是" --> Init["2. InitializeAsync(cancellationToken)<br/>等待完成期间界面显示加载动画"]

    Init -- "完成" --> ViewCtor
    Init -- "加载中途被关闭" --> CancelEarly["取消 context.Closed<br/>等待 InitializeAsync 结束后直接释放 ViewModel"]
    Init -- "抛出异常" --> ErrorView["记录日志并显示错误状态"]

    ViewCtor --> Active["4. 交互期"]
    Active --> TryClose["请求关闭（关标签 / 切设置页 / 退出主窗口）"]

    TryClose --> HasGuard{"实现 IGuardClose?"}
    HasGuard -- "是" --> Guard["5. CanCloseAsync()"]
    Guard -- "false" --> Active
    Guard -- "true" --> Close["6. 取消 context.Closed<br/>释放 View 与 ViewModel (DisposeAsync / Dispose)"]
    HasGuard -- "否" --> Close
```

- `.ctor` 保持同步轻量，不要在构造函数里启动不受控的后台任务。
- `IInitialize.InitializeAsync` 传入的取消令牌就是 `context.Closed`，在 `TView` 实例化前只跑一次。如果加载到一半页面被关掉，宿主会取消这个令牌，等 `InitializeAsync` 返回后直接释放 ViewModel，不再创建 `TView`。工具窗口折叠（`Hide`）后再展开会复用已有视图，不会重跑 `InitializeAsync`。
- 实现了 `IFlushEdits` 的 `IEditorSession`，宿主会在保存、重载或关闭检查前，先在 UI 线程调用 `FlushPendingEditsAsync()`。
- `IGuardClose.CanCloseAsync()` 返回 `false` 时会取消关闭，且不触发 `context.Closed`。工具窗口只在退出主窗口时检查 `IGuardClose`。
- 关闭确认后，宿主按顺序执行：取消 `context.Closed` → 释放视图 → 调用 `DisposeAsync()` → 销毁当前 DI 作用域。

```csharp
public sealed class ClusterSessionViewModel : IViewTab, IInitialize, IGuardClose
{
    private readonly IViewTabContext _context;
    private readonly IDialogs _dialogs;

    public bool HasUnsavedQuery { get; set; }

    public ClusterSessionViewModel(IViewTabContext context, IDialogs dialogs)
    {
        _context = context;
        _dialogs = dialogs;
        _context.SetHeader(new ViewTabHeader($"Cluster · {context.InstanceKey}"));
    }

    public async Task InitializeAsync(CancellationToken cancellationToken)
    {
        await Task.Delay(50, cancellationToken);
    }

    public async Task<bool> CanCloseAsync() =>
        !HasUnsavedQuery || await _dialogs.ConfirmAsync("放弃未保存的查询草稿？", "关闭确认");

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
```
