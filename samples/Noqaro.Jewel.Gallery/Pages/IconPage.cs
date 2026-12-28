using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Noqaro.Jewel.Controls;
using Noqaro.Jewel.Gallery.Controls;
using Noqaro.Jewel.Icons;

namespace Noqaro.Jewel.Gallery.Pages;

public sealed class IconPage : GalleryPageView
{
    private static readonly IReadOnlyList<(string FullName, IconKey Key)> AllEntries = LoadIconEntries();

    public IconPage()
        : base(
            "Icon",
            "Foundation",
            $"内置 {AllEntries.Count} 个 ExpUI 矢量图标，支持亮暗自动适配、选中反白与右上角镂空圆点角标。",
            BuildPlayground(),
            DocsMarkdown)
    {
    }

    private static Control BuildPlayground()
    {
        var searchBox = new TextBox
        {
            PlaceholderText = $"搜索 {AllEntries.Count} 个图标 (如 Folder, Pin, Bulb)...",
            Classes = { "search", "clearButton" },
            Width = 280,
        };
        var selectedToggle = new CheckBox { Content = "IsSelected" };
        var badgeToggle = new CheckBox { Content = "BadgeBrush (右上角角标)" };
        var sizeCombo = new ComboBox
        {
            ItemsSource = new[] { 16.0, 20.0, 24.0 },
            SelectedIndex = 0,
            Width = 84,
        };
        var selectedNameBlock = new SelectableTextBlock
        {
            Text = "点击图标查看 AllIconsKeys 路径",
            Classes = { "code", "info" },
        };

        var gridPanel = new WrapPanel { ItemSpacing = 8, LineSpacing = 8 };

        void RefreshGrid()
        {
            gridPanel.Children.Clear();
            var q = searchBox.Text?.Trim() ?? string.Empty;
            var size = sizeCombo.SelectedItem is double d ? d : 16.0;
            var isSelected = selectedToggle.IsChecked == true;
            var hasBadge = badgeToggle.IsChecked == true;

            var matches = AllEntries
                .Where(e => string.IsNullOrEmpty(q) || e.FullName.Contains(q, StringComparison.OrdinalIgnoreCase))
                .Take(84);

            foreach (var entry in matches)
            {
                var icon = new Icon
                {
                    Key = entry.Key,
                    IconSize = size,
                    IsSelected = isSelected,
                };
                if (hasBadge)
                {
                    icon[!Icon.BadgeBrushProperty] = icon.GetResourceObservable("JewelTabDirtyDotBrush").ToBinding();
                }

                var btn = new ToggleButton
                {
                    Classes = { "icon-action" },
                    Width = size + 14,
                    Height = size + 14,
                    IsChecked = isSelected,
                    Content = icon,
                };
                ToolTip.SetTip(btn, entry.FullName);
                btn.Click += (_, _) =>
                {
                    btn.IsChecked = isSelected;
                    selectedNameBlock.Text = $"AllIconsKeys.{entry.FullName}";
                };
                gridPanel.Children.Add(btn);
            }
        }

        searchBox.TextChanged += (_, _) => RefreshGrid();
        selectedToggle.IsCheckedChanged += (_, _) => RefreshGrid();
        badgeToggle.IsCheckedChanged += (_, _) => RefreshGrid();
        sizeCombo.SelectionChanged += (_, _) => RefreshGrid();
        RefreshGrid();

        return GallerySectionHelper.PageStack(
            GallerySectionHelper.Section(
                "图标检索",
                new StackPanel
                {
                    Spacing = 12,
                    Children =
                    {
                        GallerySectionHelper.WrapRow(searchBox, sizeCombo, selectedToggle, badgeToggle),
                        selectedNameBlock,
                        GallerySectionHelper.SurfaceCard(gridPanel, new Thickness(12)),
                    },
                }));
    }

    private static List<(string FullName, IconKey Key)> LoadIconEntries()
    {
        var list = new List<(string, IconKey)>();
        foreach (var nested in typeof(AllIconsKeys).GetNestedTypes(BindingFlags.Public))
        {
            CollectFromType(nested, nested.Name, list);
        }

        return list;
    }

    private static void CollectFromType(Type type, string prefix, List<(string, IconKey)> target)
    {
        foreach (var prop in type.GetProperties(BindingFlags.Public | BindingFlags.Static))
        {
            if (prop.PropertyType == typeof(IconKey) && prop.GetValue(null) is IconKey key)
            {
                target.Add(($"{prefix}.{prop.Name}", key));
            }
        }

        foreach (var child in type.GetNestedTypes(BindingFlags.Public))
        {
            CollectFromType(child, $"{prefix}.{child.Name}", target);
        }
    }

    private const string DocsMarkdown = """
        ### 用法

        ```xaml
        <!-- 标准矢量图标 -->
        <jewel:Icon Key="{x:Static jewel:AllIconsKeys+General.Search}" IconSize="16" />

        <!-- 带右上角透明镂空圆点角标 -->
        <jewel:Icon Key="{x:Static jewel:AllIconsKeys+General.Pin}"
                    BadgeBrush="{DynamicResource JewelTabDirtyDotBrush}" />
        ```

        ### 自定义 SVG

        ```csharp
        public static IconKey Logo { get; } = new(
            "avares://MyApp/Assets/logo.svg",
            "avares://MyApp/Assets/logo_dark.svg");
        ```
        """;
}
