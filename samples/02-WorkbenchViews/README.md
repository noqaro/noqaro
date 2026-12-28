# 02 · Workbench Views

Reactive Avalonia UI views, settings persistence, dynamic tool window chrome, and content dialogs.

## Demonstrated APIs

- `builder.AddSettingsOptions<T>(...)` (`OptionsBuilder<T>` + `.ValidateDataAnnotations()`) with `IOptionsMonitor<T>` / `IWritableOptions<T>` and `builder.AddSettingsPage<TViewModel, TView>(...)`
- ViewModel-First MVVM: `builder.AddToolWindow<TViewModel, TView>(...)` + `IToolWindowChrome` (`ToolWindowChrome` fine-grained controller, `ToolWindowAction`, and automatic `LocalizationKey` re-translation)
- Typed `IToolWindows.Show<TViewModel>()` & `IDialogs.ShowContentAsync`
- `builder.AddViewTab<TViewModel, TView>(...)` + `IViewTabs.OpenAsync<TViewModel>()` with AXAML `{sdk:Localize}` and `ILocalization` extension properties
