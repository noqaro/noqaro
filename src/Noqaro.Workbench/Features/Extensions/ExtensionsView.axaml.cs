using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using Noqaro.Controls.Markdown;
using Noqaro.Workbench.Features.TextEditor;
using Noqaro.Workbench.Runtime;

namespace Noqaro.Workbench.Features.Extensions;

public partial class ExtensionsView : UserControl
{
    private const double StackedMasterBreakpoint = 720;
    private bool _isStacked;

    public ExtensionsView()
    {
        InitializeComponent();
        ContentMarkdownView.SyntaxHighlighter = DefaultMarkdownSyntaxHighlighter.Instance;
        WorkspaceGrid.SizeChanged += OnWorkspaceGridSizeChanged;
        ContentMarkdownView.LinkActivated += OnMarkdownLinkActivated;
        AddHandler(DragDrop.DropEvent, OnDrop);
    }


    private ExtensionsViewModel? ViewModel => DataContext as ExtensionsViewModel;

    private void OnMarkdownLinkActivated(object? sender, MarkdownLinkEventArgs e)
    {
        if (e.Url.StartsWith('#'))
            ContentMarkdownView.ScrollToAnchor(e.Url);
        else
            ExtensionOverviewViewModel.TryOpenHttpsUrl(e.Url);
    }

    private void OnDrop(object? sender, DragEventArgs e)
    {
        if (ViewModel is not { } vm)
            return;

        var items = e.DataTransfer.TryGetFiles();
        if (items is null)
            return;

        foreach (var item in items)
        {
            if (item.TryGetLocalPath() is { Length: > 0 } localPath)
            {
                vm.HandleDroppedLocalPathAsync(localPath).ObserveBackground();
                e.Handled = true;
                break;
            }
        }
    }

    private void OnWorkspaceGridSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        var shouldStack = e.NewSize.Width > 0 && e.NewSize.Width < StackedMasterBreakpoint;
        if (shouldStack == _isStacked)
            return;

        _isStacked = shouldStack;
        if (_isStacked)
        {
            WorkspaceGrid.ColumnDefinitions = ColumnDefinitions.Parse("*");
            WorkspaceGrid.RowDefinitions = RowDefinitions.Parse("220,*");
            WorkspaceSplitter.IsVisible = false;
            MasterBorder.BorderThickness = new Thickness(0, 0, 0, 1);
            Grid.SetRow(DetailHost, 1);
            Grid.SetColumn(DetailHost, 0);
        }
        else
        {
            WorkspaceGrid.ColumnDefinitions = ColumnDefinitions.Parse("312,*");
            WorkspaceGrid.RowDefinitions = RowDefinitions.Parse("*");
            WorkspaceSplitter.IsVisible = true;
            MasterBorder.BorderThickness = new Thickness(0, 0, 1, 0);
            Grid.SetRow(DetailHost, 0);
            Grid.SetColumn(DetailHost, 1);
        }
    }
}
