# URI 回调

扩展可通过宿主注册的 URI Scheme（如 `noqaro://`）接收外部浏览器 OAuth 回跳或命令行深链唤醒。整套机制由 `IUriCallbacks`（签发带时效令牌的回调地址）与 `IUriHandler`（接收验证通过后的回调）配合完成。

## 签发一次性令牌并处理回跳

1. 调用 `IUriCallbacks.Create` 生成已附带加密随机令牌的 `CallbackUri`，并将其作为 `redirect_uri` 传给外部浏览器或工具；
2. 注册 `IUriHandler` 接收宿主转发的 `UriCallbackContext`，通过 `TaskCompletionSource` 或 `Channel<T>` 唤醒等待方：

```csharp
public sealed class OAuthCallbackCoordinator
{
    private readonly Lock _gate = new();
    private readonly Dictionary<UriRouteToken, TaskCompletionSource<UriCallbackContext>> _pending = [];

    public async Task<UriCallbackContext> WaitForRedirectAsync(
        IUriCallbacks uriCallbacks,
        Action<Uri> openExternalBrowser,
        CancellationToken ct = default)
    {
        using var registration = uriCallbacks.Create(new UriCallbackOptions
        {
            RelativePath = "oauth/callback",
            TimeToLive = TimeSpan.FromMinutes(5),
            SingleUse = true
        });

        var tcs = new TaskCompletionSource<UriCallbackContext>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_gate)
            _pending[registration.Token] = tcs;

        try
        {
            openExternalBrowser(registration.CallbackUri);
            return await tcs.Task.WaitAsync(ct);
        }
        finally
        {
            lock (_gate)
                _pending.Remove(registration.Token);
        }
    }

    public void Complete(UriCallbackContext context)
    {
        TaskCompletionSource<UriCallbackContext>? tcs;
        lock (_gate)
            _pending.TryGetValue(context.Token, out tcs);

        tcs?.TrySetResult(context);
    }
}

public sealed class OAuthUriHandler(OAuthCallbackCoordinator coordinator) : IUriHandler
{
    public Task HandleUriAsync(UriCallbackContext context, CancellationToken ct = default)
    {
        coordinator.Complete(context);
        return Task.CompletedTask;
    }
}
```

在 `Configure(IExtensionApplicationBuilder builder)` 中注册协调器与处理器：

```csharp
builder.Services.AddSingleton<OAuthCallbackCoordinator>();
builder.AddUriHandler<OAuthUriHandler>();
```

## 安全边界

- 宿主不会向扩展开放无令牌的任意深链入口。没在 `IUriCallbacks` 登记、已过期或已用过的一次性令牌会在宿主边界被直接拦截，不会进到 `IUriHandler.HandleUriAsync`。
- `UriCallbackRegistration` 离开 `using` 作用域（或调用 `uriCallbacks.Revoke(registration.Token)`）后会立刻失效；`UriRouteToken.ToString()` 默认输出脱敏占位符，防止令牌误打进日志。

完整示例：`samples/05-MessagingAndWorkflows`。
