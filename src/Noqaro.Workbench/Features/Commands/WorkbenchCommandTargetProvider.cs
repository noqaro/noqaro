using System.Diagnostics.CodeAnalysis;
using Noqaro.Extensibility;
using Noqaro.Extensibility.Modules;
using Noqaro.Workbench.Editors;
using Noqaro.Workbench.Shell;
using Noqaro.Workbench.Shell.Docking;
using Noqaro.Workbench.Shell.ToolWindows;
using R3;

namespace Noqaro.Workbench.Commands;

internal sealed class WorkbenchCommandTargetProvider : ICommandTargetProvider, IDisposable
{
    private readonly WorkbenchTabHost _tabs;
    private readonly ToolWindowHost _toolWindows;
    private readonly WindowFocusService _focus;
    private readonly Subject<Unit> _changed = new();
    private readonly IDisposable _activeTabSubscription;
    private readonly IDisposable _instanceSubscription;
    private readonly IDisposable _focusedPaneSubscription;

    public WorkbenchCommandTargetProvider(
        WorkbenchTabHost tabs,
        ToolWindowHost toolWindows,
        WindowFocusService focus)
    {
        _tabs = tabs;
        _toolWindows = toolWindows;
        _focus = focus;
        _activeTabSubscription = _tabs.ActiveTab.Skip(1).Subscribe(_ => _changed.OnNext(Unit.Default));
        _instanceSubscription = _tabs.ActiveDocumentInstanceUpdates.Subscribe(_ => _changed.OnNext(Unit.Default));
        _focusedPaneSubscription = _focus.FocusedPaneProperty.Skip(1).Subscribe(_ => _changed.OnNext(Unit.Default));
    }

    public CommandScope ActiveScope
    {
        get
        {
            if (_focus.FocusedPane is JewelDockPane dockPane)
            {
                return dockPane.PaneKey switch
                {
                    ToolWindowId twId => new ToolWindowCommandScope(twId),
                    ContextualToolWindowId ctxId => new ContextualToolWindowCommandScope(ctxId),
                    _ => CommandScope.Workbench
                };
            }

            return _tabs.SelectedTab switch
            {
                DocumentTab docTab => new EditorCommandScope(docTab.EditorId),
                ViewTabItem viewTab => new ViewTabCommandScope(viewTab.Id),
                _ => CommandScope.Workbench
            };
        }
    }

    public Observable<Unit> ActiveTargetChanged => _changed;

    public bool TryGetActiveTarget(CommandScope scope, [NotNullWhen(true)] out object? target)
    {
        switch (scope.Value)
        {
            case EditorCommandScope(var editorId)
                when _tabs.SelectedTab is DocumentTab docTab && docTab.EditorId == editorId:
                target = docTab.EditorSession;
                return true;

            case ViewTabCommandScope(var viewTabId)
                when _tabs.SelectedTab is ViewTabItem viewTab && viewTab.Id == viewTabId:
                target = viewTab.ViewModel;
                return true;

            case ToolWindowCommandScope(var twId):
                return _toolWindows.TryGetActiveToolWindowViewModel(twId, out target);

            case ContextualToolWindowCommandScope(var ctxId):
                return _toolWindows.TryGetActiveContextualToolWindowViewModel(ctxId, out target);

            default:
                target = null;
                return false;
        }
    }

    public void Dispose()
    {
        _focusedPaneSubscription.Dispose();
        _instanceSubscription.Dispose();
        _activeTabSubscription.Dispose();
        _changed.OnCompleted();
        _changed.Dispose();
    }
}
