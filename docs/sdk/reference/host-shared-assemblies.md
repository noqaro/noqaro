# 宿主共享程序集参考

下表列出宿主与扩展之间按精确程序集名共享的程序集及其运行时 `AssemblyVersion` 基线。扩展引用这些程序集时，**主版本必须与宿主一致，且不能高于宿主版本**。

## Noqaro

内置共享库随宿主与 `Noqaro.Sdk` 版本同步发版，运行时 `AssemblyVersion` 固定为 `<NoqaroVersion>.0`：

| 程序集 | 宿主 `AssemblyVersion` |
| :--- | :--- |
| `Noqaro.Extensibility` | `<NoqaroVersion>.0` |
| `Noqaro.Resvg` | `<NoqaroVersion>.0` |
| `Noqaro.Resvg.Avalonia` | `<NoqaroVersion>.0` |
| `Noqaro.Jewel` | `<NoqaroVersion>.0` |
| `Noqaro.Controls.Markdown` | `<NoqaroVersion>.0` |
| `Noqaro.Text` | `<NoqaroVersion>.0` |
| `Noqaro.Controls.Editor` | `<NoqaroVersion>.0` |

## Avalonia 与图形底层

| 程序集 | 宿主 `AssemblyVersion` |
| :--- | :--- |
| `Avalonia` | `12.2.1.0` |
| `Avalonia.Base` | `12.2.1.0` |
| `Avalonia.Controls` | `12.2.1.0` |
| `Avalonia.DesignerSupport` | `0.7.0.0` |
| `Avalonia.Desktop` | `12.2.1.0` |
| `Avalonia.Dialogs` | `12.2.1.0` |
| `Avalonia.FreeDesktop` | `12.2.1.0` |
| `Avalonia.FreeDesktop.AtSpi` | `12.2.1.0` |
| `Avalonia.HarfBuzz` | `12.2.1.0` |
| `Avalonia.Markup` | `12.2.1.0` |
| `Avalonia.Markup.Xaml` | `12.2.1.0` |
| `Avalonia.Metal` | `12.2.1.0` |
| `Avalonia.MicroCom` | `12.2.1.0` |
| `Avalonia.Native` | `12.2.1.0` |
| `Avalonia.OpenGL` | `12.2.1.0` |
| `Avalonia.Remote.Protocol` | `12.2.1.0` |
| `Avalonia.Skia` | `12.2.1.0` |
| `Avalonia.Vulkan` | `12.2.1.0` |
| `Avalonia.Win32` | `12.2.1.0` |
| `Avalonia.Win32.Automation` | `12.2.1.0` |
| `Avalonia.X11` | `12.2.1.0` |
| `SkiaSharp` | `3.119.0.0` |
| `HarfBuzzSharp` | `1.0.0.0` |
| `MicroCom.Runtime` | `0.11.7.0` |
| `Tmds.DBus.Protocol` | `0.94.1.0` |

## 响应式、MVVM、Markdown、VFS 与跨扩展 RPC

| 程序集 | 宿主 `AssemblyVersion` |
| :--- | :--- |
| `CommunityToolkit.Mvvm` | `8.4.0.0` |
| `R3` | `1.3.1.0` |
| `R3.Avalonia` | `1.3.1.0` |
| `Markdig` | `1.8.0.0` |
| `Zio` | `0.25.0.0` |
| `StreamJsonRpc` | `2.26.0.0` |
| `Nerdbank.MessagePack` | `1.5.0.0` |
| `Nerdbank.Streams` | `2.14.0.0` |
| `PolyType` | `2.0.0.0` |
| `Microsoft.VisualStudio.Validation` | `17.13.0.0` |
| `Microsoft.VisualStudio.Threading` | `18.7.0.0` |

## Microsoft.Extensions

| 程序集 | 宿主 `AssemblyVersion` |
| :--- | :--- |
| `Microsoft.Extensions.Options.DataAnnotations` | `11.0.0.0` |

## 编译期诊断

| 诊断码 | 级别 | 触发条件 |
| :--- | :--- | :--- |
| [`NQSDK1001`](diagnostics.md#nqsdk1001) | Error | 共享程序集主版本与宿主不一致，或版本高于宿主 |
| [`NQSDK1002`](diagnostics.md#nqsdk1002) | Warning | 显式 `<PackageReference>` 锁定了同主版本但低于宿主的共享包 |
