using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Noqaro.Jewel.Controls;
using Noqaro.Jewel.Gallery.Catalog;

namespace Noqaro.Jewel.Gallery;

public partial class MainWindow : DecoratedWindow
{
    private readonly Dictionary<string, Control> _pageCache = new(StringComparer.Ordinal);
    private GalleryPageDescriptor? _selectedPage;
    private GalleryThemeMode _themeMode = GalleryThemeMode.Dark;
    private bool _suppressSelectionSync;

    public MainWindow()
    {
        InitializeComponent();
        BuildThemeMenu();
        NavSearchBox.TextChanged += (_, _) => RebuildNavigationTree(NavSearchBox.Text);
        NavTree.SelectionChanged += OnNavTreeSelectionChanged;

        RebuildNavigationTree(null);
        ApplyThemeMode(GalleryThemeMode.Dark);
        if (GalleryCatalog.AllPages.Count > 0)
        {
            SelectPage(GalleryCatalog.AllPages[0]);
        }
    }

    public IReadOnlyList<GalleryPageDescriptor> Pages => GalleryCatalog.AllPages;

    public GalleryPageDescriptor? SelectedPage => _selectedPage;

    public Control? CurrentPageView => PageHost.Content as Control;

    public GalleryThemeMode CurrentThemeMode => _themeMode;

    public void SetSearchQuery(string? query) => NavSearchBox.Text = query;

    public void SelectPage(string pageId)
    {
        var match = GalleryCatalog.AllPages.FirstOrDefault(p => string.Equals(p.Id, pageId, StringComparison.OrdinalIgnoreCase));
        if (match is not null)
        {
            SelectPage(match);
        }
    }

