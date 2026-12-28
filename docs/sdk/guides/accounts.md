# 账户

扩展既可以通过 `IAccounts` 请求其他扩展提供的登录会话，也可以实现 `IAccountProvider` 向工作台贡献新的账户体系。

## 消费账户会话（`IAccounts`）

```csharp
var result = await accounts.GetSessionAsync(
    new AccountProviderId("acme.auth/cloud"),
    new AccountSessionOptions
    {
        Scopes = ["read:repo"],
        Mode = AccountSessionMode.Interactive,
        Reason = "同步远端仓库配置"
    },
    ct);

switch (result)
{
    case AccountSessionAcquired acquired:
        string accessToken = acquired.Session.AccessToken;
        break;
    case AccountSignInRequired:
        // Mode 为 Silent 且用户尚未登录
        break;
    case AccountSignInCanceled or AccountAccessDenied:
        // 用户取消登录或拒绝授予当前扩展访问权限
        break;
}
```

- 默认模式是 `AccountSessionMode.Silent`，在启动或后台同步时不会弹出登录和授权框。只有在用户主动触发命令时才用 `Interactive`；需要强制刷新凭据时用 `ForceNew`。
- 扩展 A 首次以 `Interactive` 请求扩展 B 的账户会话时，宿主会弹窗征求用户同意并记住授权。用户随时可以在 **设置 → 账户** 里撤销。

## 实现账户提供程序（`IAccountProvider`）

`AccountInfo` 只放用户名、邮箱、头像这类公开展示信息，不要在里面夹带令牌。真正的 `AccessToken` 应当只在 `GetSessionAsync` 返回的 `AccountSession` 里按需签发，刷新令牌建议存进 `ISecrets`：

```csharp
builder.AddAccountProvider<CloudAccountProvider>("cloud", new AccountProviderOptions
{
    DisplayName = L10n.AccountCloud,
    SupportsMultipleAccounts = true
});
```

`IAccountProvider.GetAccountsAsync` 由宿主在刷新账户菜单时调用，当前无已登录账户时直接返回空数组 `[]`，不得在其中弹出交互式登录流程。

完整示例：`samples/04-WorkspaceVfsAndSecrets`。
