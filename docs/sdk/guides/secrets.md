# 密钥存储 (`ISecrets`)

`ISecrets` 为每个扩展提供按 `ExtensionId` 隔离的本地加密凭据存储，底层由用户主密码保护的密钥库统一管理。

## 读写与提示录入

扩展不用在启动时预声明密钥，直接注入 `ISecrets` 并使用本地键名 `SecretKey` 就行。密钥按扩展隔离，无法读取其他扩展保存的凭据：

```csharp
public static readonly SecretKey ApiToken = new("api-token");

// 1. 通过扩展自有 UI 收集后直接写入，或调用宿主标准弹窗提示用户输入：
var prompt = await secrets.PromptAndStoreAsync(
    ApiToken,
    new SecretPromptRequest
    {
        Title = "API 令牌",
        Description = "请输入用于访问远程服务的 API 令牌。"
    },
    new SecretOptions { DisplayName = "API 令牌" },
    cancellationToken: ct);

// 2. 读取密钥（默认 Interactive：若密钥库处于锁定状态则拉起解锁对话框）
var read = await secrets.GetAsync(ApiToken, SecretAccessMode.Interactive, ct);
switch (read)
{
    case SecretValue value:
        // 使用 value.Plaintext
        break;
    case SecretNotFound:
        // 尚未配置
        break;
    case SecretVaultLocked:
        // 用户取消解锁，或 Silent 模式下密钥库已锁定
        break;
}
```

## 访问模式与状态监听

| 成员 | 说明 |
| :--- | :--- |
| `ISecrets.State` | `ReadOnlyReactiveProperty<SecretVaultState>`，反映密钥库当前状态（`Uninitialized` / `Locked` / `Unlocked`） |
| `SecretAccessMode.Interactive` | 密钥库锁定时自动拉起解锁对话框（并发请求自动合并为单次弹窗） |
| `SecretAccessMode.Silent` | 永不弹窗；密钥库锁定时直接返回 `SecretVaultLocked`，适合后台轮询或启动检查 |
| `GetMetadataAsync` / `ListAsync` | 仅读取密钥名称与更新时间等元数据，不解密明文值 |

> 密钥库采用延迟初始化：首次写入密钥前处于 `Uninitialized` 状态，此时所有读取操作直接返回 `SecretNotFound` 或空列表，不会打断用户。

完整示例：`samples/04-WorkspaceVfsAndSecrets`。
