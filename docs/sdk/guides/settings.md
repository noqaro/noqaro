# 设置

用户配置存储（`settings.json`）和设置界面（`AddSettingsPage`）是分开的：只有调用了 `AddSettingsPage` 的扩展才会出现在设置导航树里。不需要用户查看或修改的运行态数据，建议存进 `IExtensionStorage.Data`。

## 方式一：强类型 `IWritableOptions<TOptions>`（推荐）

```csharp
public sealed class MyOptions
{
    public string DefaultNote { get; set; } = "Hello";
    public bool ShowTimestamps { get; set; } = true;
}

builder
    .AddSettingsOptions<MyOptions>("options")
    .ValidateDataAnnotations();
```

在服务或设置页 ViewModel 中注入 `IWritableOptions<TOptions>`（只读场景可注入 `IOptionsMonitor<TOptions>`）：

```csharp
await options.UpdateAsync(o => o.ShowTimestamps = false, ct);
```

## 方式二：单个 `Setting<T>` 键

```csharp
public static readonly Setting<bool> AutoSync = new(new SettingId("acme.ext/auto-sync"), defaultValue: true);

builder.AddSetting(AutoSync);
```

通过 `ISettings` 读写或观察变更：

```csharp
bool enabled = settings.Get(AutoSync);
await settings.SetAsync(AutoSync, false, ct);
ReadOnlyReactiveProperty<bool> live = settings.Observe(AutoSync);
```

## 设置页 UI（`ISettingsPage`）

设置页 ViewModel 实现 `ISettingsPage`。用户每次在左侧树选中该页时创建新实例，切换到其他设置页或关闭设置窗口时释放：

```csharp
builder.AddSettingsPage<GeneralSettingsViewModel, GeneralSettingsView>("general", new SettingsPageOptions
{
    Title = L10n.SettingsPageTitle,
    Description = L10n.SettingsPageDescription
});
```

进入页面时如果要异步读取密钥库或账户状态，可以实现 `IInitialize`（切走页面时会自动取消）。带有“保存”按钮的表单页可以实现 `IGuardClose`，用户还没保存就切页或关窗口时，就能弹窗确认：

```csharp
public sealed class GeneralSettingsViewModel(
    ISettingsPageContext context,
    ISecrets secrets,
    IDialogs dialogs) : ISettingsPage, IInitialize, IGuardClose
{
    public SettingsPageId PageId => context.Id;
    public bool HasApiToken { get; private set; }
    public bool HasUnsavedDraft { get; set; }

    public async Task InitializeAsync(CancellationToken cancellationToken)
    {
        var listResult = await secrets.ListAsync(cancellationToken: cancellationToken);
        HasApiToken = listResult is SecretsListed(var items) && items.Length > 0;
    }

    public async Task<bool> CanCloseAsync() =>
        !HasUnsavedDraft || await dialogs.ConfirmAsync("放弃未保存的设置修改？", "未保存修改");
}

public sealed class GeneralSettingsView : UserControl;
```

完整示例：`samples/02-WorkbenchViews`。
