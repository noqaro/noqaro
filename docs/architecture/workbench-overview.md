# Workbench 架构总览

![Noqaro 模块分层](assets/module-layers.svg)

## 模块边界与发包范围

| 层级 | 项目 | 发包 |
| :--- | :--- | :---: |
| 扩展 SDK | `Noqaro.Sdk`、`Noqaro.Extensibility`、`Noqaro.Extensibility.Generators`、`Noqaro.Extensibility.Build` | 是 |
| 工作台运行时 | `Noqaro.Workbench` | 否 |
| 桌面外壳 | `Noqaro.App` | 否 |
| 独立引擎与控件 | `Noqaro.Text`、`Noqaro.Controls.Editor`、`Noqaro.Controls.Editor.TreeSitter`、`Noqaro.Controls.Markdown`、`Noqaro.Jewel`、`Noqaro.Jewel.Fonts`、`Noqaro.Resvg`、`Noqaro.Resvg.Avalonia` | 是 |
| 内部组件与生成器 | `Noqaro.Jewel.TreeDataGrid`、`Noqaro.Identifiers.Generators` | 否 |

`ArchitectureGuardTests` 在每次测试运行时强制校验以下约束：
- 宿主依赖方向固定为 `Noqaro.Extensibility` ← `Noqaro.Workbench` ← `Noqaro.App`；
- 独立引擎与控件项目不引用 `Noqaro.Extensibility` 或 `Noqaro.Workbench`；
- 生产项目之间不使用 `InternalsVisibleTo`；
- `*ViewModel*.cs` 不引用 `Avalonia.Controls` 或 `Avalonia.VisualTree`（设计器/视图桥接除外）。

## 运行时结构

`Noqaro.Workbench` 的内置功能按特性目录组织在 `src/Noqaro.Workbench/Features/` 下（`Workspace`、`Documents`、`TextEditor`、`CommandPalette`、`Terminal`、`Extensions`、`Knowledge`、`Logging`、`Settings`、`Accounts`、`Secrets`、`Privacy`、`Activation`、`Diagnostics`）。这些功能通过内置的 `WorkbenchExtension` 注册，与外部扩展走同一套贡献点流程。

核心领域状态采用不可变快照和纯规约函数 `(State, Intent) -> Transition<TState, TEffect>`。`StateStore<T>` 在 `Lock` 内计算新状态，随后在锁外按先进先出顺序通知观察者；高频状态经由 `IUiDispatcher` 合并后再投递到 Avalonia UI 线程。

进程启动时，`WorkbenchLauncher.Run` 先通过 `SingleInstanceActivationBridge` 抢占单实例锁。如果已有主实例在运行，当前进程会把命令行路径或 `noqaro://` URI 转发过去并立即退出；否则显示启动窗口，同时在后台构建 `WorkbenchRuntimeHost` 以及各已启用扩展的 `PluginLoadContext`。
