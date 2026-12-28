# MVVM

Noqaro 的界面采用 ViewModel-First 模式，按 `<TViewModel, TView>` 注册（槽位与生命周期见 [生命周期与依赖注入](lifecycle-and-di.md)），视图层复用宿主共享的 `CommunityToolkit.Mvvm` 与 `R3`。

## `CommunityToolkit.Mvvm` 与 `R3` 分工

- **视图属性与命令**：用 `ObservableObject`、`[ObservableProperty]` 和 `[RelayCommand]`，直接接入 `builder.Commands` 或视图局部命令。
- **跨组件状态与事件流**：服务、文档和上下文对外暴露 `ReadOnlyReactiveProperty<T>` 或 `Observable<T>`。ViewModel 订阅这些流后同步到绑定属性，或调用 `NotifyCanExecuteChanged()`，并在释放时统一取消订阅。

```csharp
public sealed partial class WorkspaceSummaryViewModel : ObservableObject, IViewTab
{
    private readonly CompositeDisposable _disposables = new();

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RefreshCommand))]
    public partial bool HasOpenWorkspace { get; private set; }

    [ObservableProperty]
    public partial int MountCount { get; private set; }

    public WorkspaceSummaryViewModel(IWorkspace workspace)
    {
        workspace.State.Subscribe(state =>
        {
            if (state is OpenWorkspace open)
            {
                HasOpenWorkspace = true;
                MountCount = open.Mounts.Length;
            }
            else
            {
                HasOpenWorkspace = false;
                MountCount = 0;
            }
        }).AddTo(_disposables);
    }

    [RelayCommand(CanExecute = nameof(HasOpenWorkspace))]
    private void Refresh() { }

    public ValueTask DisposeAsync()
    {
        _disposables.Dispose();
        return ValueTask.CompletedTask;
    }
}
```

## 约束与建议

- 禁用 `CommunityToolkit.Mvvm` 的 `Ioc.Default`，依赖通过构造函数注入。
- 建议 ViewModel 保持与 `Avalonia.Controls` / `Avalonia.VisualTree` 解耦；AXAML 本地化使用 `{sdk:Localize}`。
