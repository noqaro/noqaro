# 构建与打包诊断码参考

`Noqaro.Sdk` 在编译与打包阶段校验宿主共享程序集版本、扩展清单元数据、`Locales/*.ftl` 本地化资源及 `Knowledge/` 离线文档。IDE 错误列表与终端构建日志中的每个 `NQSDK` 诊断码均附带直达本页对应章节的链接。

| 诊断码 | 级别 | 类别 | 摘要 |
| :--- | :---: | :--- | :--- |
| [NQSDK1001](#nqsdk1001) | Error | 共享程序集 | 宿主共享程序集主版本不一致，或解析版本高于宿主版本 |
| [NQSDK1002](#nqsdk1002) | Warning | 共享程序集 | 显式 `<PackageReference>` 将共享包锁定在低于宿主的同主版本 |
| [NQSDK2001](#nqsdk2001) | Error | 入口与布局 | 构建输出目录不存在、未找到标记 `[Extension]` 的入口程序集或 PE 元数据损坏 |
| [NQSDK2002](#nqsdk2002) | Error | 版本与区间 | 扩展程序集版本号不是合法的语义化版本（SemVer） |
| [NQSDK2003](#nqsdk2003) | Error | 版本与区间 | `NoqaroSdkRange` 不是合法的 NuGet 版本区间表达式 |
| [NQSDK2004](#nqsdk2004) | Error | 清单元数据 | `[Extension]`、`[ExtensionDependency]`、`[ExtensionRecommendation]` 或 `RuntimeIdentifier` 字段无效 |
| [NQSDK2005](#nqsdk2005) | Error | 清单元数据 | `IconPath`、`ReadmePath`、`ChangelogPath` 或 `TermsPath` 路径非法、文件缺失或 SVG 校验失败 |
| [NQSDK2006](#nqsdk2006) | Warning | 平台与原生库 | `runtimes/` 仅包含单一平台原生库但构建未指定 `RuntimeIdentifier` |
| [NQSDK3001](#nqsdk3001) | Error | 本地化资源 | `Locales/*.ftl` 包含 Fluent 语法错误 |
| [NQSDK3002](#nqsdk3002) | Error | 本地化资源 | Fluent 词条标识符违反小写连字符命名规则 |
| [NQSDK4001](#nqsdk4001) | Error | 知识库文档 | `Knowledge/` 下的 Markdown 相对路径无法映射为合法主题名 |
| [NQSDK4002](#nqsdk4002) | Error | 知识库文档 | 同一语言目录下两个文件映射到相同的知识库主题名 |

## NQSDK1001

**级别：Error**

扩展引用了 [宿主共享程序集清单](host-shared-assemblies.md) 中的程序集，但解析出的主版本与宿主不一致，或次版本、修订号高于当前 `Noqaro.Sdk` 对应的宿主版本。运行时所有共享程序集都由宿主默认加载上下文统一提供，编译期引用更高版本会在运行时触发 `MissingMethodException` 或 `TypeLoadException`。

删除 `.csproj` 里对该共享包的高版本显式 `<PackageReference>`，直接沿用 `Noqaro.Sdk` 传递引入的基线版本。如果是第三方依赖间接拉高了版本，请升级 `Noqaro.Sdk`，或换用兼容当前宿主主版本的第三方包。

## NQSDK1002

**级别：Warning**

扩展在 `.csproj` 里通过显式 `<PackageReference>` 把某个宿主共享包锁在了同主版本但低于宿主基线的旧版本。运行时宿主会加载自己提供的较高同主版本，这个显式旧版本锁定不会生效。

删除 `.csproj` 里该共享包的显式版本声明，或把版本号对齐到 [宿主共享程序集参考](host-shared-assemblies.md) 列出的基线版本。

## NQSDK2001

**级别：Error**

打包任务未找到构建输出目录、未能在输出目录的托管程序集中检索到标记了 `[Extension]` 特性的公开入口类，或目标 DLL 的 PE 元数据无法读取。

确认扩展工程包含一个继承 `NoqaroExtension` 且标记了 `[Extension]` 的 `public` 类，并在正常执行编译后再运行打包目标。若类库仅作为扩展的辅助子项目且自身不是独立扩展入口，请在其 `.csproj` 中关闭清单生成与扩展打包：

```xml
<PropertyGroup>
  <WriteNoqaroExtensionManifest>false</WriteNoqaroExtensionManifest>
  <PackNoqaroExtension>false</PackNoqaroExtension>
</PropertyGroup>
```

## NQSDK2002

**级别：Error**

扩展入口程序集的版本号无法解析为合法的语义化版本（SemVer 2.0）。扩展打包器直接读取 `.csproj` 的 `<Version>`（对应 `AssemblyInformationalVersion` 去除 `+` 构建元数据后缀，或回退至三段 `AssemblyVersion`）作为扩展包与清单的唯一版本来源。

在 `.csproj` 中将 `<Version>` 设置为标准 `Major.Minor.Patch` 或带合法预发布标签的格式（例如 `1.2.0` 或 `1.2.0-beta.1`）。

## NQSDK2003

**级别：Error**

MSBuild 属性 `<NoqaroSdkRange>` 声明的字符串不符合 [NuGet 版本区间语法](https://learn.microsoft.com/nuget/concepts/package-versioning#version-ranges)。

删除自定义 `<NoqaroSdkRange>` 以使用 `Noqaro.Sdk` 自动注入的默认兼容区间，或将其修正为合法区间表达式（例如 `[0.1.0, 0.2.0)`）。

## NQSDK2004

**级别：Error**

`[Extension]` 特性中的标识或合规元数据未通过格式校验。常见触发原因包括：

1. `id` 为空，或不符合 `<vendor>.<name>` 小写标识符格式（仅允许小写 ASCII 字母、数字、连字符与点号分段）。
2. `displayName` 或可选的 `Description` 为空，或不是合法的 Fluent 本地化查询键（推荐使用编译期生成的 `L10n.Keys.*` 常量）。
3. 必填字段 `Publisher`（上限 100 字符）、`License`（上限 100 字符）或 `Support`（上限 200 字符）为空、仅含空白或包含换行符。
4. 可选字段 `HomepageUrl` 不是以 `https://` 开头的绝对 URI。
5. `[ExtensionDependency(id, reason)]` 或 `[ExtensionRecommendation(id, reason)]` 的目标 `id` 格式无效、指向当前扩展自身、重复指向同一扩展 ID，或 `reason` 不是合法的 Fluent 本地化键。
6. MSBuild `RuntimeIdentifier` 包含大写字符或非法符号（应为标准小写 .NET RID，如 `win-x64`、`osx-arm64`、`linux-x64`）。

按以下格式补全并修正入口类上的 `[Extension]` 声明：

```csharp
[Extension(
    "acme.hello",
    L10n.Keys.ExtName,
    Description = L10n.Keys.ExtDescription,
    Publisher = "Acme Team",
    License = "MIT",
    Support = "https://acme.example/issues",
    HomepageUrl = "https://acme.example")]
public sealed class HelloExtension : NoqaroExtension
{
    public override void Configure(IExtensionApplicationBuilder builder) { }
}
```

## NQSDK2005

**级别：Error**

`[Extension]` 特性声明的 `IconPath`、`ReadmePath`、`ChangelogPath` 或 `TermsPath` 不是合法的包内相对路径（例如使用了绝对路径、以 `/` 开头或包含 `..` 路径段），在项目目录与构建输出目录中均找不到该文件，或者 `IconPath` 不是 `<= 128 KB` 的纯矢量 `.svg` 文档（严禁包含 `<image>` 或光栅 `data:image/*` 载荷）。

将上述路径改为相对项目根目录的正斜杠路径（例如 `"icon.svg"`、`"README.md"`、`"CHANGELOG.md"` 或 `"docs/TERMS.md"`），并确认对应文件存在于工程目录且符合格式要求。

## NQSDK2006

**级别：Warning**

构建输出目录的 `runtimes/` 下仅检测到单一平台（例如仅含 `win-x64`）的非宿主共享原生动态库，但构建未指定 `RuntimeIdentifier`，产物仍以跨平台通用包形式输出。在其他操作系统或处理器架构上安装该扩展包时，运行时会因缺少对应原生库而失败。

若扩展需要跨平台分发，请补齐各目标平台（如 `win-x64`、`osx-arm64`、`linux-x64`）的 `runtimes/<rid>/native/` 原生库；若扩展仅支持单一平台，请使用 `dotnet build -r <rid>` 构建，在清单中写入对应的 `RuntimeIdentifier`。

## NQSDK3001

**级别：Error**

`Locales/*.ftl` 文件存在 Fluent 语法错误（例如未闭合的 `{ $var }` 插值花括号、多行文本缺少缩进或缺少 `=` 赋值符）。构建日志会定位到具体 `.ftl` 文件与出错行号。

打开报错的 `.ftl` 文件并修正对应行的 Fluent 语法；详细语法说明见[本地化指南](../guides/localization.md)。

## NQSDK3002

**级别：Error**

`Locales/*.ftl` 中的消息或术语（`-term`）标识符包含大写字母、下划线或非法首尾字符。Noqaro 本地化键统一要求以小写 ASCII 字母开头，后续仅使用小写字母、数字与连字符 `-`（例如 `cmd-open-board`）。

将报错行的词条 ID 改为小写连字符（`kebab-case`）格式，重新编译后源生成器会自动同步更新 `L10n.Keys` 常量。

## NQSDK4001

**级别：Error**

`Knowledge/<locale>/` 目录下的 Markdown 文件名或子目录名无法映射为合法的知识库主题标识符。打包器会将目录层级 `/` 转换为 `.`（例如 `guides/setup.md` 映射为主题 `guides.setup`），因此单个文件名（不含 `.md` 后缀）或目录段本身不能再包含 `.`、大写非法字符、空格或下划线。

将目录名与 Markdown 文件名重命名为仅含小写 ASCII 字母、数字和连字符的名称（例如将 `v1.2-notes.md` 改为 `v1-2-notes.md`）。

## NQSDK4002

**级别：Error**

同一语言目录（如 `Knowledge/zh-Hans/`）下存在两个 Markdown 文件映射到同一知识库主题名。目录索引文件 `<dir>/index.md` 与同名平级文件 `<dir>.md` 都会映射为主题 `<dir>`，两者同时存在即会触发此冲突。

在同一语言目录内只保留 `<dir>.md` 或 `<dir>/index.md` 其中一种写法。
