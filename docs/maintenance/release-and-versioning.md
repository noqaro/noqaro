# 版本管理与发布

## 升级宿主共享依赖

1. 更新 `Directory.Packages.props`。
2. 同步 `src/Shared/HostSharedAssemblies.props` 的 `AssemblyVersion` 与 `docs/sdk/reference/host-shared-assemblies.md`。
3. 运行 `ArchitectureGuardTests` 确认版本与文档无漂移。

## 发布版本

修改 `build/Versions.props` 的 `<NoqaroVersion>` 后推送匹配前缀的 `v*` Tag（正式 `v0.1.0`、预发布 `v0.1.0-preview.1`），CI 自动校验、测试并发布 `Noqaro.Sdk` 与 Windows / Linux 桌面端安装包：

```bash
git tag v0.1.0-preview.1
git push origin v0.1.0-preview.1
```

本地打包或手动推送 `Noqaro.Sdk`（推送需设置 `REGISTRIES_NOQARO_NUGET`）：

```powershell
./scripts/publish-packages.ps1 -VersionSuffix preview.1 [-Push]
```

## 文档本地预览

改动 `docs/sdk/` 或 `Noqaro.Extensibility` 推送至 `main` 后自动部署。本地预览：

```bash
dotnet build src/Noqaro.Extensibility/Noqaro.Extensibility.csproj -c Release
dotnet tool restore
dotnet docfx docs/sdk/docfx.json --serve
```
