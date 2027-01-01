# 更新日志

本项目的所有重要变更均记录在此文件中。

格式基于 [Keep a Changelog](https://keepachangelog.com/zh-CN/1.1.0/)，
版本号遵循 [语义化版本](https://semver.org/lang/zh-CN/)。

## [未发布]

### 变更

- 升级核心依赖：Avalonia（含 `Noqaro.Sdk` 宿主共享程序集）至 `12.2.2`、`Generator.Equals` 至 `5.0.0`、`Microsoft.Extensions.Compliance.Redaction` 至 `11.1.0`、`Microsoft.Windows.CsWin32` 至 `0.3.382`、`SvcSystems.UI.Terminal` 至 `2.3.8`。

## [0.2.3] - 2027-01-01

### 变更

- 优化应用退出时的停机顺序，确保扩展在打开的文档与核心服务关闭前按依赖逆序停用。
- 限制实时日志、通知历史与诊断列表的保留上限，控制长时间运行时的内存占用。

### 修复

- 修复关闭文档、视图标签页或工具窗口后部分对象未及时回收的问题。
- 修复切换工作区或退出应用时后台文件监听可能引发异常的问题。

## [0.2.2] - 2026-12-31

### 修复

- 修复 `IAccounts` 启动期并发刷新账户目录时可能误销毁单例 `IAccountProvider` 实例的问题。

## [0.2.1] - 2026-12-31

### 变更

- 从源码构建 `Noqaro.Resvg` 时支持通过 MSBuild 属性或环境变量覆写 `ResvgNativeUrl` 下载地址。
- 支持从命令行或系统文件管理器一次传入多个文件并在同一窗口全部打开。

### 修复

- 修复双击 `.noqaro-ext` 扩展包或点击 `noqaro://` 链接启动应用后，点击“立即重启”仍会重复弹出扩展安装对话框的问题。

## [0.2.0] - 2026-12-30

### 新增

- 为 `ToolWindowChrome`、`ViewTabHeader` 与 `IDocumentContext.SetTitle` 统一引入 `LocalizedText`（`union(LocalizationKey, string)`）。传入 `LocalizationKey` 时会在切换界面语言后自动重译，传入运行时 `string` 则按字面量原样显示：
  ```csharp
  // 切换界面语言时由宿主自动重译标题与悬浮提示
  viewTabContext.SetHeader(new ViewTabHeader(L10n.TabOverview, Tooltip: L10n.TabOverviewTip));
  documentContext.SetTitle(L10n.DocWelcomeTitle);

  // 运行时动态文本直接传入 string
  viewTabContext.SetHeader(new ViewTabHeader($"pwsh ({pid})"));
  ```
- `LocalizeExtension` 支持具名属性写法 `{sdk:Localize Key=...}`，并按 `AssemblyLoadContext` 自动回退解析，方便多程序集扩展在独立视图程序集中直接引用 `.ftl` 词条。
- `Noqaro.Jewel` 的 `DialogOptions` 新增 `YesButtonText` 与 `NoButtonText` 按钮文案配置。

### 变更

- **破坏性变更（`Noqaro.Sdk`）：** `LocalizationKey` 改为 `readonly record struct` 值类型（提供 `IsInitialized` 与 `TryCreate`），同时移除 `ILocalization` 上的裸 `string` 键重载，统一使用强类型 `LocalizationKey`：
  ```csharp
  // 变更前
  var text = loc["cmd-greet"];

  // 变更后
  var text = loc[L10n.CmdGreet]; // 或 loc.CmdGreet
  ```
- **破坏性变更（`Noqaro.Sdk`）：** 移除 `ToolWindowText`，统一替换为 `LocalizedText`。

### 修复

- 修复扩展注册的编辑器、设置页、工具窗口、视图标签、命令、账户提供方、知识库分组、密钥库提示及对话框/文件选择器来源标识跨作用域取词失败、直接显示原始键名的问题。
- 修复 `IAccounts.Catalog` 中 `AccountProviderState.DisplayName` 返回未翻译键名的问题，并在切换语言时自动刷新目录快照。
- 修复“设置”窗口打开状态下切换显示语言时，窗口标题栏与底部“关闭”按钮未同步更新的问题。
- 补齐未命名文档标签页标题（`未命名-N`）及“另存为”默认扩展名、工具窗口顶栏按钮提示、文件选择器常用位置与文件属性的本地化。
- 修复 `FluentArg(DateTime)` 在正偏移时区传入 `DateTime.MinValue` 时抛出 `ArgumentOutOfRangeException` 的问题。
- 修复 `Noqaro.Extensibility.Generators` 对仅含 `.attribute` 属性而无主值的 Fluent 词条误生成无效根属性的问题。

## [0.1.1] - 2026-12-29

### 新增

- `Noqaro.Jewel` 新增支持固定标签吸顶与拖拽排序的 `AdvancedTabStrip` / `AdvancedTabStripItem`（替代 `ClosableTabStrip`）。
- 新增独立的**文件关联**视图标签页，支持多维筛选、冲突裁决、自定义通配符规则与实时路径匹配测试。

### 变更

- 统一扩展声明关联与用户自定义规则的文件编辑器匹配优先级逻辑。

## [0.1.0] - 2026-12-28

### 新增

- **Noqaro Workbench** 与单包 **`Noqaro.Sdk`**（内置 `Noqaro.Extensibility`、`Noqaro.Jewel`、`Noqaro.Resvg`、`Noqaro.Text`、`Noqaro.Controls.Editor`、`Noqaro.Controls.Markdown`、`Noqaro.Extensibility.Generators` 及 MSBuild 打包任务）首个开源版本发布。

[未发布]: https://github.com/noqaro/noqaro/compare/v0.2.3...HEAD
[0.2.3]: https://github.com/noqaro/noqaro/compare/v0.2.2...v0.2.3
[0.2.2]: https://github.com/noqaro/noqaro/compare/v0.2.1...v0.2.2
[0.2.1]: https://github.com/noqaro/noqaro/compare/v0.2.0...v0.2.1
[0.2.0]: https://github.com/noqaro/noqaro/compare/v0.1.1...v0.2.0
[0.1.1]: https://github.com/noqaro/noqaro/compare/v0.1.0...v0.1.1
[0.1.0]: https://github.com/noqaro/noqaro/releases/tag/v0.1.0