    public void SelectPage(GalleryPageDescriptor descriptor)
    {
        _selectedPage = descriptor;
        if (!_pageCache.TryGetValue(descriptor.Id, out var view))
        {
            view = descriptor.Factory();
            _pageCache[descriptor.Id] = view;
        }

        PageHost.Content = view;
        BreadcrumbText.Text = $"{GalleryCatalog.GetCategoryTitle(descriptor.Category)}  /  {descriptor.Title}";

        _suppressSelectionSync = true;
        try
        {
            foreach (var rootObj in NavTree.Items)
            {
                if (rootObj is not TreeViewItem groupItem)
                {
                    continue;
                }

                foreach (var leafObj in groupItem.Items)
                {
                    if (leafObj is TreeViewItem { Tag: GalleryPageDescriptor itemDesc } leafItem &&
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

    public void ApplyThemeMode(GalleryThemeMode mode)
    {
        _themeMode = mode;
        var app = Application.Current;
        switch (mode)
        {
            case GalleryThemeMode.Light:
                if (app is not null)
                {
                    app.RequestedThemeVariant = ThemeVariant.Light;
                }

                RequestedThemeVariant = ThemeVariant.Light;
                TitleBarMode = TitleBarMode.DarkHeader;
                TitleBarGradientStartColor = Color.Parse("#4D3574F0");
                ThemeIcon.Key = ShowcaseIcons.ThemeLight;
                ThemeLabel.Text = "Light";
                break;

            case GalleryThemeMode.LightWithLightHeader:
                if (app is not null)
                {
                    app.RequestedThemeVariant = ThemeVariant.Light;
                }

                RequestedThemeVariant = ThemeVariant.Light;
                TitleBarMode = TitleBarMode.LightHeader;
                TitleBarGradientStartColor = Color.Parse("#263574F0");
                ThemeIcon.Key = ShowcaseIcons.ThemeLightWithLightHeader;
                ThemeLabel.Text = "Light Header";
                break;

            case GalleryThemeMode.System:
                if (app is not null)
                {
                    app.RequestedThemeVariant = ThemeVariant.Default;
                }

                RequestedThemeVariant = ThemeVariant.Default;
                TitleBarMode = TitleBarMode.Auto;
                TitleBarGradientStartColor = Color.Parse("#383574F0");
                ThemeIcon.Key = ShowcaseIcons.ThemeSystem;
                ThemeLabel.Text = "System";
                break;

            default:
                if (app is not null)
                {
                    app.RequestedThemeVariant = ThemeVariant.Dark;
                }

                RequestedThemeVariant = ThemeVariant.Dark;
                TitleBarMode = TitleBarMode.DarkHeader;
                TitleBarGradientStartColor = Color.Parse("#4D3574F0");
                ThemeIcon.Key = ShowcaseIcons.ThemeDark;
                ThemeLabel.Text = "Dark";
                break;
        }
    }

    private void BuildThemeMenu()
    {
        var menu = new MenuFlyout();
        menu.Items.Add(CreateThemeMenuItem("Dark", ShowcaseIcons.ThemeDark, GalleryThemeMode.Dark));
        menu.Items.Add(CreateThemeMenuItem("Light (Dark Header)", ShowcaseIcons.ThemeLight, GalleryThemeMode.Light));
        menu.Items.Add(CreateThemeMenuItem("Light with Light Header", ShowcaseIcons.ThemeLightWithLightHeader, GalleryThemeMode.LightWithLightHeader));
        menu.Items.Add(CreateThemeMenuItem("Sync with OS", ShowcaseIcons.ThemeSystem, GalleryThemeMode.System));
        ThemeSelectorButton.Flyout = menu;
    }

    private MenuItem CreateThemeMenuItem(string label, Icons.IconKey icon, GalleryThemeMode mode)
    {
        var item = new MenuItem
        {
            Header = label,
            Icon = new Icon { Key = icon, IconSize = 16 },
        };
        item.Click += (_, _) => ApplyThemeMode(mode);
        return item;
    }

    private void RebuildNavigationTree(string? filterText)
    {
        var query = filterText?.Trim() ?? string.Empty;
        _suppressSelectionSync = true;
        try
        {
            NavTree.Items.Clear();
            TreeViewItem? selectedNode = null;
            TreeViewItem? firstLeafNode = null;

            foreach (var category in Enum.GetValues<GalleryCategory>())
            {
                var pages = GalleryCatalog.AllPages
                    .Where(p => p.Category == category && MatchesFilter(p, query))
                    .ToList();
                if (pages.Count == 0)
                {
                    continue;
                }

                var groupNode = new TreeViewItem
                {
                    IsExpanded = true,
                    Header = new TextBlock
                    {
                        Text = GalleryCatalog.GetCategoryTitle(category),
                        Classes = { "medium", "info" },
                        FontWeight = FontWeight.SemiBold,
                    },
                };

                foreach (var page in pages)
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
                                new TextBlock { Text = page.Title, VerticalAlignment = VerticalAlignment.Center },
                            },
                        },
                    };
                    ToolTip.SetTip(leaf, $"{page.Title} — {page.Subtitle}");
                    groupNode.Items.Add(leaf);
                    firstLeafNode ??= leaf;
                    if (_selectedPage?.Id == page.Id)
                    {
                        selectedNode = leaf;
                    }
                }

                NavTree.Items.Add(groupNode);
            }

            if (selectedNode is not null)
            {
                NavTree.SelectedItem = selectedNode;
            }
            else if (firstLeafNode is { Tag: GalleryPageDescriptor firstDesc })
            {
                NavTree.SelectedItem = firstLeafNode;
                _selectedPage = firstDesc;
                if (!_pageCache.TryGetValue(firstDesc.Id, out var view))
                {
                    view = firstDesc.Factory();
                    _pageCache[firstDesc.Id] = view;
                }

                PageHost.Content = view;
                BreadcrumbText.Text = $"{GalleryCatalog.GetCategoryTitle(firstDesc.Category)}  /  {firstDesc.Title}";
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
        {
            return;
        }

        if (NavTree.SelectedItem is TreeViewItem { Tag: GalleryPageDescriptor descriptor })
        {
            SelectPage(descriptor);
        }
        else if (NavTree.SelectedItem is TreeViewItem groupNode && groupNode.Items.Count > 0)
        {
            groupNode.IsExpanded = !groupNode.IsExpanded;
        }
    }

    private static bool MatchesFilter(GalleryPageDescriptor page, string query)
    {
        if (string.IsNullOrEmpty(query))
        {
            return true;
        }

        return page.Title.Contains(query, StringComparison.OrdinalIgnoreCase)
            || page.Subtitle.Contains(query, StringComparison.OrdinalIgnoreCase)
            || page.Id.Contains(query, StringComparison.OrdinalIgnoreCase)
            || GalleryCatalog.GetCategoryTitle(page.Category).Contains(query, StringComparison.OrdinalIgnoreCase);
    }
}
