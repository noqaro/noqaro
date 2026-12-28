# 对话框与通知

## 通知中心（`INotifications`）

注入 `INotifications` 发送时间线通知、可交互询问或实时进度任务：

```csharp
// 1. 时间线通知
notifications.Post("同步完成", "已索引 42 个文件。", NotificationSeverity.Information);

// 2. 带操作按钮的交互式询问
var ask = await notifications.AskAsync(
    "重新加载工作区？",
    [new NotificationChoice("reload", "重新加载", isPrimary: true)],
    message: "磁盘上的配置已变更。",
    cancellationToken: ct);

if (ask is NotificationChosen { ChoiceId: "reload" })
{
    // 执行重新加载
}

// 3. 实时进度句柄（Dispose 时若未显式结束会自动收尾）
using var live = notifications.Track("索引中");
live.Report("正在扫描文件...", progress: 0.5);
live.Complete("索引完成");
```

## 模态对话框（`IDialogs`）

扩展通过 `IDialogs` 打开的窗口会在标题栏右侧自动标注所属扩展名称：

| 方法 | 用途 |
| :--- | :--- |
| `ShowMessageAsync(...)` | 信息、警告或错误提示弹窗 |
| `ConfirmAsync(...)` | 确认/取消模态框 |
| `PromptAsync(title, placeholder, initialValue)` | 单行文本输入模态框（取消或留空时返回 `null`） |
| `ShowContentAsync(title, content)` | 承载扩展自定义 Jewel / Avalonia 视图的标准对话框 |
| `PickAsync<T>(...)` | 可搜索的 QuickPick 列表选择（返回 `QuickPickResult<T>`） |

完整示例：`samples/01-HelloWorkbench`、`samples/02-WorkbenchViews`。
