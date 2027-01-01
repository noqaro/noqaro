# Changelog

All notable changes to this project will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

### Changed

- Upgrade Avalonia (including `Noqaro.Sdk` host-shared assemblies) to `12.2.2`, `Generator.Equals` to `5.0.0`, `Microsoft.Extensions.Compliance.Redaction` to `11.1.0`, `Microsoft.Windows.CsWin32` to `0.3.382`, and `SvcSystems.UI.Terminal` to `2.3.8`.

## [0.2.3] - 2027-01-01

### Changed

- Deactivate extensions in reverse dependency order before closing open documents and core services on exit.
- Cap retention across live logs, notification history, and `IDiagnostics` entries to bound memory usage during long-running sessions.

### Fixed

- Closed documents, view tabs, and tool windows not releasing memory promptly.
- Background file watchers occasionally faulting during workspace switches or application exit.

## [0.2.2] - 2026-12-31

### Fixed

- Concurrent startup refreshes in `IAccounts` prematurely disposing singleton `IAccountProvider` instances.

## [0.2.1] - 2026-12-31

### Changed

- Allow overriding `ResvgNativeUrl` via MSBuild property or environment variable when building `Noqaro.Resvg` from source.
- Support opening multiple files at once when launched from the command line or system file manager.

### Fixed

- Repeatedly prompting to install `.noqaro-ext` packages or re-triggering `noqaro://` links after clicking **Restart Now**.

## [0.2.0] - 2026-12-30

### Added

- Unified `LocalizedText` (`union(LocalizationKey, string)`) across `ToolWindowChrome`, `ViewTabHeader`, and `IDocumentContext.SetTitle`. Passing a `LocalizationKey` automatically re-translates on UI language switch, while a runtime `string` renders literally:
  ```csharp
  // Re-translated automatically when the active locale changes
  viewTabContext.SetHeader(new ViewTabHeader(L10n.TabOverview, Tooltip: L10n.TabOverviewTip));
  documentContext.SetTitle(L10n.DocWelcomeTitle);

  // Runtime literal text
  viewTabContext.SetHeader(new ViewTabHeader($"pwsh ({pid})"));
  ```
- Named property syntax `{sdk:Localize Key=...}` on `LocalizeExtension`, plus `AssemblyLoadContext`-aware fallback so AXAML views in satellite extension assemblies resolve `.ftl` resources automatically.
- `YesButtonText` and `NoButtonText` on `DialogOptions` in `Noqaro.Jewel`.

### Changed

- **Breaking (`Noqaro.Sdk`):** `LocalizationKey` is now a `readonly record struct` (with `IsInitialized` and `TryCreate`), and `ILocalization` no longer exposes raw `string` key overloads:
  ```csharp
  // Before
  var text = loc["cmd-greet"];

  // After
  var text = loc[L10n.CmdGreet]; // or loc.CmdGreet
  ```
- **Breaking (`Noqaro.Sdk`):** Replaced `ToolWindowText` with `LocalizedText`.

### Fixed

- Extension-contributed titles and display names (editors, settings pages, tool windows, view tabs, commands, account providers, knowledge base groups, secret vault prompts, and picker/dialog attribution) failing to resolve across extension scopes.
- `AccountProviderState.DisplayName` on `IAccounts.Catalog` returning raw localization keys instead of localized display names, and not refreshing on language change.
- Settings dialog title bar and close button staying in the previous language after switching display language.
- Untitled draft tab titles (`Untitled-N`), Save As default file extensions, tool window header button tooltips, and file picker standard places/attributes localization.
- `FluentArg(DateTime)` throwing `ArgumentOutOfRangeException` for `DateTime.MinValue` in positive UTC-offset time zones.
- `Noqaro.Extensibility.Generators` generating broken root members for attribute-only Fluent messages.

## [0.1.1] - 2026-12-29

### Added

- `AdvancedTabStrip` and `AdvancedTabStripItem` in `Noqaro.Jewel` with sticky pinned tabs and drag-and-drop reordering (replacing `ClosableTabStrip`).
- Standalone **File Associations** view tab with multi-facet filtering, conflict resolution, custom glob rules, and live path testing.

### Changed

- Unified file-to-editor pattern resolution across extension-declared associations and user overrides.

## [0.1.0] - 2026-12-28

### Added

- Initial open-source release of **Noqaro Workbench** and single-package **`Noqaro.Sdk`** (`Noqaro.Extensibility`, `Noqaro.Jewel`, `Noqaro.Resvg`, `Noqaro.Text`, `Noqaro.Controls.Editor`, `Noqaro.Controls.Markdown`, `Noqaro.Extensibility.Generators`, and MSBuild packaging tasks).

[Unreleased]: https://github.com/noqaro/noqaro/compare/v0.2.3...HEAD
[0.2.3]: https://github.com/noqaro/noqaro/compare/v0.2.2...v0.2.3
[0.2.2]: https://github.com/noqaro/noqaro/compare/v0.2.1...v0.2.2
[0.2.1]: https://github.com/noqaro/noqaro/compare/v0.2.0...v0.2.1
[0.2.0]: https://github.com/noqaro/noqaro/compare/v0.1.1...v0.2.0
[0.1.1]: https://github.com/noqaro/noqaro/compare/v0.1.0...v0.1.1
[0.1.0]: https://github.com/noqaro/noqaro/releases/tag/v0.1.0
