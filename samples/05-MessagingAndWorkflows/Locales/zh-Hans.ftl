ext-name = 05 Messaging & Async Workflows
ext-description = Topic 消息流、Blackboard 状态黑板、类型化 Channel Actor、实时进度通知、URI 回调与可观测性示例。

cmd-start-sync = Messaging Sample: 启动同步工作流
    .description = 启动带实时进度的同步任务，发布 Blackboard/Topic 更新并等待回调或自动完成。

cmd-inspect-status = Messaging Sample: 查看黑板状态
    .description = 读取发布在共享 Blackboard 上的当前工作流状态。

workflow-title = 同步工作流
workflow-preparing = 正在准备回调路由...
workflow-waiting = 等待回调（{ $uri }）...
workflow-already-running = 已有同步工作流正在运行。
workflow-completed = 同步 #{ $runId } 已完成（{ $detail }）。
workflow-canceled = 同步 #{ $runId } 已取消。
workflow-failed = 同步 #{ $runId } 失败：{ $reason }

status-title = Blackboard 状态
status-empty = 尚未发布任何同步状态。
status-entry = 版本 #{ $revision } — { $phase }（{ $detail }）
status-decode-failed = 解码 Blackboard 载荷失败：{ $reason }
