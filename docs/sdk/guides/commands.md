# UI 命令与作用域树

UI 命令基于标准的 `System.Windows.Input.ICommand`（由 SDK 内置共享的 `CommunityToolkit.Mvvm` `[RelayCommand]` 生成），自动接入命令面板、菜单栏与快捷键系统。

## 1. 全局工作台命令（`builder.Commands`）

全局命令在任意焦点下均可触发，命令持有类由宿主在扩展容器内自动注册为单例：

```csharp
builder.Commands.Add<HelloCommands>(commands => commands
    .Add("greet", c => c.GreetCommand, new CommandOptions
    {
        Title = L10n.CmdGreet,
        Description = L10n.CmdGreetDescription,
        KeyBindings = ["Ctrl+Shift+H"],
        Icon = IntellijIcons.General.RunAnything
    }));
```

```csharp
public sealed partial class HelloCommands(ILocalization loc, INotifications notifications)
{
    public bool IsReady => true;

    [RelayCommand(CanExecute = nameof(IsReady))]
    public Task GreetAsync(CancellationToken ct)
    {
        notifications.Post(loc.CmdGreet, "Hello!");
        return Task.CompletedTask;
    }
}
```

## 2. 视图局部命令（`AddEditor` / `AddViewTab` / `AddToolWindow` / `AddContextualToolWindow`）

仅在特定编辑器、视图标签或工具窗口处于活跃聚焦状态时生效的命令，通过对应注册方法的 `commands` 分支直接绑定到当前视图实例的 `ICommand` 属性：

```csharp
public sealed partial class TodoBoardSession : IEditorSession
{
    [RelayCommand]
    public void ClearCompleted() { }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

public sealed class TodoBoardView : UserControl;
```

```csharp
builder
    .AddDocument<TodoDocument, TodoDocumentFormat, string>("todo", new DocumentOptions
    {
        DisplayName = L10n.DocTodo
    })
    .AddEditor<TodoBoardSession, TodoBoardView>(
        "board",
        new EditorOptions { DisplayName = L10n.EditorBoard },
        commands => commands.Add("clear-completed", s => s.ClearCompletedCommand, new CommandOptions
        {
            Title = L10n.TwActionClear,
            KeyBindings = ["Ctrl+D"]
        }));
```

```csharp
public sealed class TodoDocumentFormat : IDocumentFormat<string>
{
    public Task<DocumentReadResult<string>> ReadAsync(ResourceUri resource, Stream input, CancellationToken ct = default) =>
        Task.FromResult<DocumentReadResult<string>>(new DocumentRead<string>(string.Empty));

    public Task WriteAsync(string content, ResourceUri destination, Stream output, CancellationToken ct = default) =>
        Task.CompletedTask;
}

public sealed class TodoDocument : IDocument<string>
{
    public ReadOnlyReactiveProperty<ContentVersion> Version { get; } = new ReactiveProperty<ContentVersion>(ContentVersion.Next());
    public string ExportContent() => string.Empty;
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
```

## 约束与行为

- 命令方法仅允许无参或接收单个 `CancellationToken`，禁止注册带参 `IRelayCommand<T>`。
- 命令与 ViewModel 复用宿主共享的 `CommunityToolkit.Mvvm`，依赖通过构造函数注入、状态通过 R3 共享，禁用 `Ioc.Default`。
- 调用 `SomeCommand.NotifyCanExecuteChanged()`（或配合 `[NotifyCanExecuteChangedFor]`）可实时刷新菜单与命令面板状态。
- 不同编辑器、ViewTab 或工具窗口可绑定相同默认快捷键（如各自的 `Ctrl+Z` / `Ctrl+D`），焦点位于该视图时优先于全局快捷键生效；非活跃视图的局部命令在命令面板中自动隐藏。
- 跨扩展的程序化服务调用应使用 [`IServiceBroker`](service-broker.md)。

完整示例：`samples/01-HelloWorkbench`、`samples/03-CustomDocumentEditor`。
