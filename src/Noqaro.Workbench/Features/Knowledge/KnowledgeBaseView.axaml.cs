using System.Collections.Concurrent;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Noqaro.Resvg.Avalonia;
using Noqaro.Controls.Markdown;
using Noqaro.Extensibility;
using Noqaro.Jewel.Icons;
using Noqaro.Workbench.Features.TextEditor;
using R3;

namespace Noqaro.Workbench.Features.Knowledge;

internal sealed partial class KnowledgeBaseView : UserControl
{
    private IDisposable? _anchorSub;
    private IDisposable? _revealTocSub;
    private KnowledgeBaseViewModel? _vm;
    private KnowledgeImageLightboxView? _activeLightbox;

    public KnowledgeBaseView()
    {
        InitializeComponent();
        MarkdownView.SyntaxHighlighter = DefaultMarkdownSyntaxHighlighter.Instance;
        MarkdownView.ResourceResolver = new KnowledgeResourceResolver(this);
        MarkdownView.IconProvider = KnowledgeIconProvider.Instance;
        MarkdownView.ImageActivated += OnImageActivated;
    }

    protected override void OnDetachedFromVisualTree(Avalonia.VisualTreeAttachmentEventArgs e)
    {
        _activeLightbox?.Close();
        _activeLightbox = null;
        base.OnDetachedFromVisualTree(e);
    }

    private void OnImageActivated(object? sender, MarkdownImageEventArgs e)
    {
        _activeLightbox?.Close();
        string? title = !string.IsNullOrWhiteSpace(e.Caption) ? e.Caption : e.Alt;
        _activeLightbox = KnowledgeImageLightboxView.TryShow(
            this,
            e.CreateViewport(),
            title,
            onClosed: () =>
            {
                _activeLightbox = null;
                MarkdownView.Focus();
            });
        if (_activeLightbox is not null)
            e.Handled = true;
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);

        if (_vm is not null)
            _vm.PropertyChanged -= OnViewModelPropertyChanged;
        _anchorSub?.Dispose();
        _revealTocSub?.Dispose();

        _vm = DataContext as KnowledgeBaseViewModel;
        if (_vm is null)
            return;

        _vm.PropertyChanged += OnViewModelPropertyChanged;
        _anchorSub = _vm.ScrollToAnchorRequested.Subscribe(anchor => MarkdownView.ScrollToAnchor(anchor));
        _revealTocSub = _vm.RevealTocNodeRequested.Subscribe(ScheduleRevealTocNode);
        SyncSidebarLayout(_vm.IsSidebarVisible);
        UpdateOutlineVisibility();

        if (_vm.TocGroups.Select(g => g.SelectedNode).FirstOrDefault(n => n is not null) is { } initialNode)
            ScheduleRevealTocNode(initialNode);
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        UpdateOutlineVisibility();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (_vm is null)
            return;

        if (e.KeyModifiers == KeyModifiers.Alt && e.Key == Key.Left && _vm.GoBackCommand.CanExecute(null))
        {
            _vm.GoBackCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.KeyModifiers == KeyModifiers.Alt && e.Key == Key.Right && _vm.GoForwardCommand.CanExecute(null))
        {
            _vm.GoForwardCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.F)
        {
            _vm.IsFindBarOpen = true;
            FindBox.Focus();
            FindBox.SelectAll();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && _vm.IsFindBarOpen)
        {
            _vm.IsFindBarOpen = false;
            e.Handled = true;
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_vm is null)
            return;

