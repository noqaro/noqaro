# 响应式与并发

## 响应式原语

Noqaro 统一基于 **R3** 表达状态与事件流：

| 需求 | 类型 |
| :--- | :--- |
| 持有当前值且可观察变更的状态 | `ReadOnlyReactiveProperty<T>` |
| 推模式事件流 | `Observable<T>` |
| 拉模式异步数据流 | `IAsyncEnumerable<T>` |

所有订阅应归集到 `CompositeDisposable` / `DisposableBag`，并在 `DisposeAsync()` 或 `IHostedService.StopAsync` 中释放。

## 线程约束

- **UI 线程**：Avalonia 控件、视图绑定属性更新与 `IContextualToolWindow` 回调均在 UI 线程执行；后台线程切回 UI 使用 `Dispatcher.UIThread`。
- **UI 命令**：`ICommand.CanExecute` 必须快速且非阻塞；耗时异步操作使用 `[RelayCommand]` 异步方法（`IAsyncRelayCommand`）。
- **后台任务**：常驻后台任务通过 `IHostedService` 管理生命周期。
