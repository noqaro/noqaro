# 打包与 Dev-Link 调试

## Dev-Link 本地调试循环

运行 `dotnet build` 时，`Noqaro.Sdk` 的构建任务会在输出目录（例如 `bin/Debug/net11.0`）写入 `extension.manifest.json` 清单，并把 `[Extension]` 里声明的 `IconPath`、`ReadmePath`、`ChangelogPath`、`TermsPath` 文件同步过去。

1. 在 Noqaro 里打开 **设置 → 开发人员**，勾选 **启用开发者模式**。
2. 点击主窗口右上角的 **扩展** 打开 **扩展** 标签页，点工具栏上的 **加载本地开发文件夹…**，选中项目的构建输出目录。
3. 点击提示条里的 **立即重启** 完成加载。

宿主启动时会先把本地开发目录复制到独立影子目录，再从中加载程序集。这样你在 Windows 上继续运行 `dotnet build`，不会遇到输出目录 DLL 被占用的问题。改完代码重新编译后，重启 Noqaro 就能生效；需要断点调试时，直接用 VS、Rider 或 `dotnet` 附加到宿主进程即可。

## 打包 `.noqaro-ext`

在 `.csproj` 里开启打包：

```xml
<PropertyGroup>
  <PackNoqaroExtension>true</PackNoqaroExtension>
</PropertyGroup>
```

也可以在命令行临时传入参数：

```bash
dotnet build -c Release -p:PackNoqaroExtension=true
```

纯托管扩展，以及在 `runtimes/<rid>/native/` 下包含多平台小型原生库的扩展，直接按上述命令构建跨平台通用包即可。仅当扩展包含大型原生二进制文件或依赖特定操作系统 API 时，才需传入 `-r <rid>`（例如 `dotnet build -c Release -r win-x64 -p:PackNoqaroExtension=true`）生成单平台专用包。

打包任务会自动剔除 [宿主共享程序集](../concepts/architecture-and-isolation.md#共享程序集版本规则与编译诊断)，只把扩展程序集、私有依赖、图标与说明文档、本地化资源和 `Knowledge/` 打进 `.noqaro-ext` 压缩包。完整的 MSBuild 属性与归档目录结构见 [MSBuild 与扩展包格式](../reference/msbuild-and-package-format.md)。