        if (e.PropertyName == nameof(KnowledgeBaseViewModel.IsSidebarVisible))
            SyncSidebarLayout(_vm.IsSidebarVisible);
        else if (e.PropertyName is nameof(KnowledgeBaseViewModel.HasOutline) or nameof(KnowledgeBaseViewModel.IsMissingTopic))
            UpdateOutlineVisibility();
        else if (e.PropertyName == nameof(KnowledgeBaseViewModel.Document))
            ArticleScrollViewer.Offset = default;
        else if (e.PropertyName == nameof(KnowledgeBaseViewModel.IsFindBarOpen) && _vm.IsFindBarOpen)
        {
            FindBox.Focus();
            FindBox.SelectAll();
        }
    }

    private void ScheduleRevealTocNode(KnowledgeTocNodeVm node)
    {
        Dispatcher.UIThread.Post(() => RevealTocNode(node), DispatcherPriority.Loaded);
    }

    private void RevealTocNode(KnowledgeTocNodeVm node)
    {
        if (_vm is null || !_vm.IsSidebarVisible || _vm.IsSearching)
            return;

        foreach (TreeViewItem item in TocScrollViewer.GetVisualDescendants().OfType<TreeViewItem>())
        {
            if (ReferenceEquals(item.DataContext, node))
            {
                if (!item.IsSelected)
                    item.IsSelected = true;
                item.BringIntoView();
                return;
            }
        }
    }

    private void SyncSidebarLayout(bool visible)
    {
        if (RootDock.Children.Count < 2)
            return;

        if (visible && ReferenceEquals(RootDock.Children[1], RightPane))
        {
            RootDock.Children.RemoveAt(1);
            MainSplitLayout.Second = RightPane;
            RootDock.Children.Add(MainSplitLayout);
        }
        else if (!visible && ReferenceEquals(RootDock.Children[1], MainSplitLayout))
        {
            RootDock.Children.RemoveAt(1);
            MainSplitLayout.Second = null;
            RootDock.Children.Add(RightPane);
        }
    }

    private void UpdateOutlineVisibility() =>
        OutlineSidebar.IsVisible = Bounds.Width >= 1020 && _vm is { HasOutline: true, IsMissingTopic: false };

    private void OnLinkActivated(object? sender, MarkdownLinkEventArgs e) =>
        _vm?.ActivateLink(e.Url);

    private void OnFindPrevClick(object? sender, RoutedEventArgs e) => MarkdownView.FindPrevious();

    private void OnFindNextClick(object? sender, RoutedEventArgs e) => MarkdownView.FindNext();

    private void OnFindBoxKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            if (e.KeyModifiers.HasFlag(KeyModifiers.Shift))
                MarkdownView.FindPrevious();
            else
                MarkdownView.FindNext();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && _vm is not null)
        {
            _vm.IsFindBarOpen = false;
            e.Handled = true;
        }
    }

    private sealed class KnowledgeResourceResolver(KnowledgeBaseView ownerView) : IMarkdownResourceResolver
    {
        public ValueTask<MarkdownResourceData?> ResolveAsync(
            string uri,
            bool isDarkTheme,
            CancellationToken cancellationToken = default)
        {
            if (ownerView._vm is null || string.IsNullOrWhiteSpace(uri))
                return ValueTask.FromResult<MarkdownResourceData?>(null);

            int hashIdx = uri.IndexOf('#');
            string cleanPath = (hashIdx >= 0 ? uri[..hashIdx] : uri).Trim();
            if (cleanPath.StartsWith("./", StringComparison.Ordinal))
                cleanPath = cleanPath[2..];

            Stream? stream = ownerView._vm.TryOpenActiveAsset(cleanPath);
            if (stream is null)
                return ValueTask.FromResult<MarkdownResourceData?>(null);

            bool isSvg = cleanPath.EndsWith(".svg", StringComparison.OrdinalIgnoreCase);
            return ValueTask.FromResult<MarkdownResourceData?>(new MarkdownResourceData(stream, isSvg));
        }
    }

    private sealed class KnowledgeIconProvider : IMarkdownIconProvider
    {
        public static KnowledgeIconProvider Instance { get; } = new();

        private static readonly ConcurrentDictionary<(string Name, bool IsDark), IImage?> Cache = new();

        public IImage? ResolveIcon(string name, bool isDarkTheme)
        {
            if (string.IsNullOrWhiteSpace(name))
                return null;

            return Cache.GetOrAdd((name.Trim(), isDarkTheme), static key =>
            {
                if (!Enum.TryParse<IntellijIcon>(key.Name, ignoreCase: true, out var icon) || icon == 0)
                    return null;

                if (AllIconsKeys.FromIndex((int)icon) is not { } iconKey)
                    return null;

                var uri = iconKey.ResolveUri(key.IsDark);
                if (!AssetLoader.Exists(uri))
                    return null;

                try
                {
                    using var stream = AssetLoader.Open(uri);
                    return ResvgImage.TryLoad(stream);
                }
                catch
                {
                    return null;
                }
            });
        }
    }
}
