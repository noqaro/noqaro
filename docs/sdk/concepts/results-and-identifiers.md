# 结果模型与强类型标识符

## 多分支结果建模

对于预期内的业务分支，Noqaro 用 C# `union` 建模，而不是抛异常或返回 `(bool, string?)` 元组：

| 场景 | 约定 | 示例 |
| :--- | :--- | :--- |
| 多分支预期结果 | `union` | `AccountSessionResult`、`MountStatus`、`FilePickResult`、`ServiceRentResult<T>` |
| 有或无 | `T?` / `Try*` | `TryGet*`、可空返回值 |
| 契约违反 / 编程错误 | 标准 .NET 异常 | `ArgumentNullException`、`InvalidOperationException` |

调用方通过 `switch` 穷举处理所有分支：

```csharp
var result = await secrets.GetAsync(ApiTokenKey, SecretAccessMode.Interactive, ct);
var token = result switch
{
    SecretValue v => v.Plaintext,
    SecretNotFound => null,
    SecretVaultLocked => null
};
```

## 强类型标识符

所有标识符均为值类型 `record struct`，内置格式校验与类型隔离，避免不同种类的 ID 混用：

| 类别 | 格式 | 示例 |
| :--- | :--- | :--- |
| 限定标识符 | `<owner>/<local-name>` | `CommandId`、`ToolWindowId`、`ViewTabId`、`SettingId`、`EditorId`、`DocumentModelId` |
| 扩展内局部键 | `<local-name>` | `SecretKey`（编译期按扩展隔离，不带 `<owner>/` 前缀） |
| 扩展标识符 | 点分小写段 | `ExtensionId`（如 `acme.hello`） |
| 实例标识符 | `<prefix>_<crockford-base32>` | `DocumentId`、`WorkspaceId`、`MountId`、`NotificationId` |

通过 `IExtensionApplicationBuilder` 注册贡献点时只需传入 `localName`（如 `"greet"`），宿主会自动补全当前扩展前缀（`"acme.hello/greet"`）。
