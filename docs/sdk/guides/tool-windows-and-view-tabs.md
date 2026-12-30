# 工具窗口与 ViewTab

Noqaro 视图按 `<TViewModel, TView>` 类型对注册。边栏工具窗口作为扩展单例常驻，中央视图标签（`ViewTab`）按每次打开的实例独立创建与销毁（完整调用时序见[生命周期与依赖注入](../concepts/lifecycle-and-di.md)）。

```mermaid
flowchart LR
    subgraph Tool["工具窗口 (IToolWindow / IContextualToolWindow)"]
        TShow["首次 Show"] --> TInit["InitializeAsync → 创建 TView"]
        TInit --> THide["Hide（仅折叠，保留实例与界面状态）"]
        THide --> TShowAgain["再次 Show（直接显示已有视图）"]
    end

    subgraph Tab["视图标签 (IViewTab)"]
        TOpen["OpenAsync(instanceKey)"] --> TMatch{"同 (Id, InstanceKey) 已打开?"}
        TMatch -- "是" --> TFocus["聚焦已有标签"]
        TMatch -- "否" --> TNew["创建新实例 → InitializeAsync → 创建 TView"]
        TNew --> TClose["关闭标签 → CanCloseAsync → DisposeAsync"]
    end
```

## 停靠工具窗口（`IToolWindow`）

注册左、右或底部边栏面板，ViewModel 实现 `IToolWindow`：

```csharp
builder.AddToolWindow<InspectorViewModel, InspectorView>("inspector", new ToolWindowOptions
{
    Title = L10n.TwInspector,
    Location = ToolWindowLocation.Right,
    Icon = IntellijIcons.General.Layout
});
```

命令或其他服务可通过 `IToolWindows` 切换工具窗口显隐或订阅打开状态：

```csharp
toolWindows.Show<InspectorViewModel>();
toolWindows.Hide<InspectorViewModel>();
ReadOnlyReactiveProperty<bool> isOpen = toolWindows.ObserveOpen<InspectorViewModel>();
```

### 顶栏与自身状态（`IToolWindowContext`）

需要配置副标题、内部子标签、右侧动作按钮、溢出菜单，或读取当前面板自身的打开状态时，在构造函数中注入 `IToolWindowContext`：

```csharp
public sealed class NotesToolViewModel : IToolWindow
{
    private readonly IToolWindowContext _context;
    private readonly ReactiveProperty<bool> _filterActive = new(false);

    public NotesToolViewModel(IToolWindowContext context)
    {
        _context = context;

        _context.Chrome.SetActions(
            ToolWindowAction.Toggle(L10n.TwActionFilter, _filterActive, IntellijIcons.General.Filter),
            ToolWindowAction.Command(L10n.TwActionClear, ClearNotes, IntellijIcons.General.Delete));

        _context.Chrome.SetOverflowActions(
            ToolWindowAction.Command(L10n.TwActionClear, ClearNotes, IntellijIcons.General.Delete));

        _context.Chrome.SetSubtitle("0 items");
    }

    private void ClearNotes() => _context.Chrome.ClearSubtitle();
}
```

`ToolWindowChrome` 的按钮标题、子标签和副标题，以及 `ViewTabHeader` 与 `IDocumentContext.SetTitle` 都接收 `LocalizedText`：传 `L10n.*` 本地化键时，用户切语言会自动重译；动态计数这类运行时文本直接传 `string` 就行。顶栏头部支持副标题（`SetSubtitle`）和内部标签栏（`SetTabs`）两种模式；用 `SetTabs` 且标签列表为空时，只要传了 `addTabAction`，新建按钮仍会显示在标题旁边。

## 上下文工具窗口（`IContextualToolWindow`）

右侧栏支持随当前活动上下文自动显隐的面板，比如只在某类编辑器处于前台时出现。ViewModel 实现 `IContextualToolWindow` 并公开 `IsAvailable`（在 UI 线程被订阅）；要定制顶栏按钮时，注入 `IContextualToolWindowContext`：

```csharp
builder.AddContextualToolWindow<TodoContextualViewModel, TodoContextualView>("todo-tools", new ContextualToolWindowOptions
{
    Title = L10n.TwContextual,
    Icon = IntellijIcons.General.Filter
});
```

## 视图标签（`IViewTab` 与 `IViewTabs`）

用于在中央标签区展示非文件视图，比如仪表盘、连接页或终端会话。按需注入 `IViewTabContext` 可以读取 `InstanceKey`、`IsActive`（是否处于前台选中态）和 `Closed` 取消令牌，也能动态修改标签标题图标，或调用 `Activate()` / `CloseAsync()`：

```csharp
public sealed class DashboardViewModel : IViewTab, IInitialize, IGuardClose
{
    private readonly IViewTabContext _context;

    public bool HasPendingChanges { get; set; }

    public DashboardViewModel(IViewTabContext context)
    {
        _context = context;
        if (!string.IsNullOrEmpty(context.InstanceKey))
            context.SetHeader(new ViewTabHeader($"Dashboard ({context.InstanceKey})"));
    }

    public async Task InitializeAsync(CancellationToken cancellationToken)
    {
        await Task.Delay(10, cancellationToken);
    }

    public Task<bool> CanCloseAsync() =>
        Task.FromResult(!HasPendingChanges);

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
```

外部通过 `IViewTabs` 打开、关闭或观察标签页：

```csharp
await viewTabs.OpenAsync<DashboardViewModel>(instanceKey);
ReadOnlyReactiveProperty<bool> isTabOpen = viewTabs.ObserveOpen<DashboardViewModel>(instanceKey);
```

相同的 `instanceKey`（默认 `""`）只会打开一个标签，重复调用时直接聚焦已有标签；传不同的 `instanceKey`（比如 `"prod"` 和 `"staging"`）就能并排打开多个独立实例。命令或工具窗口如果想拿到本扩展当前处于前台的 `IViewTab` 实例，订阅 `viewTabs.Active` 并匹配 `LocalActiveViewTab` 即可。

## 视图局部命令

`AddToolWindow`、`AddContextualToolWindow` 和 `AddViewTab` 都支持传入可选的 `commands` 配置分支，把当前 ViewModel 上的 `ICommand` 属性注册为只在该视图聚焦时生效的局部命令（可以放心地和其他视图共用快捷键）。完整用法见 [UI 命令与作用域树](commands.md)。

完整示例：`samples/02-WorkbenchViews`、`samples/03-CustomDocumentEditor`。
