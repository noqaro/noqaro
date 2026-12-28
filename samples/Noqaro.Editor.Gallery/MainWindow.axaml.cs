using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Noqaro.Editor.Gallery.Catalog;
using Noqaro.Jewel.Controls;
using Noqaro.Jewel.Icons;

namespace Noqaro.Editor.Gallery;

public enum EditorGalleryThemeMode
{
    Dark,
    Light,
    LightWithLightHeader,
    System
}

public sealed partial class MainWindow : DecoratedWindow
{
    private readonly Dictionary<string, Control> _pageCache = new(StringComparer.Ordinal);
    private EditorGalleryPageDescriptor? _selectedPage;
    private EditorGalleryThemeMode _themeMode = EditorGalleryThemeMode.Dark;
    private bool _suppressSelectionSync;

    public MainWindow()
    {
        InitializeComponent();
        EditorLocalization.Culture = new CultureInfo("zh-Hans");

        BuildCultureMenu();
        BuildThemeMenu();

        NavSearchBox.TextChanged += (_, _) => RebuildNavigationTree(NavSearchBox.Text);
        NavTree.SelectionChanged += OnNavTreeSelectionChanged;

        RebuildNavigationTree(null);
        ApplyThemeMode(EditorGalleryThemeMode.Dark);
        if (EditorGalleryCatalog.AllPages.Count > 0)
            SelectPage(EditorGalleryCatalog.AllPages[0]);
    }

    public IReadOnlyList<EditorGalleryPageDescriptor> Pages => EditorGalleryCatalog.AllPages;
    public EditorGalleryPageDescriptor? SelectedPage => _selectedPage;
    public Control? CurrentPageView => PageHost.Content as Control;
    public EditorGalleryThemeMode CurrentThemeMode => _themeMode;

    public void SetSearchQuery(string? query) => NavSearchBox.Text = query;

    public void SelectPage(string pageId)
    {
        EditorGalleryPageDescriptor? match = EditorGalleryCatalog.AllPages
            .FirstOrDefault(p => string.Equals(p.Id, pageId, StringComparison.OrdinalIgnoreCase));
        if (match is not null)
            SelectPage(match);
    }

    public void SelectPage(EditorGalleryPageDescriptor descriptor)
    {
        _selectedPage = descriptor;
        if (!_pageCache.TryGetValue(descriptor.Id, out Control? view))
        {
            view = descriptor.Factory();
            _pageCache[descriptor.Id] = view;
        }

        PageHost.Content = view;
        BreadcrumbText.Text = $"{EditorGalleryCatalog.GetCategoryTitle(descriptor.Category)}  /  {descriptor.Title}";

        _suppressSelectionSync = true;
        try
        {
            foreach (object? rootObj in NavTree.Items)
            {
                if (rootObj is not TreeViewItem groupItem)
                    continue;

                foreach (object? leafObj in groupItem.Items)
                {
                    if (leafObj is TreeViewItem { Tag: EditorGalleryPageDescriptor itemDesc } leafItem &&
                        itemDesc.Id == descriptor.Id)
                    {
                        groupItem.IsExpanded = true;
                        NavTree.SelectedItem = leafItem;
                        return;
                    }
                }
            }
        }
        finally
        {
            _suppressSelectionSync = false;
        }
    }

