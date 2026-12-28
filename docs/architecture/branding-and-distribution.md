# 品牌定制与分发

`Noqaro.Workbench` 与具体品牌无关。`Noqaro.App` 只是一层轻量外壳，通过 `ProductIdentity` 和 MSBuild 属性注入产品标识。

## 1. 定义 `ProductIdentity`

通过 `build/Brand.props` 或在 `Program.cs` 中直接构造产品身份：

```csharp
var product = new ProductIdentity(
    Slug: "acme-studio",
    DisplayName: "Acme Studio",
    UriScheme: "acmestudio",
    WorkspaceFileExtension: ".acme-ws",
    CopyrightNotice: "Copyright © 2026 Acme Corp.",
    LicenseIdentifier: "Apache-2.0");
```

未显式指定可执行文件名、本地 AppData 目录名或 `<SLUG>_HOME` 环境变量名时，`ProductIdentity` 会依据 `Slug` 与 `DisplayName` 自动派生。

## 2. 通过 `WorkbenchLauncher` 启动

```csharp
return WorkbenchLauncher.Run(args, new WorkbenchLaunchOptions
{
    Product = product,
    BundledExtensions = [typeof(MyBundledExtension).Assembly],
    WindowIconFactory = LoadWindowIcon,
    LicenseTextProvider = LoadLicenseText,
    NoticesTextProvider = LoadNoticesText
});
```

## 3. 随附资源与合规声明

- **离线知识库**：将 `Knowledge/**` 复制到输出目录，`Noqaro.Workbench` 会自动挂载为宿主知识库。
- **第三方许可声明**：引入新依赖或字体/图标资产时同步更新根目录 `NOTICE.txt`；`Directory.Build.props` 会自动将其打入 NuGet 包，`Noqaro.App` 也会将其嵌入「关于」对话框。
