# 5 分钟上手

本节演示如何创建一个包含本地化命令的最小 Noqaro 扩展。

## 1. 创建项目

先添加 Noqaro 公开 NuGet 源：

```bash
dotnet nuget add source https://nuget.cnb.cool/noqaro/nuget/-/packages/v3/index.json --name noqaro
```

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net11.0</TargetFramework>
    <Version>1.0.0</Version>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="Noqaro.Sdk" Version="0.1.0" />
  </ItemGroup>
</Project>
```

`Noqaro.Sdk` 聚合了 `Noqaro.Extensibility` 契约、编译期 `L10n` 生成器以及 `.noqaro-ext` MSBuild 打包任务。扩展版本号直接取自 `.csproj` 的 `<Version>` 属性。

## 2. 添加 Fluent 本地化键

创建 `Locales/en.ftl`（可按需新增 `Locales/zh-Hans.ftl`）：

```ftl
ext-name = Hello Workbench
ext-description = Minimal Noqaro extension sample.
cmd-greet = Say Hello
cmd-greet-description = Post a localized greeting notification.
```

编译项目时会自动生成强类型 `L10n` 常量（如 `L10n.CmdGreet`、`L10n.Keys.ExtName`）。

## 3. 实现 `NoqaroExtension`

```csharp
using CommunityToolkit.Mvvm.Input;
using Noqaro.Extensibility;

namespace Acme.Hello;

[Extension(
    "acme.hello",
    L10n.Keys.ExtName,
    Publisher = "Acme Studio",
    License = "MIT",
    Support = "https://github.com/acme/hello/issues",
    Description = L10n.Keys.ExtDescription)]
public sealed class HelloExtension : NoqaroExtension
{
    public override void Configure(IExtensionApplicationBuilder builder)
    {
        builder.Commands.Add<HelloCommands>("greet", c => c.GreetCommand, new CommandOptions
        {
            Title = L10n.CmdGreet,
            Description = L10n.CmdGreetDescription,
            KeyBindings = ["Ctrl+Shift+H"],
            Icon = IntellijIcons.General.RunAnything
        });
    }
}

public sealed partial class HelloCommands(ILocalization loc, INotifications notifications)
{
    [RelayCommand]
    public void Greet() =>
        notifications.Post(loc.CmdGreet, "Hello from Acme!");
}
```

## 4. 构建与运行

- **本地编译并生成清单**（供 Dev-Link 调试）：运行 `dotnet build`。
- **打出 `.noqaro-ext` 扩展包**：运行 `dotnet build -p:PackNoqaroExtension=true`。
- **在 Noqaro 里加载调试**：在设置里开启 **开发者模式**，打开 **扩展** 视图加载 `bin/Debug/net11.0` 文件夹，再重启应用。

完整可运行示例见 `samples/01-HelloWorkbench`。
