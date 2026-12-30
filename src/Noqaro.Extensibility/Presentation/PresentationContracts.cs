using R3;

namespace Noqaro.Extensibility;

public enum ToolWindowLocation
{
    Left,
    Right,
    Bottom
}

public sealed record ViewTabHeader(
    LocalizedText Title,
    IconSource Icon = default,
    LocalizedText Tooltip = default);

public interface IViewModel;

public interface IToolWindow : IViewModel;

/// <summary>Right-sidebar tool window whose availability tracks active workbench state on the UI thread.</summary>
public interface IContextualToolWindow : IViewModel
{
    ReadOnlyReactiveProperty<bool> IsAvailable { get; }
}

public interface ISettingsPage : IViewModel;

public interface IViewTab : IViewModel, IAsyncDisposable;

public interface IEditorSession : IViewModel, IAsyncDisposable;

public interface IFlushEdits
{
    /// <summary>Flushes buffered UI edits into the document on the UI thread before save or close.</summary>
    Task FlushPendingEditsAsync();
}

public interface IInitialize
{
    /// <summary>Runs once on the UI thread before the view is created; canceled if closed early.</summary>
    Task InitializeAsync(CancellationToken cancellationToken);
}

public interface IGuardClose
{
    /// <summary>Returns <see langword="false"/> to cancel closing.</summary>
    Task<bool> CanCloseAsync();
}

public interface IViewContext
{
    /// <summary>Triggered when this view closes.</summary>
    CancellationToken Closed { get; }
}

public interface IViewTabContext : IViewContext
{
    ViewTabId Id { get; }
    string InstanceKey { get; }
    ReadOnlyReactiveProperty<bool> IsActive { get; }

    ViewTabHeader DefaultHeader { get; }
    void SetHeader(ViewTabHeader header);
    void ResetHeader();

    void Activate();
    Task<bool> CloseAsync();
}

public interface IEditorContext : IViewContext
{
    EditorId Id { get; }
    ReadOnlyReactiveProperty<bool> IsActive { get; }
    ReadOnlyReactiveProperty<DocumentInfo> Document { get; }

    Task<DocumentSaveResult> SaveAsync(
        SaveConflictPolicy conflictPolicy = SaveConflictPolicy.Reject,
        CancellationToken cancellationToken = default);

    Task<DocumentSaveResult> SaveAsAsync(
        ResourceUri destination,
        SaveAsMode mode = SaveAsMode.CreateNew,
        CancellationToken cancellationToken = default);

    Task<DocumentReloadResult> ReloadAsync(
        CancellationToken cancellationToken = default);

    void Activate();
    Task<bool> CloseAsync();
}

public interface IToolWindowContext : IViewContext
{
    ToolWindowId Id { get; }
    ToolWindowLocation Location { get; }
    ReadOnlyReactiveProperty<bool> IsOpen { get; }
    ToolWindowChrome Chrome { get; }

    void Show();
    void Hide();
}

public interface IContextualToolWindowContext : IViewContext
{
    ContextualToolWindowId Id { get; }
    ReadOnlyReactiveProperty<bool> IsOpen { get; }
    ToolWindowChrome Chrome { get; }
}

public interface ISettingsPageContext : IViewContext
{
    SettingsPageId Id { get; }
}

public sealed record NoActiveViewTab
{
    private NoActiveViewTab() { }
    public static NoActiveViewTab Instance { get; } = new();
}

/// <summary>The active ViewTab belongs to the current extension and exposes its live <see cref="ViewModel"/>.</summary>
public sealed record LocalActiveViewTab(
    ViewTabId Id,
    string InstanceKey,
    IViewTab ViewModel);

/// <summary>The active ViewTab belongs to the host or another extension; only its public identifier is exposed.</summary>
public sealed record ExternalActiveViewTab(ViewTabId Id);

public union ActiveViewTab(
    NoActiveViewTab,
    LocalActiveViewTab,
    ExternalActiveViewTab);

public interface IViewTabs
{
    ReadOnlyReactiveProperty<ActiveViewTab> Active { get; }

    Task<bool> OpenAsync(ViewTabId id, string instanceKey = "");

    Task<bool> OpenAsync<TViewModel>(string instanceKey = "")
        where TViewModel : class, IViewTab;

    Task<bool> CloseAsync(ViewTabId id, string instanceKey = "");

    Task<bool> CloseAsync<TViewModel>(string instanceKey = "")
        where TViewModel : class, IViewTab;

    ReadOnlyReactiveProperty<bool> ObserveOpen(ViewTabId id, string instanceKey = "");

    ReadOnlyReactiveProperty<bool> ObserveOpen<TViewModel>(string instanceKey = "")
        where TViewModel : class, IViewTab;
}