    public void ApplyThemeMode(EditorGalleryThemeMode mode)
    {
        _themeMode = mode;
        Application? app = Application.Current;
        switch (mode)
        {
            case EditorGalleryThemeMode.Light:
                if (app is not null) app.RequestedThemeVariant = ThemeVariant.Light;
                RequestedThemeVariant = ThemeVariant.Light;
                TitleBarMode = TitleBarMode.DarkHeader;
                TitleBarGradientStartColor = Color.Parse("#4D3574F0");
                ThemeLabel.Text = "Light";
                break;

            case EditorGalleryThemeMode.LightWithLightHeader:
                if (app is not null) app.RequestedThemeVariant = ThemeVariant.Light;
                RequestedThemeVariant = ThemeVariant.Light;
                TitleBarMode = TitleBarMode.LightHeader;
                TitleBarGradientStartColor = Color.Parse("#263574F0");
                ThemeLabel.Text = "Light Header";
                break;

            case EditorGalleryThemeMode.System:
                if (app is not null) app.RequestedThemeVariant = ThemeVariant.Default;
                RequestedThemeVariant = ThemeVariant.Default;
                TitleBarMode = TitleBarMode.Auto;
                TitleBarGradientStartColor = Color.Parse("#383574F0");
                ThemeLabel.Text = "System";
                break;

            default:
                if (app is not null) app.RequestedThemeVariant = ThemeVariant.Dark;
                RequestedThemeVariant = ThemeVariant.Dark;
                TitleBarMode = TitleBarMode.DarkHeader;
                TitleBarGradientStartColor = Color.Parse("#4D3574F0");
                ThemeLabel.Text = "Dark";
                break;
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        foreach (Control page in _pageCache.Values)
        {
            if (page is IDisposable disposable)
                disposable.Dispose();
        }
        _pageCache.Clear();
        base.OnClosed(e);
    }

    private void BuildCultureMenu()
    {
        var menu = new MenuFlyout();
        menu.Items.Add(CreateCultureItem("简体中文 (zh-Hans)", "zh-Hans", "简体中文"));
        menu.Items.Add(CreateCultureItem("繁體中文 (zh-Hant)", "zh-Hant", "繁體中文"));
        menu.Items.Add(CreateCultureItem("English (en-US)", "en-US", "English"));
        CultureSelectorButton.Flyout = menu;
    }

    private MenuItem CreateCultureItem(string header, string cultureName, string shortLabel)
    {
        var item = new MenuItem
        {
            Header = header,
            Icon = new Icon { Key = AllIconsKeys.CodeInsight.InlayGlobe, IconSize = 16 }
        };
        item.Click += (_, _) =>
        {
            EditorLocalization.Culture = new CultureInfo(cultureName);
            CultureLabel.Text = shortLabel;
        };
        return item;
    }

    private void BuildThemeMenu()
    {
        var menu = new MenuFlyout();
        menu.Items.Add(CreateThemeItem("Dark", EditorGalleryThemeMode.Dark));
        menu.Items.Add(CreateThemeItem("Light (Dark Header)", EditorGalleryThemeMode.Light));
        menu.Items.Add(CreateThemeItem("Light with Light Header", EditorGalleryThemeMode.LightWithLightHeader));
        menu.Items.Add(CreateThemeItem("Sync with OS", EditorGalleryThemeMode.System));
        ThemeSelectorButton.Flyout = menu;
    }

    private MenuItem CreateThemeItem(string label, EditorGalleryThemeMode mode)
    {
        var item = new MenuItem
        {
            Header = label,
            Icon = new Icon { Key = AllIconsKeys.Gutter.Colors, IconSize = 16 }
        };
        item.Click += (_, _) => ApplyThemeMode(mode);
        return item;
    }

    private void RebuildNavigationTree(string? filterText)
    {
        string query = filterText?.Trim() ?? string.Empty;
        _suppressSelectionSync = true;
        try
        {
            NavTree.Items.Clear();
            TreeViewItem? selectedNode = null;
            TreeViewItem? firstLeafNode = null;

            foreach (EditorGalleryCategory category in Enum.GetValues<EditorGalleryCategory>())
            {
                var pages = EditorGalleryCatalog.AllPages
                    .Where(p => p.Category == category && MatchesFilter(p, query))
                    .ToList();
                if (pages.Count == 0)
                    continue;

                var groupNode = new TreeViewItem
                {
                    IsExpanded = true,
                    Header = new TextBlock
                    {
                        Text = EditorGalleryCatalog.GetCategoryTitle(category),
                        Classes = { "medium", "info" },
                        FontWeight = FontWeight.SemiBold
                    }
                };

                foreach (EditorGalleryPageDescriptor page in pages)
                {
                    var leaf = new TreeViewItem
                    {
                        Tag = page,
                        Header = new StackPanel
                        {
                            Orientation = Orientation.Horizontal,
                            Spacing = 8,
                            VerticalAlignment = VerticalAlignment.Center,
                            Children =
                            {
                                new Icon { Key = page.Icon, IconSize = 16, VerticalAlignment = VerticalAlignment.Center },
                                new TextBlock { Text = page.Title, VerticalAlignment = VerticalAlignment.Center }
                            }
                        }
                    };
                    ToolTip.SetTip(leaf, page.Title);
                    groupNode.Items.Add(leaf);
                    firstLeafNode ??= leaf;
                    if (_selectedPage?.Id == page.Id)
                        selectedNode = leaf;
                }

                NavTree.Items.Add(groupNode);
            }

            if (selectedNode is not null)
            {
                NavTree.SelectedItem = selectedNode;
            }
            else if (firstLeafNode is { Tag: EditorGalleryPageDescriptor firstDesc })
            {
                NavTree.SelectedItem = firstLeafNode;
                _selectedPage = firstDesc;
                if (!_pageCache.TryGetValue(firstDesc.Id, out Control? view))
                {
                    view = firstDesc.Factory();
                    _pageCache[firstDesc.Id] = view;
                }

                PageHost.Content = view;
                BreadcrumbText.Text = $"{EditorGalleryCatalog.GetCategoryTitle(firstDesc.Category)}  /  {firstDesc.Title}";
            }
        }
        finally
        {
            _suppressSelectionSync = false;
        }
    }

    private void OnNavTreeSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_suppressSelectionSync)
            return;

        if (NavTree.SelectedItem is TreeViewItem { Tag: EditorGalleryPageDescriptor descriptor })
            SelectPage(descriptor);
        else if (NavTree.SelectedItem is TreeViewItem groupNode && groupNode.Items.Count > 0)
            groupNode.IsExpanded = !groupNode.IsExpanded;
    }

    private static bool MatchesFilter(EditorGalleryPageDescriptor page, string query)
    {
        if (string.IsNullOrEmpty(query))
            return true;

        return page.Title.Contains(query, StringComparison.OrdinalIgnoreCase)
            || page.Keywords.Contains(query, StringComparison.OrdinalIgnoreCase)
            || page.Id.Contains(query, StringComparison.OrdinalIgnoreCase)
            || EditorGalleryCatalog.GetCategoryTitle(page.Category).Contains(query, StringComparison.OrdinalIgnoreCase);
    }
}
