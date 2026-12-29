using Noqaro.Jewel.Gallery.Pages;
using Noqaro.Jewel.Icons;

namespace Noqaro.Jewel.Gallery.Catalog;

public static class GalleryCatalog
{
    public static IReadOnlyList<GalleryPageDescriptor> AllPages { get; } =
    [
        // 1. Foundation
        new("palette-tokens", "Palette & Tokens", "色板、表面层级与同心轮廓", GalleryCategory.Foundation, ShowcaseIcons.Components.Brush, static () => new PaletteTokensPage()),
        new("typography", "Typography", "字体栈与字号样式类", GalleryCategory.Foundation, ShowcaseIcons.Components.Typography, static () => new TypographyPage()),
        new("icons", "Icon", "ExpUI 矢量图标库", GalleryCategory.Foundation, AllIconsKeys.Actions.Highlighting, static () => new IconPage()),

        // 2. Buttons & Links
        new("button", "Button", "主按钮、描边按钮与工具栏按钮", GalleryCategory.ButtonsAndLinks, ShowcaseIcons.Components.Button, static () => new ButtonPage()),
        new("toggle-button", "ToggleButton", "双态/三态切换按钮", GalleryCategory.ButtonsAndLinks, ShowcaseIcons.Components.Toolbar, static () => new ToggleButtonPage()),
        new("dropdown-button", "DropDownButton", "带弹出菜单的下拉按钮", GalleryCategory.ButtonsAndLinks, ShowcaseIcons.Components.Menu, static () => new DropDownButtonPage()),
        new("split-button", "SplitButton", "主次分离按钮与开关变体", GalleryCategory.ButtonsAndLinks, ShowcaseIcons.Components.Button, static () => new SplitButtonPage()),
        new("toolbar", "ToolBar & ActionButtons", "工具栏、图标动作按钮与溢出菜单", GalleryCategory.ButtonsAndLinks, ShowcaseIcons.Components.Toolbar, static () => new ToolBarPage()),
        new("hyperlink-button", "HyperlinkButton", "应用内与外部链接", GalleryCategory.ButtonsAndLinks, ShowcaseIcons.Components.Links, static () => new HyperlinkButtonPage()),

        // 3. Inputs & Selection
        new("textbox", "TextBox", "单行输入、搜索框与密码框", GalleryCategory.InputsAndSelection, ShowcaseIcons.Components.TextField, static () => new TextBoxPage()),
        new("textarea", "TextArea", "多行文本输入域", GalleryCategory.InputsAndSelection, ShowcaseIcons.Components.TextArea, static () => new TextAreaPage()),
        new("combobox", "ComboBox", "非编辑与可编辑下拉框", GalleryCategory.InputsAndSelection, ShowcaseIcons.Components.ComboBox, static () => new ComboBoxPage()),
        new("quick-pick", "QuickPick", "极简无标题栏快速选择器与原地反馈", GalleryCategory.InputsAndSelection, ShowcaseIcons.Components.SpeedSearch, static () => new QuickPickPage()),
        new("checkbox", "CheckBox", "双态与三态复选框", GalleryCategory.InputsAndSelection, ShowcaseIcons.Components.Checkbox, static () => new CheckBoxPage()),
        new("radiobutton", "RadioButton", "互斥单选按钮", GalleryCategory.InputsAndSelection, ShowcaseIcons.Components.RadioButton, static () => new RadioButtonPage()),
        new("toggle-switch", "ToggleSwitch", "胶囊拨动开关", GalleryCategory.InputsAndSelection, ShowcaseIcons.Components.OnOffButton, static () => new ToggleSwitchPage()),
        new("slider", "Slider", "水平与垂直滑块", GalleryCategory.InputsAndSelection, ShowcaseIcons.Components.Slider, static () => new SliderPage()),
        new("segmented-control", "SegmentedControl", "分段单选控制器", GalleryCategory.InputsAndSelection, ShowcaseIcons.Components.SegmentedControls, static () => new SegmentedControlPage()),
        new("chip", "Chip", "动作、多选与单选胶囊", GalleryCategory.InputsAndSelection, ShowcaseIcons.Components.Badge, static () => new ChipPage()),
        new("numeric-empty", "NumericUpDown & EmptyState", "数字微调器与空状态提示", GalleryCategory.InputsAndSelection, ShowcaseIcons.Components.TextField, static () => new NumericAndEmptyStatePage()),

        // 4. Collections & Navigation
        new("listbox", "ListBox", "单选与多选列表", GalleryCategory.CollectionsAndNavigation, ShowcaseIcons.Components.Borders, static () => new ListBoxPage()),
        new("treeview", "TreeView", "层级树视图", GalleryCategory.CollectionsAndNavigation, ShowcaseIcons.Components.Tree, static () => new TreeViewPage()),
        new("treedatagrid", "TreeDataGrid", "树表控件与工具栏装饰器", GalleryCategory.CollectionsAndNavigation, ShowcaseIcons.Components.Tree, static () => new TreeDataGridPage()),
        new("speed-search", "SpeedSearch", "列表与树即时检索", GalleryCategory.CollectionsAndNavigation, ShowcaseIcons.Components.SpeedSearch, static () => new SpeedSearchPage()),
        new("tab-control", "TabControl", "轻量选项卡与导航条", GalleryCategory.CollectionsAndNavigation, ShowcaseIcons.Components.Tabs, static () => new TabControlPage()),
        new("closable-tab-control", "ClosableTabControl", "可关闭、固定与修改态选项卡", GalleryCategory.CollectionsAndNavigation, ShowcaseIcons.Components.Tabs, static () => new ClosableTabControlPage()),
        new("tab-strip", "TabStrip & AdvancedTabStrip", "无内容区标签条、左侧冻结固定区与横向拖拽调序标签条", GalleryCategory.CollectionsAndNavigation, ShowcaseIcons.Components.Tabs, static () => new TabStripPage()),
        new("menu", "Menu & ContextMenu", "顶栏菜单与右键菜单", GalleryCategory.CollectionsAndNavigation, ShowcaseIcons.Components.Menu, static () => new MenuPage()),
        new("compact-menu", "CompactMenu", "汉堡按钮折叠式顶栏主菜单", GalleryCategory.CollectionsAndNavigation, AllIconsKeys.General.WindowsMenu20x20, static () => new CompactMenuPage()),

        // 5. Layout & Window
        new("decorated-window", "DecoratedWindow", "一体化自绘标题栏窗口", GalleryCategory.LayoutAndWindow, ShowcaseIcons.Welcome, static () => new DecoratedWindowPage()),
        new("dialog-popup", "Dialog, MessageBox & JewelPopup", "模态/非模态对话框与瞬态浮层", GalleryCategory.LayoutAndWindow, ShowcaseIcons.Components.GotIt, static () => new DialogAndPopupPage()),
        new("split-layout", "SplitLayout", "可拖拽双栏分割面板", GalleryCategory.LayoutAndWindow, ShowcaseIcons.Components.SplitLayout, static () => new SplitLayoutPage()),
        new("expander-group-header", "Expander & GroupHeader", "折叠面板与分组标题线", GalleryCategory.LayoutAndWindow, ShowcaseIcons.Components.Borders, static () => new ExpanderGroupHeaderPage()),
        new("scroll-viewer", "ScrollViewer", "悬浮滚动视图", GalleryCategory.LayoutAndWindow, ShowcaseIcons.Components.Scrollbar, static () => new ScrollViewerPage()),

        // 6. Feedback & Content
        new("banner", "Banner", "通栏与内嵌提示横幅", GalleryCategory.FeedbackAndContent, ShowcaseIcons.Components.Banners, static () => new BannerPage()),
        new("badge", "Badge", "胶囊徽章、方角徽章与圆点", GalleryCategory.FeedbackAndContent, ShowcaseIcons.Components.Badge, static () => new BadgePage()),
        new("kbd", "Kbd", "键盘快捷键与键帽提示", GalleryCategory.FeedbackAndContent, ShowcaseIcons.Components.TextField, static () => new KbdPage()),
        new("notification-validation", "Notification & Validation", "通知气泡与字段校验提示", GalleryCategory.FeedbackAndContent, ShowcaseIcons.Components.Banners, static () => new NotificationAndValidationPage()),
        new("progress-spinner", "Progress & Spinner", "进度条与环形加载器", GalleryCategory.FeedbackAndContent, ShowcaseIcons.Components.ProgressBar, static () => new ProgressSpinnerPage()),
        new("tooltip-gotit", "ToolTip, GotIt & Tour", "悬浮提示、聚光灯引导气泡与多步巡游", GalleryCategory.FeedbackAndContent, ShowcaseIcons.Components.GotIt, static () => new ToolTipGotItPage()),
        new("markdown-view", "MarkdownDocumentView", "自研高性能自绘 Markdown 文档引擎", GalleryCategory.FeedbackAndContent, ShowcaseIcons.Markdown, static () => new MarkdownViewPage()),
    ];

    public static string GetCategoryTitle(GalleryCategory category) =>
        category switch
        {
            GalleryCategory.Foundation => "Foundation",
            GalleryCategory.ButtonsAndLinks => "Buttons & Links",
            GalleryCategory.InputsAndSelection => "Inputs & Selection",
            GalleryCategory.CollectionsAndNavigation => "Collections & Navigation",
            GalleryCategory.LayoutAndWindow => "Layout & Window",
            GalleryCategory.FeedbackAndContent => "Feedback & Content",
            _ => category.ToString(),
        };
}
