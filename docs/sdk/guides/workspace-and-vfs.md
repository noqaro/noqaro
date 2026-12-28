# 工作区与虚拟文件系统（VFS）

Noqaro 使用 **Zio**（`IFileSystemAsync`、`UPath`）统一抽象本地与虚拟文件系统，并通过 `ResourceUri`（`scheme:/path`）寻址资源；所有文件操作均为异步 API。

## 1. 观察当前工作区（`IWorkspace`）

工作台同一时刻至多打开一个工作区，`IWorkspace.State` 在 `NoWorkspace` 与 `OpenWorkspace` 之间切换：

```csharp
if (workspace.State.CurrentValue is OpenWorkspace open)
{
    foreach (var mount in open.Mounts)
    {
        if (mount.Status is MountReady ready)
        {
            // mount.Path：工作区逻辑挂载路径（如 /app）
            // ready.Root：底层资源根地址（ResourceUri），ready.IsReadOnly：是否只读
        }
    }
}
```

- `workspace.TryGetResource(workspacePath, out ResourceUri uri)` 与 `workspace.TryGetWorkspacePath(uri, out UPath workspacePath)` 按最长前缀双向映射已就绪的挂载点。
- 注入 `IFileSystemSearch` 并调用 `SearchAsync(new FileSearchQuery(root, query))`，可在遵循工作区排除规则的前提下检索文件与目录。

## 2. 扩展存储（`IExtensionStorage`）

全局存储（`IExtensionInfo.Storage`）与工作区级存储（`OpenWorkspace.Storage`）共用同一契约：

| 成员 | 说明 |
| :--- | :--- |
| `Data` / `DataUri` | 持久化数据目录（`Data` 以 `/` 为根）；工作区级数据只在永久删除已归档工作区时清除。 |
| `Cache` / `CacheUri` | 可重建缓存目录（`Cache` 以 `/` 为根）；宿主或用户随时可以清理。 |
| `IExtensionInfo.InstallUri` | 扩展安装目录的规范 `ResourceUri`（内置扩展为 `null`）。 |

需要把存储目录路径传给外部工具（如 CLI、LSP、SQLite）时，调用 `DataUri.TryToLocalPath(out var localDir)` 即可拿到本机路径。

## 3. 注册自定义 VFS

实现 `IFileSystemAsync` 并通过 `AddFileSystem` 注册自定义 Scheme（默认视为始终连接）：

```csharp
builder.AddFileSystem<CloudFileSystem>("cloud", new FileSystemOptions
{
    DisplayName = L10n.FsCloud,
    Icon = IntellijIcons.Nodes.Folder
});
```

创建实例时需要执行异步 IO 的，使用异步工厂重载：

```csharp
builder.AddFileSystem(
    "cloud",
    new FileSystemOptions { DisplayName = L10n.FsCloud, Icon = IntellijIcons.Nodes.Folder },
    static async (sp, ct) =>
    {
        var fs = new MemoryFileSystemAsync();
        await fs.WriteAllTextAsync("/hello.txt", "hello", ct);
        return fs;
    });
```

按需叠加以下可选角色接口：

- `IFileSystemConnection`：管理远程连接状态与按需重连。
- `IFileSystemFavorites`：向文件选择器侧边栏提供快捷目录。
- `IFileSystemSearch`：提供自定义文件检索实现。

Scheme 命名与共存规则：

- `file` 与 `untitled` 为宿主保留协议，扩展注册保留协议或在同一扩展内重复注册同一 Scheme 会直接抛出异常。
- 对接通用开放协议时使用标准协议短名（如 `s3`、`sftp`、`webdav`），以便跨扩展与共享工作区保持一致的 `ResourceUri`；对接专有服务时建议使用具备辨识度的产品或品牌名作为 Scheme。
- 多个已启用扩展注册同一 Scheme 时均可正常加载；用户首次挂载或打开该协议下的资源时，工作台会提示选择默认提供方并记录到用户设置。

## 4. 文件选择器（`IFilePicker`）

注入 `IFilePicker` 可跨所有已注册 Scheme 选择文件、保存目标或目录，返回结果携带 `ResourceUri` 与对应的异步条目（`FileEntryAsync` / `DirectoryEntryAsync`）。

完整示例：`samples/04-WorkspaceVfsAndSecrets`。
