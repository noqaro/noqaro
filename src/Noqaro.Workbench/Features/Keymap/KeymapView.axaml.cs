using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Noqaro.Workbench.Features.Keyboard;
using Noqaro.Workbench.Runtime;

namespace Noqaro.Workbench.Features.Keymap;

public partial class KeymapView : UserControl, IDisposable
{
    private TopLevel? _topLevel;

    public KeymapView()
    {
        InitializeComponent();
    }

    private KeymapViewModel? ViewModel => DataContext as KeymapViewModel;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _topLevel = TopLevel.GetTopLevel(this);
        _topLevel?.AddHandler(KeyDownEvent, OnTopLevelKeyDown, RoutingStrategies.Tunnel);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        DetachKeyHandler();
    }

    private void OnGridDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (ViewModel is { SelectedGroup: { } group })
        {
            group.IsExpanded = !group.IsExpanded;
            return;
        }

        if (ViewModel is { SelectedRow: { } row })
            ViewModel.BeginRecording(row);
    }

    private void OnTopLevelKeyDown(object? sender, KeyEventArgs e)
    {
        if (!IsEffectivelyVisible || ViewModel is not { } vm)
            return;

        if (vm.IsRecordingFilterKeys)
        {
            if (e.Key is Key.Escape or Key.Enter && e.KeyModifiers == KeyModifiers.None)
            {
                vm.IsRecordingFilterKeys = false;
                e.Handled = true;
                return;
            }

            if (AvaloniaKeyMapper.TryToChord(e, out var filterChord) && vm.HandleFilterChord(filterChord))
                e.Handled = true;

            return;
        }

        if (!vm.IsRecordingBinding)
            return;

        if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None)
        {
            vm.CancelRecording();
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None)
        {
            vm.CommitSingleChordIfPendingAsync().ObserveBackground();
            e.Handled = true;
            return;
        }

        if (!AvaloniaKeyMapper.TryToChord(e, out var chord))
            return;

        vm.HandleRecordingChordAsync(chord).ObserveBackground();
        e.Handled = true;
    }

    private void DetachKeyHandler()
    {
        if (_topLevel is not null)
        {
            _topLevel.RemoveHandler(KeyDownEvent, OnTopLevelKeyDown);
            _topLevel = null;
        }
    }

    public void Dispose() => DetachKeyHandler();
}
