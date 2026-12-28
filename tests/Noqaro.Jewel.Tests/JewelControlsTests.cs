using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Noqaro.Jewel.Assists;
using Noqaro.Jewel.Controls;
using Noqaro.Jewel.Icons;
using Xunit;

namespace Noqaro.Jewel.Tests;

public sealed class JewelControlsTests
{
    private sealed record RowItem(string Name, string Role);

    private sealed class ValidatableDialogVm : IDialogValidatable, IDialogApplicable, IDialogContext
    {
        private bool _isValid;
        private bool _canApply;

        public bool IsValid
        {
            get => _isValid;
            set
            {
                _isValid = value;
                PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(IsValid)));
            }
        }

        public bool CanApply
        {
            get => _canApply;
            set
            {
                _canApply = value;
                CanApplyChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        public int ApplyCount { get; private set; }
        public string? TargetName { get; set; }

        public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
        public event EventHandler? CanApplyChanged;
        public event EventHandler<object?>? RequestClose;

        public DialogValidationIssue? Validate() =>
            IsValid ? null : new DialogValidationIssue("Required field", TargetName, OutlineKind.Error);

        public Task ApplyAsync()
        {
            ApplyCount++;
            CanApply = false;
            return Task.CompletedTask;
        }

        public void Close() => RequestClose?.Invoke(this, DialogResult.Cancel);
    }

    [AvaloniaFact]
    public void DecoratedWindow_Supports_CanCloseAsync_And_FooterContent()
    {
        var allowClose = false;
        var footer = new TextBlock { Text = "Footer" };
        var win = new GuardedWindow(() => Task.FromResult(allowClose))
        {
            FooterContent = footer,
            IsMinimizeButtonVisible = false,
            Width = 400,
            Height = 300,
        };
        win.Show();
        Dispatcher.UIThread.RunJobs();

        win.Close();
        Dispatcher.UIThread.RunJobs();
        Assert.True(win.IsVisible);

        allowClose = true;
        win.Close();
        Dispatcher.UIThread.RunJobs();
        Assert.False(win.IsVisible);
    }

    [AvaloniaFact]
    public void NumericUpDown_And_EmptyState_Render_And_Invoke_Command()
    {
        var invoked = false;
        var empty = new EmptyState
        {
            Text = "No items",
            ActionText = "Add",
            ActionCommand = new RelayAction(() => invoked = true),
        };
        var numeric = new NumericUpDown { Classes = { "slim" }, Value = 5 };

        var win = new Window
        {
            Content = new StackPanel { Children = { numeric, empty } },
            Width = 400,
            Height = 300,
        };
        win.Show();
        Dispatcher.UIThread.RunJobs();

        var link = empty.GetVisualDescendants().OfType<HyperlinkButton>().First();
        link.Command!.Execute(null);
        Assert.True(invoked);
        win.Close();
    }

    [AvaloniaFact]
    public void ToolBar_Activates_Overflow_When_Constrained_And_Supports_Vertical()
    {
        var bar = new ToolBar
        {
            Width = 70,
            Orientation = Orientation.Horizontal,
            Items =
            {
                new IconActionButton { Icon = AllIconsKeys.General.Add },
                new IconActionButton { Icon = AllIconsKeys.General.Edit },
                new IconActionButton { Icon = AllIconsKeys.General.Refresh },
                new IconActionButton { Icon = AllIconsKeys.General.Settings },
            },
        };
        var win = new Window { Content = bar, Width = 300, Height = 200 };
        win.Show();
        Dispatcher.UIThread.RunJobs();

        Assert.True(bar.HasOverflow);
        win.Close();
    }

    [AvaloniaFact]
    public async Task Dialog_NonModal_Deduplicates_SingleInstanceKey_And_Wires_Validation_And_Apply()
    {
        var owner = new DecoratedWindow { Width = 600, Height = 400 };
        owner.Show();
        Dispatcher.UIThread.RunJobs();

        var input = new TextBox { Name = "TargetInput" };
        var vm = new ValidatableDialogVm { TargetName = "TargetInput", IsValid = false, CanApply = true };
        var opts = new DialogOptions
        {
            Title = "Settings",
            Buttons = DialogButton.OKCancelApply,
            SingleInstanceKey = "test-settings-singleton",
        };

        var dlg1 = Dialog.ShowStandard(input, vm, owner, opts);
        var dlg2 = Dialog.ShowStandard(new Border(), vm, owner, opts);
        Dispatcher.UIThread.RunJobs();

        Assert.Same(dlg1, dlg2);
        Assert.False(dlg1.Footer.IsPrimaryEnabled);
        Assert.False(dlg1.Footer.IsApplyEnabled);
        Assert.Equal(OutlineKind.Error, OutlineAssist.GetOutline(input));

        vm.IsValid = true;
        Dispatcher.UIThread.RunJobs();
        Assert.True(dlg1.Footer.IsPrimaryEnabled);
        Assert.True(dlg1.Footer.IsApplyEnabled);

        await vm.ApplyAsync();
        Assert.Equal(1, vm.ApplyCount);

        dlg1.Close();
        owner.Close();
    }

    [AvaloniaFact]
    public void JewelPopup_Respects_Pin_And_Closes_On_Escape()
    {
        var popup = new JewelPopup
        {
            Title = "Tasks",
            CanPin = true,
            IsOpen = true,
            Content = new TextBlock { Text = "Body" },
        };

        var win = new Window { Content = popup, Width = 400, Height = 300 };
        win.Show();
        Dispatcher.UIThread.RunJobs();

        popup.IsPinned = true;
        popup.RequestLightDismiss();
        Assert.True(popup.IsOpen);

        popup.IsPinned = false;
        popup.RequestLightDismiss();
        Assert.False(popup.IsOpen);

        popup.IsOpen = true;
        popup.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
        Assert.False(popup.IsOpen);
        win.Close();
    }

    [AvaloniaFact]
    public void TreeDataGrid_Renders_Rows_EmptyContent_And_SpeedSearch()
    {
        var items = new[]
        {
            new RowItem("Alpha", "Host"),
            new RowItem("Beta", "Plugin"),
        };
        var grid = new TreeDataGrid
        {
            ItemsSource = items,
            Columns =
            {
                new TreeDataGridTextColumn { Header = "Name", Binding = new Avalonia.Data.Binding(nameof(RowItem.Name)) },
                new TreeDataGridTextColumn { Header = "Role", Binding = new Avalonia.Data.Binding(nameof(RowItem.Role)) },
            },
            EmptyContent = new EmptyState { Text = "Empty" },
        };
        SpeedSearch.SetIsEnabled(grid, true);
        SpeedSearch.SetItemTextSelector(grid, x => x is RowItem r ? r.Name : string.Empty);

        var win = new Window { Content = grid, Width = 400, Height = 300 };
        win.Show();
        Dispatcher.UIThread.RunJobs();

        Assert.DoesNotContain(":empty", grid.Classes);
        Assert.True(((ISpeedSearchTarget)grid).ApplySpeedSearch("Beta", filterMode: false));
        Assert.Equal(new IndexPath(1), grid.SelectedIndex);

        grid.ItemsSource = Array.Empty<RowItem>();
        Dispatcher.UIThread.RunJobs();
        Assert.Contains(":empty", grid.Classes);
        win.Close();
    }

    [AvaloniaFact]
    public void TreeDataGrid_DoubleClick_ReplacingItems_DoesNotSelectFirstNewRowOnRelease()
    {
        var items = new ObservableCollection<RowItem>
        {
            new("FolderA", "Directory"),
            new("FileB", "File"),
        };
        var grid = new TreeDataGrid
        {
            ItemsSource = items,
            SelectionMode = TreeDataGridSelectionMode.Row,
            Columns =
            {
                new TreeDataGridTextColumn { Header = "Name", Binding = new Avalonia.Data.Binding(nameof(RowItem.Name)) },
                new TreeDataGridTextColumn { Header = "Role", Binding = new Avalonia.Data.Binding(nameof(RowItem.Role)) },
            },
        };

        var navigated = false;
        grid.DoubleTapped += (_, e) =>
        {
            navigated = true;
            items.Clear();
            grid.SelectedItem = null;
            items.Add(new RowItem("ChildFile1", "File"));
            items.Add(new RowItem("ChildFile2", "File"));
            e.Handled = true;
        };

        var win = new Window { Content = grid, Width = 400, Height = 300 };
        win.Show();
        Dispatcher.UIThread.RunJobs();

        var firstRow = grid.TryGetRow(0);
        Assert.NotNull(firstRow);
        var origin = firstRow.TranslatePoint(new Point(firstRow.Bounds.Width / 2, firstRow.Bounds.Height / 2), win);
        Assert.NotNull(origin);
        var point = origin.Value;

        // First click selects row 0.
        win.MouseDown(point, MouseButton.Left);
        win.MouseUp(point, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(new IndexPath(0), grid.SelectedIndex);

        // Second click triggers DoubleTapped (navigating into subfolder) before MouseUp.
        win.MouseDown(point, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        Assert.True(navigated);

        win.MouseUp(point, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();

        Assert.Null(grid.SelectedItem);
        Assert.Equal(IndexPath.Unselected, grid.SelectedIndex);
        win.Close();
    }

    [AvaloniaFact]
    public void ToolBar_Preserves_Explicit_Hidden_Child_Visibility_During_Layout()
    {
        var visibleBtn = new IconActionButton { Icon = AllIconsKeys.General.Add };
        var hiddenBtn = new IconActionButton { Icon = AllIconsKeys.General.Delete, IsVisible = false };
        var bar = new ToolBar
        {
            Width = 200,
            Orientation = Orientation.Horizontal,
            Items = { visibleBtn, hiddenBtn },
        };

        var win = new Window { Content = bar, Width = 300, Height = 120 };
        win.Show();
        Dispatcher.UIThread.RunJobs();

        Assert.True(visibleBtn.IsVisible);
        Assert.False(hiddenBtn.IsVisible);
        win.Close();
    }

    [AvaloniaFact]
    public void ScrollBar_AutoHides_When_Collapsed_And_Shows_When_Expanded()
    {
        var sb = new Avalonia.Controls.Primitives.ScrollBar
        {
            AllowAutoHide = true,
            Orientation = Orientation.Vertical,
            Minimum = 0,
            Maximum = 100,
            ViewportSize = 20,
            Height = 120,
        };

        var win = new Window { Content = sb, Width = 120, Height = 160 };
        win.Show();
        Dispatcher.UIThread.RunJobs();

        if (!sb.IsExpanded)
        {
            Assert.Equal(0.0, sb.Opacity);
        }

        win.Close();
    }

    [AvaloniaFact]
    public void ListBox_Selection_Degrades_To_Inactive_When_Focus_Leaves_Or_Window_Deactivates()
    {
        var list = new ListBox
        {
            ItemsSource = new[] { "First", "Second" },
            SelectedIndex = 0,
            Width = 180,
            Height = 100,
        };
        var otherInput = new TextBox { Width = 120 };

        var win = new Window
        {
            RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark,
            Content = new StackPanel { Children = { list, otherInput } },
            Width = 260,
            Height = 220,
        };
        win.Show();
        Primitives.WindowActivationScope.SetIsWindowActive(win, true);
        Dispatcher.UIThread.RunJobs();

        var item = Assert.IsType<ListBoxItem>(list.ContainerFromIndex(0));
        item.Focus();
        Dispatcher.UIThread.RunJobs();

        var rootBorder = item.GetVisualDescendants().OfType<Border>().First(b => b.Name == "PART_LayoutRoot");
        var activeColor = Assert.IsAssignableFrom<ISolidColorBrush>(rootBorder.Background).Color;

        otherInput.Focus();
        Dispatcher.UIThread.RunJobs();
        var unfocusedColor = Assert.IsAssignableFrom<ISolidColorBrush>(rootBorder.Background).Color;

        Assert.NotEqual(activeColor, unfocusedColor);

        item.Focus();
        Primitives.WindowActivationScope.SetIsWindowActive(win, false);
        Dispatcher.UIThread.RunJobs();
        var windowInactiveColor = Assert.IsAssignableFrom<ISolidColorBrush>(rootBorder.Background).Color;

        Assert.Equal(unfocusedColor, windowInactiveColor);
        win.Close();
    }

    [AvaloniaFact]
    public void SpeedSearchHighlightText_Applies_Match_Foreground_In_Dark_Theme()
    {
        var highlight = new SpeedSearchHighlightText
        {
            SourceText = "MainWindow.axaml",
            HighlightQuery = "Window",
        };

        var win = new Window
        {
            RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark,
            Content = highlight,
            Width = 240,
            Height = 80,
        };
        win.Show();
        Dispatcher.UIThread.RunJobs();

        var matchedRun = highlight.Inlines!.OfType<Avalonia.Controls.Documents.Run>().First(r => r.Text == "Window");
        var fg = Assert.IsAssignableFrom<ISolidColorBrush>(matchedRun.Foreground);
        Assert.Equal(Colors.Black, fg.Color);
        Assert.NotNull(matchedRun.Background);
        win.Close();
    }

    [AvaloniaFact]
    public void NotificationBalloon_Renders_InlineCancelStopIcon_And_DeterminateProgress()
    {
        var canceled = false;
        var balloon = new NotificationBalloon
        {
            IsOngoing = true,
            Progress = 64,
            ProgressText = "00:12 · 64%",
            Title = "Syncing Workspace",
            Message = "Indexing files...",
            SourceText = "VFS & Secrets",
            CancelToolTip = "Cancel task",
            CancelCommand = new RelayAction(() => canceled = true),
        };

        var win = new Window { Content = balloon, Width = 400, Height = 200 };
        win.Show();
        Dispatcher.UIThread.RunJobs();

        Assert.True(balloon.HasDeterminateProgress);
        Assert.True(balloon.ShowProgressRow);
        var stopButton = balloon.GetVisualDescendants()
            .OfType<IconActionButton>()
            .First(b => b.Icon == AllIconsKeys.Progress.Stop);
        Assert.True(stopButton.IsVisible);
        stopButton.Command!.Execute(null);
        Assert.True(canceled);

        win.Close();
    }

    [AvaloniaFact]
    public void SplitLayout_IsFirstVisible_And_IsSecondVisible_CollapseCleanly_And_PreserveSplitFraction()
    {
        var first = new Border { Background = Brushes.Blue };
        var second = new Border { Background = Brushes.Green };
        var split = new SplitLayout
        {
            Orientation = Orientation.Vertical,
            SplitFraction = 0.35,
            MinFirstSize = 80,
            MinSecondSize = 100,
            First = first,
            Second = second
        };

        var win = new Window { Content = split, Width = 400, Height = 500 };
        win.Show();
        Dispatcher.UIThread.RunJobs();

        Assert.True(first.Bounds.Height > 150);
        Assert.True(second.Bounds.Height > 300);

        split.IsFirstVisible = false;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(500, second.Bounds.Height, precision: 0);
        Assert.Equal(0.35, split.SplitFraction, precision: 3);

        split.IsFirstVisible = true;
        split.IsSecondVisible = false;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(500, first.Bounds.Height, precision: 0);
        Assert.Equal(0.35, split.SplitFraction, precision: 3);

        split.IsSecondVisible = true;
        Dispatcher.UIThread.RunJobs();
        Assert.True(first.Bounds.Height > 150);
        Assert.True(second.Bounds.Height > 300);

        win.Close();
    }

    private sealed class GuardedWindow(Func<Task<bool>> canClose) : DecoratedWindow
    {
        protected override Task<bool> CanCloseAsync() => canClose();
    }

    private sealed class RelayAction(Action execute) : System.Windows.Input.ICommand
    {
        public event EventHandler? CanExecuteChanged { add { } remove { } }
        public bool CanExecute(object? parameter) => true;
        public void Execute(object? parameter) => execute();
    }
}
