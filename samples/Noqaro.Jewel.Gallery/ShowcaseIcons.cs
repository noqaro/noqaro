using Noqaro.Jewel.Icons;

namespace Noqaro.Jewel.Gallery;

public static class ShowcaseIcons
{
    private static IconKey Key(string relPath, bool hasDark = true)
    {
        var light = $"avares://Noqaro.Jewel.Gallery/Assets/Icons/{relPath}";
        var dark = hasDark
            ? $"avares://Noqaro.Jewel.Gallery/Assets/Icons/{relPath.Replace(".svg", "_dark.svg", StringComparison.Ordinal)}"
            : null;
        return new IconKey(light, dark);
    }

    public static IconKey ComponentsMenu { get; } = Key("structure.svg");
    public static IconKey JewelLogo { get; } = Key("jewel-logo.svg", hasDark: false);
    public static IconKey GitHub { get; } = Key("github.svg");
    public static IconKey Markdown { get; } = Key("markdown.svg");
    public static IconKey ThemeDark { get; } = Key("darkTheme.svg");
    public static IconKey ThemeLight { get; } = Key("lightTheme.svg");
    public static IconKey ThemeLightWithLightHeader { get; } = Key("lightWithLightHeaderTheme.svg");
    public static IconKey ThemeSystem { get; } = Key("systemTheme.svg");
    public static IconKey Welcome { get; } = Key("meetNewUi.svg");
    public static IconKey Kotlin { get; } = Key("kotlin.svg");

    public static class Components
    {
        public static IconKey Badge { get; } = Key("components/badge.svg");
        public static IconKey Banners { get; } = Key("components/banners.svg");
        public static IconKey Borders { get; } = Key("components/borders.svg");
        public static IconKey Brush { get; } = Key("components/brush.svg");
        public static IconKey Button { get; } = Key("components/button.svg");
        public static IconKey Checkbox { get; } = Key("components/checkBox.svg");
        public static IconKey ComboBox { get; } = Key("components/comboBox.svg");
        public static IconKey GotIt { get; } = Key("components/balloon.svg");
        public static IconKey Links { get; } = Key("components/links.svg");
        public static IconKey Menu { get; } = Key("components/menu.svg");
        public static IconKey ProgressBar { get; } = Key("components/progressbar.svg");
        public static IconKey RadioButton { get; } = Key("components/radioButton.svg");
        public static IconKey Scrollbar { get; } = Key("components/scrollbar.svg");
        public static IconKey SegmentedControls { get; } = Key("components/segmentedControl.svg");
        public static IconKey Slider { get; } = Key("components/slider.svg");
        public static IconKey SplitLayout { get; } = Key("components/splitLayout.svg");
        public static IconKey Tabs { get; } = Key("components/tabs.svg");
        public static IconKey TextArea { get; } = Key("components/textArea.svg");
        public static IconKey TextField { get; } = Key("components/textField.svg");
        public static IconKey Toolbar { get; } = Key("components/toolbar.svg");
        public static IconKey Tooltip { get; } = Key("components/tooltip.svg");
        public static IconKey Tree { get; } = Key("components/tree.svg");
        public static IconKey Typography { get; } = Key("components/typography.svg");
        public static IconKey SpeedSearch { get; } = Key("components/speedSearch.svg");
        public static IconKey OnOffButton { get; } = Key("components/onOffButton.svg");
    }
}
