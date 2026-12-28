using CommunityToolkit.Mvvm.ComponentModel;
using Noqaro.Workbench.Shell.Threading;
using Noqaro.Workbench.Shell.ToolWindows;
using Noqaro.Workbench.Chrome;

namespace Noqaro.Workbench.Editors;

internal sealed partial class EditorSwitcherViewModel : ViewModelBase, IDisposable
{
    private readonly WorkbenchStore _store;
    private readonly WorkbenchTabHost _editors;
    private readonly ToolWindowHost _toolWindows;
    private readonly IDisposable _subscription;

    public EditorSwitcherViewModel(
        WorkbenchStore store,
        WorkbenchTabHost editors,
        ToolWindowHost toolWindows,
        IUiDispatcher ui)
    {
        _store = store;
        _editors = editors;
        _toolWindows = toolWindows;
        _subscription = ui.SubscribeState(_store.State, ApplyOverlayState);
    }

    [ObservableProperty]
    public partial bool IsOpen { get; private set; }

    [ObservableProperty]
    public partial WorkbenchTab[] Editors { get; private set; } = [];

    [ObservableProperty]
    public partial WorkbenchTab? SelectedEditor { get; set; }

    [ObservableProperty]
    public partial ToolWindowItemViewModel[] ToolWindows { get; private set; } = [];

    internal bool Cycle(int direction)
    {
        var toolWindows = _toolWindows.Items;

        if (!IsOpen)
        {
            var mru = _editors.GetMruTabs();
            if (mru.Count == 0 || (mru.Count < 2 && toolWindows.Count == 0))
                return false;

            var snapshot = mru.ToArray();
            Editors = snapshot;
            ToolWindows = [.. toolWindows];
            SelectedEditor = snapshot.Length switch
            {
                0 => null,
                1 => snapshot[0],
                _ => snapshot[WrapIndex(0, direction, snapshot.Length)]
            };
            IsOpen = true;
            _store.OpenEditorSwitcher();
            return true;
        }

        if (Editors.Length > 0)
        {
            var currentIndex = SelectedEditor is { } current ? Array.IndexOf(Editors, current) : 0;
            if (currentIndex < 0)
                currentIndex = 0;

            SelectedEditor = Editors[WrapIndex(currentIndex, direction, Editors.Length)];
        }

        return true;
    }

    internal void Commit()
    {
        var selected = SelectedEditor;
        _store.CloseOverlay();
        if (selected is not null && _editors.Tabs.Contains(selected))
            _editors.SelectTab(selected);
    }

    internal Task ActivateToolWindowAsync(ToolWindowItemViewModel tool)
    {
        Cancel();
        _toolWindows.Show(tool.Id);
        return Task.CompletedTask;
    }

    internal void Cancel() => _store.CloseOverlay();

    private void ApplyOverlayState(WorkbenchState state)
    {
        if (state.Overlay.Value is EditorSwitcherOverlay)
            return;

        if (IsOpen)
        {
            IsOpen = false;
            SelectedEditor = null;
            Editors = [];
            ToolWindows = [];
        }
    }

    private static int WrapIndex(int index, int delta, int count) =>
        ((index + delta) % count + count) % count;

    public void Dispose() => _subscription.Dispose();
}
