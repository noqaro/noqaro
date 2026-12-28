# Document 文档模型

在 Noqaro 里，文档被拆成职责分明的两半：

- **`IDocumentFormat<TContent>`** 跑在后台线程，负责无状态地把字节流读成 `TContent`，或把内容快照写回磁盘。
- **`IDocument<TContent>`** 跑在 UI 线程，和所有打开它的 `IEditorSession` 共享同一线程，可以直接同步读写状态。

文件监视、外部修改冲突检测、安全写盘以及崩溃草稿恢复都由宿主统一托管，扩展不需要自己实现这些基础设施。

```mermaid
flowchart LR
    subgraph Storage["VFS / 恢复区 (后台线程)"]
        Disk[("ResourceUri")]
        Draft[("恢复草稿区")]
        Format["IDocumentFormat&lt;TContent&gt;<br/>ReadAsync / WriteAsync"]
    end

    subgraph Live["文档作用域 (UI 线程)"]
        Doc["TDocument : IDocument&lt;TContent&gt;<br/>Version (ContentVersion)"]
    end

    subgraph Views["独立标签作用域 (UI 线程)"]
        Tab1["Tab 1: IEditorSession"]
        Tab2["Tab 2: IEditorSession"]
    end

    Disk <--> Format
    Format -- "InitialContent / Reload" --> Doc
    Doc -- "ExportContent()" --> Format
    Format -. "定期草稿" .-> Draft
    Doc <--> Tab1
    Doc <--> Tab2
```

## 生命周期与版本追踪

### 1. 打开与新建

打开已有文件时，宿主先在后台线程调用 `IDocumentFormat<TContent>.ReadAsync`；如果是新建 `untitled:` 文件，则调用 `ICreatableDocument<TContent>.CreateInitialContent`。内容就绪后，宿主在 UI 线程创建独立的 DI 作用域，把结果放进 `IDocumentContext<TContent>.InitialContent` 并注入 `TDocument` 构造函数。

### 2. 编辑与未保存状态

`TDocument` 在构造时用 `ContentVersion.Next()` 初始化 `Version`，之后每次内容变化都推进一次 `ContentVersion.Next()`。

如果文档支持撤销和重做，可以把历史 `ContentVersion` 一并存进撤销栈，在撤销或重做时原样恢复——只要退回上次保存点，未保存标记就会自动消除。对应的撤销/重做命令由编辑器在 `AddEditor(..., commands => ...)` 里按视图局部注册。

### 3. 保存与草稿恢复

保存时，宿主先等待所有已打开视图完成 `IFlushEdits.FlushPendingEditsAsync()`，再在 UI 线程同步调用 `ExportContent()` 取出快照并记下此刻的 `ContentVersion`，最后交由后台线程执行 `WriteAsync` 写盘。

如果写盘期间用户继续编辑、推进了 `Version`，未保存标记会继续保留，不会因为旧快照写盘完成而被误清。

### 4. 多视图共享

同一个 `ResourceUri` 并排打开多个编辑器标签时，每个 `IEditorSession` 都有独立的视图作用域，但构造函数注入的是同一个 `TDocument` 实例，视图之间通过 R3 属性或事件流保持同步。等该文件的最后一个标签关闭后，宿主再释放 `TDocument` 及其作用域。

## 可选文档角色

按需在 `TDocument` 上叠加以下接口即可开启对应能力：

| 接口 | 用途 |
| :--- | :--- |
| `ICreatableDocument<TContent>` | 声明 `static abstract CreateInitialContent(ResourceUri)`，支持通过“新建文件”创建空白的 `untitled:` 文档 |
| `IReloadableDocument<in TContent>` | 磁盘发生外部变更或用户手动重载时，在原实例上调用 `Reload(TContent)` 原地更新；未实现该接口时，宿主会新建 `TDocument` 与 `IEditorSession` 替换原标签并释放旧实例 |

## 外部冲突与恢复策略

| 本地是否有未保存修改 | 外部磁盘变更 | 宿主行为 |
| :---: | :--- | :--- |
| 否 | 外部修改 | 后台重新 `ReadAsync`，按 `IReloadableDocument` 原地更新或重建新实例 |
| 否 | 外部删除 | 自动关闭未修改的会话与标签页 |
| 是 | 外部修改 | 标记为 `ModifiedExternally`；默认 `SaveAsync`（`SaveConflictPolicy.Reject`）会拒绝写盘，交由用户选择重载、覆盖或另存为 |
| 是 | 外部删除 | 标记为 `DeletedExternally`；用户确认覆盖保存时，自动重建缺失的父目录再写盘 |
| 是 | 进程异常终止 | 后台会定期把未保存内容写入恢复区，下次启动时自动恢复草稿 |

完整实现步骤见 [自定义文档编辑器](../guides/custom-document-editors.md)。
