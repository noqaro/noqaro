# 01 · Hello Workbench

Minimal headless extension with zero UI framework dependencies (`Noqaro.Extensibility` only).

## Demonstrated APIs

- `[Extension]` & `NoqaroExtension.Configure(IExtensionApplicationBuilder)` with `IHostedService` lifecycle and `[LoggerMessage]` structured logging
- `IExtensionStorage.Data` (`IFileSystemAsync`) with UTF-8 counter persistence (`Utf8Parser` / `IUtf8SpanFormattable`)
- `builder.Commands.Add<THolder>(...)` with `CommandOptions` (`Title`, `Description`, `KeyBindings`, `Icon`) and `CommunityToolkit.Mvvm` `[RelayCommand]` / `CanExecute`
- `INotifications.AskAsync` + `IClipboard.WriteTextAsync`
- `IDialogs.ConfirmAsync` modal confirmation
- Bilingual Project Fluent localization (`Locales/en.ftl` + `Locales/zh-Hans.ftl`) via generated `L10n` (`L10n.Keys.*`, `L10n.*` `LocalizationKey`, and `ILocalization` extension members)
