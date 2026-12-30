# 本地化

`Noqaro.Sdk` 内置 `Noqaro.Extensibility.Generators` 源生成器，编译期扫描项目下的 `Locales/en.ftl` 生成强类型 `L10n` 键与 `ILocalization` 扩展成员。

## 1. 编写 Fluent 资源文件

将基准英文文件放在 `Locales/en.ftl`（其他语言如 `Locales/zh-Hans.ftl` 按需并列放置）：

```ftl
ext-name = Hello Workbench
cmd-greet = Say Hello
greet-user = Hello, { $user }! Invoked { $count } times.
```

## 2. 在不同位置引用生成键

源生成器在当前扩展的根命名空间下生成 `internal static class L10n`，同时为 `ILocalization` 生成同名的强类型属性（无参词条）与格式化方法（含 `{ $var }` 占位符的词条）：

| 场景 | 要求类型 | 生成写法 |
| :--- | :--- | :--- |
| `[Extension(...)]` 特性参数 | 编译期 `string` 常量 | `L10n.Keys.ExtName` |
| `CommandOptions` / `ToolWindowOptions` 等注册项 | `LocalizationKey` | `L10n.CmdGreet` |
| `ToolWindowChrome` / `ViewTabHeader` / `IDocumentContext.SetTitle` 动态标题 | `LocalizedText`（`LocalizationKey` 或 `string`） | `L10n.CmdGreet`（自动随语言切换重译）或运行时 `string` |
| 运行时无参取词 | `string` | `loc.ExtName`（或 `loc[L10n.ExtName]`） |
| 运行时带参格式化 | `string` | `loc.GreetUser(user, count)` |
| AXAML 控件属性动态绑定 | `MarkupExtension` | `{sdk:Localize cmd-greet}`（或 `{sdk:Localize Key=cmd-greet}`） |

> 若修改了 `en.ftl` 中的变量占位符名称或删除了某个键，旧代码中的 `loc.GreetUser(...)` 或 `L10n.CmdGreet` 会在编译期直接报错（`CS0117` / `CS1061`），不会留到运行时才回退成原始键名。

## 语言切换与回退链

- 每个扩展有独立的 `ILocalization` 作用域，词条键名不会和宿主或其他扩展冲突。
- 用户在设置里切换界面语言时，`ILocalization.Culture`（`ReadOnlyReactiveProperty<CultureInfo>`）会立刻推送新区域。AXAML 里的 `{sdk:Localize ...}` 以及传入 `LocalizationKey` 分支的 `LocalizedText`（工具窗口动作/副标题、视图标签页 `ViewTabHeader`、文档自定义标题 `SetTitle`）会自动重译刷新；带参格式化文本可以订阅 `loc.Culture` 重新计算。
- 缺少译文时按 BCP-47 链逐级回退，例如 `zh-TW` → `zh-Hant` → `zh-Hans` → `en`。

完整示例：`samples/01-HelloWorkbench`。
