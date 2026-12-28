# MSBuild 与扩展包格式参考

## MSBuild 属性

| 属性 | 默认值 | 说明 |
| :--- | :--- | :--- |
| `Version` | `1.0.0` | 标准 .NET 版本属性，作为扩展包与清单的唯一版本号来源 |
| `RuntimeIdentifier` | 空（跨平台通用包） | 标准 .NET 运行时标识符（如 `win-x64`、`osx-arm64`、`linux-x64`）；仅在构建单平台专用扩展包时通过 `-r <rid>` 指定 |
| `NoqaroSdkRange` | 当前 SDK 契约兼容区间（如 `[0.1.0, 0.2.0)`） | 声明兼容的宿主 SDK NuGet 版本区间 |
| `PackNoqaroExtension` | `false` | 设为 `true` 时在 `Build` 阶段生成 `.noqaro-ext` 扩展包 |
| `PackNoqaroExtensionOnPack` | `false` | 设为 `true` 时在 `Pack` 阶段生成 `.noqaro-ext` 扩展包 |
| `WriteNoqaroExtensionManifest` | `true` | 在构建输出目录写入供 Dev-Link 使用的 `extension.manifest.json` |
| `ValidateNoqaroSharedAssemblies` | `true` | 编译期校验[宿主共享程序集](host-shared-assemblies.md)版本兼容性（[`NQSDK1001`](diagnostics.md#nqsdk1001) / [`NQSDK1002`](diagnostics.md#nqsdk1002)） |
| `NoqaroPackageOutputPath` | `$(TargetDir)<id>-<version>[-<rid>].noqaro-ext` | 自定义 `.noqaro-ext` 输出路径 |

### 跨平台通用包与单平台包

- **跨平台通用包（默认）**：不指定 `RuntimeIdentifier` 时，构建产物为跨平台通用包。纯托管扩展，或将各平台小型原生动态库置于标准 `runtimes/<rid>/native/` 目录下的扩展，打包器会一并收录 `lib/runtimes/`，运行时按当前操作系统与架构自动解析对应原生库。若输出目录的 `runtimes/` 仅包含单一平台的原生库且未指定 `RuntimeIdentifier`，构建会报告 [`NQSDK2006`](diagnostics.md#nqsdk2006) 警告。
- **单平台专用包（`-r <rid>`）**：当扩展包含体积较大的原生二进制文件，或调用特定操作系统专有 API 时，可通过 `dotnet build -c Release -r win-x64 -p:PackNoqaroExtension=true` 构建单平台包。清单会记录 `"RuntimeIdentifier": "win-x64"`，默认输出文件名为 `<id>-<version>-win-x64.noqaro-ext`；宿主在不匹配的平台上会拒绝加载并提示平台不兼容。

## `[Extension]` 元数据契约

`[Extension]` 标记在继承 `NoqaroExtension` 的公开入口类上，构建任务与宿主加载器均在读取期执行严格校验（缺失或非法字段报告 [`NQSDK2004`](diagnostics.md#nqsdk2004) / [`NQSDK2005`](diagnostics.md#nqsdk2005)）：

| 字段 | 必填 | 格式约束与用途 |
| :--- | :---: | :--- |
| `id`（构造参数） | 是 | 命名空间加名称格式（如 `acme.hello`），作为扩展全局唯一标识 |
| `displayName`（构造参数） | 是 | Fluent 本地化键（推荐 `L10n.Keys.*`），在 `.ftl` 中必须存在对应词条 |
| `Publisher` | 是 | 单行非空字符串（`<= 100` 字符），展示发布者或团队名称 |
| `License` | 是 | 单行非空字符串（`<= 100` 字符），填写 SPDX 许可证标识符（如 `MIT`）或 `Proprietary` |
| `Support` | 是 | 单行非空字符串（`<= 200` 字符），填写问题反馈 `https://` 链接、联系邮箱或内部支持渠道 |
| `Description` | 否 | Fluent 本地化键，在列表中展示简短摘要 |
| `HomepageUrl` | 否 | 绝对 `https://` URL，在扩展信息栏生成主页链接 |
| `IconPath` | 否 | 相对项目根目录的纯矢量 `.svg` 图标路径（如 `"icon.svg"`，`<= 128 KB`，禁止内嵌光栅图像），未声明时显示默认插件图标 |
| `ReadmePath` | 否 | 相对项目根目录的 Markdown 路径（如 `"README.md"`），展示在详情页 **介绍** 标签 |
| `ChangelogPath` | 否 | 相对项目根目录的 Markdown 路径（如 `"CHANGELOG.md"`），声明后详情页展示 **更新日志** 标签 |
| `TermsPath` | 否 | 相对项目根目录的 Markdown 路径（如 `"TERMS.md"`），声明后详情页展示 **使用条款** 标签 |

## `[ExtensionDependency]` 与 `[ExtensionRecommendation]`

可在扩展入口类上重复标注 `[ExtensionDependency]` 与 `[ExtensionRecommendation]`，声明对其他扩展的依赖或搭配建议。目标扩展 `id` 与说明文本本地化键 `reason` 均为必填位置参数；依赖声明不绑定目标扩展包版本号，运行期服务版本兼容通过 `IServiceBroker` 的 `ServiceMoniker` 协商：

| 特性 | 用途与运行期行为 |
| :--- | :--- |
| `[ExtensionDependency(id, reason)]` | **必需依赖**。宿主保证被依赖扩展先于当前扩展激活、晚于当前扩展停用；若被依赖扩展未安装、未启用、激活失败或存在循环必需依赖，当前扩展不会加载。用户在扩展页停用或卸载被依赖扩展时，宿主会列出依赖方并请求确认同时停用。 |
| `[ExtensionRecommendation(id, reason)]` | **推荐扩展**。静态说明元数据，用于在扩展详情页与插件市场展示推荐搭配及原因，不影响加载顺序，也不会拦截目标扩展的停用或卸载。运行期调用可选服务时应通过 `IServiceBroker.RentAsync` 处理 `ServiceUnavailable`。 |

```csharp
[Extension(
    "acme.git-graph",
    L10n.Keys.ExtName,
    Description = L10n.Keys.ExtDescription,
    Publisher = "Acme",
    License = "MIT",
    Support = "https://acme.example/support")]
[ExtensionDependency("acme.git-core", L10n.Keys.DepCoreReason)]
[ExtensionRecommendation("acme.mermaid", L10n.Keys.RecMermaidReason)]
public sealed class GitGraphExtension : NoqaroExtension
{
    public override void Configure(IExtensionApplicationBuilder builder) { }
}
```

## 约定目录与文档打包

| 项目路径 | 输出 / 归档路径 | 用途 |
| :--- | :--- | :--- |
| `Locales/*.ftl` | `locales/*.ftl` | Fluent 本地化资源（同时作为 `NoqaroL10nGenerator` 的输入；语法或键名错误报错 [`NQSDK3001`](diagnostics.md#nqsdk3001) / [`NQSDK3002`](diagnostics.md#nqsdk3002)） |
| `Knowledge/**` | `Knowledge/**` | 离线知识库文档（`zh-Hans/`、`en/`、`assets/`；主题路径或重名冲突报错 [`NQSDK4001`](diagnostics.md#nqsdk4001) / [`NQSDK4002`](diagnostics.md#nqsdk4002)） |
| `IconPath` 指向的文件 | 同相对路径 | 纯矢量 `.svg` 图标（`<= 128 KB`），缺失、超限或含光栅数据时报错 [`NQSDK2005`](diagnostics.md#nqsdk2005) |
| `ReadmePath` 指向的文件 | 同相对路径 | 构建时自动复制至输出目录并打入扩展包，缺失时报错 [`NQSDK2005`](diagnostics.md#nqsdk2005) |
| `ChangelogPath` 指向的文件 | 同相对路径 | 构建时自动复制至输出目录并打入扩展包，缺失时报错 [`NQSDK2005`](diagnostics.md#nqsdk2005) |
| `TermsPath` 指向的文件 | 同相对路径 | 构建时自动复制至输出目录并打入扩展包，缺失时报错 [`NQSDK2005`](diagnostics.md#nqsdk2005) |

## `.noqaro-ext` 归档结构

`.noqaro-ext` 是标准 ZIP 压缩包：

```text
<extension-id>-<version>[-<rid>].noqaro-ext
├── extension.manifest.json  # 扩展身份、合规元数据、平台 RID、依赖与推荐关系、入口程序集与兼容 SDK 版本范围
├── icon.svg                 # 可选纯矢量 SVG 扩展图标（由 IconPath 显式声明）
├── README.md                # 可选概览文档（由 ReadmePath 显式声明）
├── CHANGELOG.md             # 可选更新日志（由 ChangelogPath 显式声明）
├── TERMS.md                 # 可选使用条款与隐私说明（由 TermsPath 显式声明）
├── locales/                 # Fluent .ftl 本地化资源
├── Knowledge/               # 可选离线知识库文档与静态资源
└── lib/                     # 入口程序集、私有依赖及可选 runtimes/<rid>/native/ 原生库
```
