using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Noqaro.Workbench.Runtime;
using Noqaro.Jewel.Assists;
using Noqaro.Jewel.Controls;
using Noqaro.Jewel.Icons;

namespace Noqaro.Workbench.Features.CommandPalette;

public partial class CommandPalette : UserControl
{
    private readonly MenuFlyout _historyFlyout = new() { Placement = PlacementMode.BottomEdgeAlignedLeft };
    private readonly GotItFlyout _tipsFlyout = new()
    {
        BalloonPlacement = GotItPlacement.Bottom,
        IconKey = AllIconsKeys.Actions.RealIntentionBulb
    };

    public CommandPalette()
    {
        InitializeComponent();
        SearchBox.AddHandler(KeyDownEvent, OnSearchBoxKeyDown, RoutingStrategies.Tunnel);

        _historyFlyout.Opening += OnHistoryFlyoutOpening;
        _historyFlyout.Closed += (_, _) => FocusSearchBox();
        SearchBoxAssist.SetHistoryFlyout(SearchBox, _historyFlyout);

        _tipsFlyout.Closed += (_, _) => FocusSearchBox();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Dispatcher.UIThread.Post(() =>
        {
            SearchBox.Focus();
            SearchBox.SelectAll();
        }, DispatcherPriority.Input);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _historyFlyout.Hide();
        _tipsFlyout.Hide();
        base.OnDetachedFromVisualTree(e);
    }

    private CommandPaletteViewModel? ViewModel => DataContext as CommandPaletteViewModel;

    private void FocusSearchBox()
    {
        if (IsVisible)
            Dispatcher.UIThread.Post(() => SearchBox.Focus(), DispatcherPriority.Input);
    }

    private void OnHistoryFlyoutOpening(object? sender, EventArgs e)
    {
        _historyFlyout.Items.Clear();
        if (ViewModel is not { } vm)
            return;

        if (vm.RecentQueries.IsDefaultOrEmpty)
        {
            _historyFlyout.Items.Add(new MenuItem
            {
                Header = vm.HistoryEmptyText,
                IsEnabled = false
            });
            return;
        }

        foreach (var entry in vm.RecentQueries)
        {
            var captured = entry;
            var item = new MenuItem
            {
                Header = captured,
                Icon = new Icon { Key = AllIconsKeys.General.History, IconSize = 14 }
            };
            item.Click += (_, _) =>
            {
                vm.ApplyHistory(captured);
                FocusSearchBox();
            };
            _historyFlyout.Items.Add(item);
        }

        _historyFlyout.Items.Add(new Separator());
        var clearItem = new MenuItem { Header = vm.HistoryClearText };
        clearItem.Click += (_, _) =>
        {
            vm.ClearHistory();
            FocusSearchBox();
        };
        _historyFlyout.Items.Add(clearItem);
    }

    private void OnTipsButtonClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } vm)
            return;

        _tipsFlyout.Header = vm.GotItHeader;
        _tipsFlyout.Text = vm.GotItText;
        _tipsFlyout.ButtonText = vm.GotItButtonText;
        _tipsFlyout.ShowAt(TipsButton);
        e.Handled = true;
    }

    private void OnPrefixChipDeleted(object? sender, RoutedEventArgs e)
    {
        ViewModel?.ClearPrefixLock();
        FocusSearchBox();
        e.Handled = true;
    }

    private void OnPinButtonClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: PaletteEntry entry })
        {
            ViewModel?.TogglePin(entry.Key);
            FocusSearchBox();
            e.Handled = true;
        }
    }

    private void OnSearchBoxKeyDown(object? sender, KeyEventArgs e)
    {
        if (ViewModel is not { } vm)
            return;

        switch (e.Key)
        {
            case Key.Down when !e.KeyModifiers.HasFlag(KeyModifiers.Alt):
                vm.MoveSelection(1);
                ScrollSelectedIntoView(vm);
                e.Handled = true;
                break;
            case Key.Up:
                vm.MoveSelection(-1);
                ScrollSelectedIntoView(vm);
                e.Handled = true;
                break;
            case Key.Tab:
                vm.CycleScope(e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? -1 : 1);
                ScrollSelectedIntoView(vm);
                e.Handled = true;
                break;
            case Key.Back when string.IsNullOrEmpty(SearchBox.Text) && vm.HasPrefixLock:
                vm.ClearPrefixLock();
                e.Handled = true;
                break;
            case Key.Enter:
                vm.ExecuteSelectedAsync().ObserveBackground();
                e.Handled = true;
                break;
            case Key.Escape:
                vm.Dismiss();
                e.Handled = true;
                break;
        }
    }

    private void ScrollSelectedIntoView(CommandPaletteViewModel vm)
    {
        if (vm.SelectedItem is not null)
            ResultsList.ScrollIntoView(vm.SelectedItem);
    }

    private void OnResultsPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (e.InitialPressMouseButton == MouseButton.Left &&
            e.Source is Visual visual &&
            visual.FindAncestorOfType<Button>(includeSelf: true) is null &&
            visual.FindAncestorOfType<ListBoxItem>(includeSelf: true) is not null &&
            ViewModel?.SelectedItem is { } entry)
        {
            ViewModel.ExecuteEntryAsync(entry).ObserveBackground();
            e.Handled = true;
        }
    }

    private void OnListDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (e.Source is Visual visual &&
            visual.FindAncestorOfType<Button>(includeSelf: true) is not null)
        {
            return;
        }

        if (ViewModel?.SelectedItem is { } entry)
            ViewModel.ExecuteEntryAsync(entry).ObserveBackground();
    }
}
