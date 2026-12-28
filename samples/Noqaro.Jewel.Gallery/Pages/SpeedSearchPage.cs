using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Noqaro.Jewel.Assists;
using Noqaro.Jewel.Controls;
using Noqaro.Jewel.Gallery.Controls;

namespace Noqaro.Jewel.Gallery.Pages;

public sealed class SpeedSearchPage : GalleryPageView
{
    public SpeedSearchPage()
        : base(
            "SpeedSearch",
            "Collections & Navigation",
            "列表与树控件聚焦时直接输入字母即可定位或过滤项（Esc 清除）。",
            BuildPlayground(),
            DocsMarkdown)
    {
    }

    private static Control BuildPlayground()
    {
        var symbols = new ObservableCollection<string>
        {
            "ButtonAssist", "OutlineAssist", "SearchBoxAssist", "SpeedSearch",
            "SpeedSearchBar", "JewelBorder", "BalloonBorder", "ClosableTabControl",
            "SegmentedControl", "GotItFlyout", "DecoratedWindow",
        };

        return GallerySectionHelper.PageStack(
            GallerySectionHelper.Section("点击列表后直接键盘输入", GallerySectionHelper.WrapRow(
                GallerySectionHelper.Labeled("跳转定位 (FilterMode=\"False\")", CreateList(symbols, false)),
                GallerySectionHelper.Labeled("容器过滤 (FilterMode=\"True\")", CreateList(symbols, true)))));
    }

    private static ListBox CreateList(ObservableCollection<string> source, bool filterMode)
    {
        var lb = new ListBox
        {
            ItemsSource = source,
            SelectedIndex = 0,
            Width = 230,
            Height = 220,
            ItemTemplate = new FuncDataTemplate<string>((item, _) =>
            {
                var text = new SpeedSearchHighlightText { SourceText = item };
                text[!SpeedSearchHighlightText.HighlightQueryProperty] = text.GetObservable(SpeedSearch.SearchTextProperty).ToBinding();
                return text;
            }),
        };
        SpeedSearch.SetIsEnabled(lb, true);
        SpeedSearch.SetFilterMode(lb, filterMode);
        return lb;
    }

    private const string DocsMarkdown = """
        ### 用法

        ```xaml
        <ListBox ItemsSource="{Binding Symbols}"
                 jewel:SpeedSearch.IsEnabled="True"
                 jewel:SpeedSearch.FilterMode="True">
            <ListBox.ItemTemplate>
                <DataTemplate x:DataType="x:String">
                    <jewel:SpeedSearchHighlightText
                        SourceText="{Binding}"
                        HighlightQuery="{Binding (jewel:SpeedSearch.SearchText), RelativeSource={RelativeSource Self}}" />
                </DataTemplate>
            </ListBox.ItemTemplate>
        </ListBox>
        ```

        > [!NOTE]
        > `FilterMode="True"` 仅切换项容器的 `IsVisible`，不会修改原始 `ItemsSource`。
        """;
}
