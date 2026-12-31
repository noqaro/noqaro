# 版本管理与发布

## 流水线与密钥配置

构建、测试、文档部署与发版由根目录 `.cnb.yml` 定义并在 CNB 执行。`main` 分支的 Pull Request 与推送都会运行 `ci-verify`，编译整个解决方案并执行测试。涉及 `docs/sdk/` 或 `Noqaro.Extensibility` 的推送会额外触发 `deploy-docs`，生成 DocFX 站点并部署到 Cloudflare Workers。

流水线通过 Stage 级 `imports` 从 `https://cnb.cool/noqaro/secrets` 按需加载凭据：

| 密钥文件 | 引入 Stage | 变量与权限要求 |
| :--- | :--- | :--- |
| `env.docs.prod.yml` | `deploy-cloudflare` | `CLOUDFLARE_API_TOKEN`、`CLOUDFLARE_ACCOUNT_ID` |
| `env.nuget.prod.yml` | `pack-and-push-nuget` | `REGISTRIES_NOQARO_NUGET` |
| `env.github.prod.yml` | `publish-github-release` | `GITHUB_TOKEN` 或 `GH_TOKEN`，具备仓库 `Contents` 读写权限；可选 `GITHUB_REPO`（默认 `noqaro/noqaro`） |

`Noqaro.Resvg` 在编译期默认从 GitHub 下载 `resvg` 原生资产并校验 SHA-256。构建环境需要切换下载源时，可通过环境变量或 MSBuild 属性传入 `ResvgNativeUrl`。

## 升级宿主共享依赖

1. 更新 `Directory.Packages.props` 中的包版本。
2. 同步更新 `src/Shared/HostSharedAssemblies.props` 的 `AssemblyVersion` 与 `docs/sdk/reference/host-shared-assemblies.md`。
3. 运行 `ArchitectureGuardTests`，确认共享程序集清单与文档一致。

## 发布版本

1. 更新 `build/Versions.props` 中的 `<NoqaroVersion>`。如果宿主共享程序集版本一并变更，同步更新 `docs/sdk/reference/host-shared-assemblies.md`。
2. 将 `CHANGELOG.en.md` 顶部的 `[Unreleased]` 与 `CHANGELOG.zh-Hans.md` 顶部的 `[未发布]` 归档为对应版本章节（如 `## [0.2.0] - YYYY-MM-DD`），保留新的未发布占位章节并更新底部对比链接。
3. 打上 `v*` 标签并推送到远端。正式版形如 `v0.2.0`，预发布版形如 `v0.2.0-preview.1`：

```bash
git tag v0.2.0
git push origin v0.2.0
```

`release` 流水线校验版本号并跑完测试后，会将 `Noqaro.Sdk` 推送到 CNB NuGet 源，打包 Windows（`Setup.exe`、`Portable.zip`）与 Linux（`AppImage`）安装包，再分别提取中英文更新日志发布到 CNB Release 与 GitHub Release。

本地打包或手动推送 `Noqaro.Sdk` 时运行以下脚本，加 `-Push` 前先设置环境变量 `REGISTRIES_NOQARO_NUGET`：

```powershell
./scripts/publish-packages.ps1 -VersionSuffix preview.1 [-Push]
```

## 文档本地预览

本地构建并预览 SDK 文档站点：

```bash
dotnet build src/Noqaro.Extensibility/Noqaro.Extensibility.csproj -c Release
dotnet tool restore
dotnet docfx docs/sdk/docfx.json --serve
```
