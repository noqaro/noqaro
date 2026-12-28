# Noqaro Extension SDK Samples

Progressive, buildable extension samples demonstrating the current Noqaro SDK (`Noqaro.Sdk`, bundling `Noqaro.Extensibility` and `Noqaro.Jewel`).

| Sample | Focus | Key APIs |
| :--- | :--- | :--- |
| [01-HelloWorkbench](01-HelloWorkbench/README.md) | Minimal headless extension | `[Extension]`, `NoqaroExtension`, `IExtensionApplicationBuilder`, `IHostedService`, `IExtensionStorage`, `builder.Commands`, `[RelayCommand]`, `L10n` (`LocalizationKey` + `extension(ILocalization)`), `INotifications.AskAsync`, `IDialogs`, `IClipboard`, `[LoggerMessage]` |
| [02-WorkbenchViews](02-WorkbenchViews/README.md) | Options settings & MVVM Avalonia views | `AddSettingsOptions<T>` + `ValidateDataAnnotations()`, `IWritableOptions<T>`, `AddToolWindow<TVM, TView>`, `AddViewTab<TVM, TView>`, `AddSettingsPage<TVM, TView>`, `builder.Commands`, `[RelayCommand]`, `IToolWindowChrome`, `R3`, `{sdk:Localize}` |
| [03-CustomDocumentEditor](03-CustomDocumentEditor/README.md) | Custom document, format reader/writer, dual MVVM editors & contextual tool window | `AddDocument<TDoc, TFormat, TContent>().AddEditor<TSession, TView>(..., commands => ...)`, `IDocument<TContent>`, `IDocumentFormat<TContent>`, `ICreatableDocument<TContent>`, `IEditorSession`, `IEditors.Active` (`LocalActiveEditor`) |
| [04-WorkspaceVfsAndSecrets](04-WorkspaceVfsAndSecrets/README.md) | VFS & encrypted extension secrets | `Zio.IFileSystemAsync`, `AddFileSystem`, `IFileSystemFavorites`, `IWorkspace`, `ISecrets` (`SecretKey`, `SecretVaultState`, `SecretAccessMode`), `FrozenDictionary`, `SearchValues` |
| [05-MessagingAndWorkflows](05-MessagingAndWorkflows/README.md) | Brokered RPC DI clients, `BackgroundService` & URI Callbacks | `AddBrokeredService`, `AddBrokeredClient`, `BackgroundService`, `builder.Commands`, `[RelayCommand]`, `Channel<T>` Actor, `INotifications.Track`, `IUriHandler`, `IUriCallbacks`, `ActivitySource`, `Meter` |

Build all samples from the repository root:

```bash
dotnet build
```
