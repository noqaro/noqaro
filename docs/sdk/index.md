# Noqaro SDK

`Noqaro.Sdk` 用于基于 .NET 11 开发 Noqaro 工作台扩展。扩展运行在宿主进程内，同时各自拥有独立的依赖隔离边界。

```bash
dotnet nuget add source https://nuget.cnb.cool/noqaro/nuget/-/packages/v3/index.json --name noqaro
dotnet add package Noqaro.Sdk
```

## 快速开始

- [5 分钟上手](get-started/quickstart.md) — 创建第一个包含本地化命令的扩展
- [打包与 Dev-Link 调试](get-started/packaging-and-debugging.md) — 本地影子目录调试与 `.noqaro-ext` 打包

## 核心概念

| 主题 | 说明 |
| :--- | :--- |
| [架构与隔离边界](concepts/architecture-and-isolation.md) | `PluginLoadContext` 隔离模型、宿主共享程序集与编译期版本校验 |
| [生命周期与依赖注入](concepts/lifecycle-and-di.md) | 扩展容器、`IHostedService` 与单标签作用域释放顺序 |
| [MVVM](concepts/mvvm-and-views.md) | `CommunityToolkit.Mvvm` 与 `R3` 分工及视图边界约束 |
| [Document 文档模型](concepts/document-model.md) | `IDocumentFormat<TContent>` 后台读写、`IDocument<TContent>` 活文档与外部冲突处理 |
| [结果模型与强类型标识符](concepts/results-and-identifiers.md) | `union` 分支结果与编译期标识符约定 |
| [响应式与并发](concepts/reactive-and-threading.md) | R3 响应式属性、事件流与线程模型 |
| [跨扩展 RPC](concepts/cross-extension-rpc.md) | `IServiceBroker` 扩展内直接调用与跨扩展隔离调用 |

## 开发指南

| 方向 | 文档 |
| :--- | :--- |
| **工作台界面** | [UI 命令](guides/commands.md)、[工具窗口与 ViewTab](guides/tool-windows-and-view-tabs.md)、[对话框与通知](guides/dialogs-and-notifications.md)、[自定义文档编辑器](guides/custom-document-editors.md) |
| **数据与配置** | [工作区与 VFS](guides/workspace-and-vfs.md)、[设置](guides/settings.md)、[本地化](guides/localization.md)、[应用内知识库](guides/knowledge-base.md) |
| **安全与集成** | [账户](guides/accounts.md)、[密钥存储](guides/secrets.md)、[隐私与设备标识](guides/privacy.md)、[URI 回调](guides/uri-callbacks.md)、[Service Broker](guides/service-broker.md) |

## 参考

- [MSBuild 与扩展包格式](reference/msbuild-and-package-format.md) — 构建属性、约定目录与 `.noqaro-ext` 结构
- [宿主共享程序集与版本](reference/host-shared-assemblies.md) — 共享程序集清单与版本基线
- [构建与打包诊断码](reference/diagnostics.md) — `NQSDK1xxx`–`NQSDK4xxx` 编译与打包诊断码说明及排查方案
- [知识库 Markdown 语法参考](reference/knowledge-markdown.md) — 扩展内离线文档支持的扩展语法
- [API 参考](api/Noqaro.Extensibility.yml) — `Noqaro.Extensibility` 完整 API 文档

## 示例工程

仓库 `samples/` 目录下包含 5 个可直接编译运行的完整示例：

| 示例目录 | 涵盖能力 |
| :--- | :--- |
| `samples/01-HelloWorkbench` | `NoqaroExtension`、`IHostedService`、命令、通知、本地化、扩展存储 |
| `samples/02-WorkbenchViews` | ToolWindow、上下文工具窗口、ViewTab、设置页、`IWritableOptions<T>` |
| `samples/03-CustomDocumentEditor` | 自定义 `IDocument<TContent>` + `IDocumentFormat<TContent>`、多标签同步 `IEditorSession`、`.noqaro-ext` 打包 |
| `samples/04-WorkspaceVfsAndSecrets` | 自定义 Zio VFS、工作区挂载、加密密钥库（`ISecrets`） |
| `samples/05-MessagingAndWorkflows` | 跨扩展 `IServiceBroker` RPC、扩展内 `Knowledge/` 文档、URI 回调 |
