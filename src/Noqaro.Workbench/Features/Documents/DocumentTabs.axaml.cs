using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Noqaro.Jewel.Controls;

namespace Noqaro.Workbench.Editors;

public partial class DocumentTabs : UserControl
{
    public DocumentTabs()
    {
        InitializeComponent();

        DocumentTabStrip.AddHandler(ContextRequestedEvent, OnTabContextRequested, RoutingStrategies.Bubble);
        DocumentTabStrip.AddHandler(PointerPressedEvent, OnTabPointerPressed, RoutingStrategies.Bubble);
    }

    private DocumentTabsViewModel? ViewModel => DataContext as DocumentTabsViewModel;

    private void OnTabSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (ViewModel is { IsMutatingSelection: false } model &&
            DocumentTabStrip.SelectedItem is WorkbenchTab tab &&
            !ReferenceEquals(model.SelectedDocument, tab))
        {
            model.SelectDocument(tab);
        }
    }

    private void OnTabClosed(object? sender, TabClosedEventArgs e)
    {
        if (e.Item is WorkbenchTab tab && ViewModel is { } model)
            model.CloseTabCommand.Execute(tab);
    }

    private void OnTabReordered(object? sender, TabReorderedEventArgs e)
    {
        if (ViewModel is not { } model)
            return;

        model.MoveDocument(e.OldIndex, e.NewIndex);
        if (!ReferenceEquals(DocumentTabStrip.SelectedItem, model.SelectedDocument))
            DocumentTabStrip.SelectedItem = model.SelectedDocument;
    }

    private void OnTabPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.Source is not Control source ||
            source.FindAncestorOfType<Button>(includeSelf: true) is not null ||
            source.FindAncestorOfType<AdvancedTabStripItem>(includeSelf: true) is not { DataContext: WorkbenchTab tab } ||
            ViewModel is not { } model)
        {
            return;
        }

        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            model.SelectDocument(tab);
            tab.View.Focus();
        }
    }

    private void OnTabContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (e.Source is not Control source ||
            source.FindAncestorOfType<AdvancedTabStripItem>(includeSelf: true) is not { DataContext: WorkbenchTab tab } anchor ||
            ViewModel is not { } model)
        {
            return;
        }

        var closeItem = new MenuItem { Header = model.Localize(L10n.Keys.CommonClose), Command = model.CloseTabCommand, CommandParameter = tab };
        var closeOthersItem = new MenuItem
        {
            Header = model.Localize(L10n.Keys.EditorMenuCloseOthers),
            Command = model.CloseOtherTabsCommand,
            CommandParameter = tab,
            IsEnabled = model.Documents.Count > 1
        };
        var closeAllItem = new MenuItem { Header = model.Localize(L10n.Keys.EditorMenuCloseAll), Command = model.CloseAllTabsCommand };
        var items = new List<object>();
        if (tab is DocumentTab docTab)
        {
            items.Add(new MenuItem { Header = model.Localize(L10n.Keys.EditorToolbarOpenWith), Command = model.OpenWithCommand, CommandParameter = docTab });
            if (docTab.Resource.Scheme != Noqaro.Extensibility.ResourceScheme.Untitled)
                items.Add(new MenuItem { Header = model.Localize(L10n.Keys.CommandDocumentReload), Command = model.ReloadTabCommand, CommandParameter = docTab });
            items.Add(new Separator());
        }

        items.Add(closeItem);
        items.Add(closeOthersItem);
        items.Add(closeAllItem);

        var menu = new MenuFlyout { ItemsSource = items };
        menu.ShowAt(anchor, showAtPointer: true);
        e.Handled = true;
    }
}
