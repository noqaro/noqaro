using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Noqaro.Controls.Markdown;
using Noqaro.Controls.Markdown.Markdig;
using Noqaro.Jewel.Controls;
using Noqaro.Resvg;
using Noqaro.Resvg.Avalonia;

namespace Noqaro.Jewel.Gallery.Pages;

public sealed class MarkdownViewPage : UserControl
{
    public MarkdownViewPage()
    {
        Content = BuildSplitWorkbench();
    }

    private Control BuildSplitWorkbench()
    {
        var incrementalParser = new MarkdigIncrementalParser();
        var docView = new MarkdownDocumentView
        {
            MaxContentWidth = 820,
            [!MarkdownDocumentView.BodyFontFamilyProperty] = this.GetResourceObservable("JewelFontDefault").ToBinding(),
            [!MarkdownDocumentView.MonoFontFamilyProperty] = this.GetResourceObservable("JewelFontMono").ToBinding(),
            Labels = new MarkdownLabels(
                Note: "说明",
                Tip: "技巧",
                Important: "重要",
                Warning: "警告",
                Caution: "注意",
                Copy: "复制",
                Copied: "已复制",
                TocTitle: "本页目录",
                ImageFailed: "图片加载失败",
                FootnoteBackTooltip: "返回引用处"),
            ResourceResolver = new GalleryMarkdownResourceResolver(),
            IconProvider = new GalleryMarkdownIconProvider(),
            Document = incrementalParser.Parse(SampleMarkdown.Trim()),
        };

        var editor = new TextBox
        {
            AcceptsReturn = true,
            AcceptsTab = true,
            TextWrapping = TextWrapping.NoWrap,
            Classes = { "code" },
            BorderThickness = default,
            Padding = new Thickness(14, 12),
            Text = SampleMarkdown.Trim(),
        };

        var findBox = new TextBox
        {
            PlaceholderText = "页内查找...",
            Width = 190,
        };
        var matchInfo = new TextBlock
        {
            VerticalAlignment = VerticalAlignment.Center,
            Opacity = 0.75,
            FontSize = 12,
        };
        var prevBtn = new Button { Content = "↑" };
        var nextBtn = new Button { Content = "↓" };
        var widthBtn = new Button { Content = "侧边栏 (440px)" };
        var streamBtn = new Button { Content = "流式演示" };
        var resetBtn = new Button { Content = "重置" };

        var statusText = new TextBlock
        {
            VerticalAlignment = VerticalAlignment.Center,
            Opacity = 0.75,
            FontSize = 12,
        };
        var metaText = new TextBlock
        {
            VerticalAlignment = VerticalAlignment.Center,
            Opacity = 0.75,
            FontSize = 12,
        };

        void RefreshMeta()
        {
            var doc = docView.Document ?? MdDocument.Empty;
            var fm = doc.FrontMatter;
            string anchor = string.IsNullOrEmpty(docView.ActiveAnchorId) ? "-" : $"#{docView.ActiveAnchorId}";
            metaText.Text = fm is null
                ? $"章节: {anchor} · 块: {doc.Blocks.Length} · 标题: {doc.Outline.Length}"
                : $"{fm.Properties.GetValueOrDefault("title")} · 章节: {anchor} · 块: {doc.Blocks.Length}";
        }

        void UpdateMatchLabel()
        {
            matchInfo.Text = string.IsNullOrEmpty(docView.FindQuery)
                ? string.Empty
                : docView.FindMatchCount == 0
                    ? "0/0"
                    : $"{docView.ActiveFindMatchIndex + 1}/{docView.FindMatchCount}";
        }

        RefreshMeta();

        docView.PropertyChanged += (_, e) =>
        {
            if (e.Property == MarkdownDocumentView.ActiveAnchorIdProperty ||
                e.Property == MarkdownDocumentView.DocumentProperty)
                RefreshMeta();
        };

        findBox.TextChanged += (_, _) =>
        {
            docView.FindQuery = findBox.Text;
            UpdateMatchLabel();
        };
        prevBtn.Click += (_, _) =>
        {
            docView.FindPrevious();
            UpdateMatchLabel();
        };
        nextBtn.Click += (_, _) =>
        {
            docView.FindNext();
            UpdateMatchLabel();
        };

        bool isCompact = false;
        widthBtn.Click += (_, _) =>
        {
            isCompact = !isCompact;
            docView.MaxContentWidth = isCompact ? 440 : 820;
            widthBtn.Content = isCompact ? "完整宽度 (820px)" : "侧边栏 (440px)";
        };

        docView.LinkActivated += (_, e) =>
            statusText.Text = $"链接 [{e.Kind}]: {e.Url}";

        DispatcherTimer? streamTimer = null;
        MarkdigStreamBuffer? streamBuffer = null;
        int streamCursor = 0;

        void StopStream(bool flushFinal = true)
        {
            streamTimer?.Stop();
            streamTimer = null;
            if (streamBuffer is not null)
            {
                if (flushFinal)
                    docView.Document = streamBuffer.Flush(isFinal: true);
                streamBuffer = null;
            }
            streamBtn.Content = "流式演示";
        }

        streamBtn.Click += (_, _) =>
        {
            if (streamTimer is { IsEnabled: true })
            {
                StopStream();
                statusText.Text = "流式演示已停止";
                return;
            }

            string full = editor.Text ?? SampleMarkdown.Trim();
            streamCursor = 0;
            streamBuffer = new MarkdigStreamBuffer();
            docView.Document = MdDocument.Empty;
            streamBtn.Content = "停止流式";
            statusText.Text = "正在通过 MarkdigStreamBuffer 60fps 帧合并流式渲染...";

            streamTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
            streamTimer.Tick += (_, _) =>
            {
                int next = Math.Min(full.Length, streamCursor + 18);
                streamBuffer?.Append(full.AsSpan(streamCursor, next - streamCursor));
                streamCursor = next;
                if (streamBuffer is { IsDirty: true })
                    docView.Document = streamBuffer.Flush(isFinal: streamCursor >= full.Length);

                if (streamCursor >= full.Length)
                {
                    StopStream(flushFinal: false);
                    statusText.Text = "流式渲染完成";
                }
            };
            streamTimer.Start();
        };

        resetBtn.Click += (_, _) =>
        {
            StopStream(flushFinal: false);
            incrementalParser.Reset();
            editor.Text = SampleMarkdown.Trim();
            docView.Document = incrementalParser.Parse(editor.Text);
            statusText.Text = "已重置示例文档";
        };

        editor.TextChanged += (_, _) =>
        {
            if (streamTimer is { IsEnabled: true })
                StopStream(flushFinal: false);
            docView.Document = incrementalParser.Parse(editor.Text);
            UpdateMatchLabel();
        };

        editor.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextBox.CaretIndexProperty && editor.Text is { Length: > 0 } txt)
            {
                int caret = Math.Clamp(editor.CaretIndex, 0, txt.Length);
                int line = 0;
                for (int i = 0; i < caret; i++)
                {
                    if (txt[i] == '\n')
                        line++;
                }
                docView.ScrollToSourceLine(line);
            }
        };

        var headerBar = new Border
        {
            Padding = new Thickness(20, 12),
            BorderThickness = new Thickness(0, 0, 0, 1),
            [!Border.BorderBrushProperty] = this.GetResourceObservable("JewelSubtleSeparatorBrush").ToBinding(),
            Child = new DockPanel
            {
                LastChildFill = false,
                Children =
                {
                    new StackPanel
                    {
                        [DockPanel.DockProperty] = Dock.Left,
                        Orientation = Orientation.Horizontal,
                        Spacing = 10,
                        VerticalAlignment = VerticalAlignment.Center,
                        Children =
                        {
                            new TextBlock
                            {
                                Text = "MarkdownDocumentView",
                                Classes = { "h2" },
                                VerticalAlignment = VerticalAlignment.Center,
                            },
                            new TextBlock
                            {
                                Text = "自绘流式增量文档引擎 · 左右实时编辑同步",
                                Classes = { "small", "info" },
                                VerticalAlignment = VerticalAlignment.Center,
                            },
                        },
                    },
                    new StackPanel
                    {
                        [DockPanel.DockProperty] = Dock.Right,
                        Orientation = Orientation.Horizontal,
                        Spacing = 6,
                        VerticalAlignment = VerticalAlignment.Center,
                        Children = { findBox, prevBtn, nextBtn, matchInfo, widthBtn, streamBtn, resetBtn },
                    },
                },
            },
        };

        var leftPane = new DockPanel
        {
            Children =
            {
                new Border
                {
                    [DockPanel.DockProperty] = Dock.Top,
                    Padding = new Thickness(16, 8),
                    BorderThickness = new Thickness(0, 0, 0, 1),
                    [!Border.BorderBrushProperty] = this.GetResourceObservable("JewelSubtleSeparatorBrush").ToBinding(),
                    Child = new TextBlock
                    {
                        Text = "Markdown 源码（编辑即增量 Diff + 同步定位）",
                        Classes = { "small", "info" },
                        FontWeight = FontWeight.SemiBold,
                    },
                },
                editor,
            },
        };

        var rightPane = new Border
        {
            [!Border.BackgroundProperty] = this.GetResourceObservable("JewelLayer0BackgroundBrush").ToBinding(),
            Child = new DockPanel
            {
                Children =
                {
                    new Border
                    {
                        [DockPanel.DockProperty] = Dock.Top,
                        Padding = new Thickness(20, 8),
                        BorderThickness = new Thickness(0, 0, 0, 1),
                        [!Border.BorderBrushProperty] = this.GetResourceObservable("JewelSubtleSeparatorBrush").ToBinding(),
                        Child = new DockPanel
                        {
                            LastChildFill = false,
                            Children =
                            {
                                new Panel { [DockPanel.DockProperty] = Dock.Left, Children = { metaText } },
                                new Panel { [DockPanel.DockProperty] = Dock.Right, Children = { statusText } },
                            },
                        },
                    },
                    new ScrollViewer
                    {
                        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                        Padding = new Thickness(28, 22, 28, 40),
                        Content = docView,
                    },
                },
            },
        };

        var split = new SplitLayout
        {
            Orientation = Orientation.Horizontal,
            SplitFraction = 0.42,
            MinFirstSize = 280,
            MinSecondSize = 360,
            First = leftPane,
            Second = rightPane,
        };

        DockPanel.SetDock(headerBar, Dock.Top);
        return new DockPanel
        {
            Children = { headerBar, split },
        };
    }

    private sealed class GalleryMarkdownIconProvider : IMarkdownIconProvider
    {
        private readonly Dictionary<string, Bitmap?> _cache = new(StringComparer.OrdinalIgnoreCase);

        public IImage? ResolveIcon(string name, bool isDarkTheme)
        {
            string key = $"{(isDarkTheme ? 'D' : 'L')}:{name}";
            if (_cache.TryGetValue(key, out var cached))
                return cached;

            string color = isDarkTheme ? "#82ADFF" : "#167DFF";
            string? path = name.ToLowerInvariant() switch
            {
                "settings" => $"<circle cx='8' cy='8' r='2.6' fill='none' stroke='{color}' stroke-width='1.5'/><circle cx='8' cy='8' r='5.8' fill='none' stroke='{color}' stroke-width='1.4' stroke-dasharray='2.4 2.1'/>",
                "search" => $"<circle cx='7.2' cy='7.2' r='4.5' fill='none' stroke='{color}' stroke-width='1.5'/><line x1='10.6' y1='10.6' x2='14.2' y2='14.2' stroke='{color}' stroke-width='1.6' stroke-linecap='round'/>",
                _ => null,
            };

            if (path is null)
                return null;

            string svg = $"<svg xmlns='http://www.w3.org/2000/svg' width='16' height='16' viewBox='0 0 16 16'>{path}</svg>";
            var bmp = RenderSvg(svg, 32, 32);
            _cache[key] = bmp;
            return bmp;
        }

        private static Bitmap? RenderSvg(string svgText, int w, int h)
        {
            using var doc = ResvgDocument.TryParse(svgText);
            return doc?.RenderBitmap(w, h);
        }
    }

    private sealed class GalleryMarkdownResourceResolver : IMarkdownResourceResolver
    {
        public ValueTask<MarkdownResourceData?> ResolveAsync(string uri, bool isDarkTheme, CancellationToken cancellationToken = default)
        {
            if (uri.Equals("gallery/arch-light.svg", StringComparison.OrdinalIgnoreCase) ||
                uri.Equals("gallery/arch-dark.svg", StringComparison.OrdinalIgnoreCase))
            {
                string card = isDarkTheme ? "#19191C" : "#FFFFFF";
                string stroke = isDarkTheme ? "#393C47" : "#D3D6E0";
                string fg = isDarkTheme ? "#F4F5F7" : "#121214";
                string accent = isDarkTheme ? "#548AF7" : "#167DFF";

                string svg = $"""
                    <svg xmlns="http://www.w3.org/2000/svg" width="460" height="76" viewBox="0 0 460 76">
                      <rect x="4" y="14" width="122" height="48" rx="8" fill="{card}" stroke="{stroke}" stroke-width="1.4"/>
                      <text x="65" y="42" text-anchor="middle" font-family="sans-serif" font-size="12.5" font-weight="600" fill="{fg}">Semantic IR</text>
                      <line x1="132" y1="38" x2="164" y2="38" stroke="{accent}" stroke-width="1.8"/>
                      <rect x="169" y="14" width="122" height="48" rx="8" fill="{card}" stroke="{stroke}" stroke-width="1.4"/>
                      <text x="230" y="42" text-anchor="middle" font-family="sans-serif" font-size="12.5" font-weight="600" fill="{fg}">Fenwick Layout</text>
                      <line x1="297" y1="38" x2="329" y2="38" stroke="{accent}" stroke-width="1.8"/>
                      <rect x="334" y="14" width="122" height="48" rx="8" fill="{card}" stroke="{accent}" stroke-width="1.6"/>
                      <text x="395" y="42" text-anchor="middle" font-family="sans-serif" font-size="12.5" font-weight="600" fill="{fg}">TextLayout Draw</text>
                    </svg>
                    """;

                return ValueTask.FromResult<MarkdownResourceData?>(
                    new MarkdownResourceData(new MemoryStream(Encoding.UTF8.GetBytes(svg)), IsSvg: true));
            }

            if (uri.Equals("gallery/badge.svg", StringComparison.OrdinalIgnoreCase))
            {
                string bg = isDarkTheme ? "#214635" : "#E5F6EC";
                string stroke = isDarkTheme ? "#4BB56E" : "#1A8754";
                string fg = isDarkTheme ? "#7CE09C" : "#146C43";
                string svg = $"""
                    <svg xmlns="http://www.w3.org/2000/svg" width="128" height="36" viewBox="0 0 128 36">
                      <rect x="1" y="1" width="126" height="34" rx="8" fill="{bg}" stroke="{stroke}" stroke-width="1.5"/>
                      <text x="64" y="23" text-anchor="middle" font-family="sans-serif" font-size="14" font-weight="600" fill="{fg}">build passing</text>
                    </svg>
                    """;

                return ValueTask.FromResult<MarkdownResourceData?>(
                    new MarkdownResourceData(new MemoryStream(Encoding.UTF8.GetBytes(svg)), IsSvg: true));
            }

            return ValueTask.FromResult<MarkdownResourceData?>(null);
        }
    }

    private const string SampleMarkdown = """
        ---
        title: Noqaro.Markdown 完整语法规格展示
        category: documentation
        order: 1
        ---

        # Noqaro.Markdown 完整语法展示

        [TOC]

        ## 1. 行内语义、快捷键与图标 {#inline-semantics}

        正文支持 **加粗控件名**、*斜体*、***粗斜体***、~~删除线~~、==荧光高亮==、上标^2^、下标~0~ 以及行内代码 `MarkdownDocumentView`。\
        这里使用行尾反斜杠强制换行。点击工具栏 :icon-settings: **设置** 或 :icon-search: **搜索** 图标，按下 ++ctrl+shift+p++ 打开命令面板，或按 ++ctrl+c++ 复制跨块选中的文本[^1]。

        悬停术语 VFS 与 ALC 可查看完整说明。链接按类型自动区分：[跳到代码块](#code-section)、[应用内深链](noqaro://settings/appearance)、[相对路径](./getting-started.md)、[外链文档](https://example.com)、自动链接 https://example.org 以及行内徽章 [![构建状态](gallery/badge.svg)](https://example.com) [^2]。

        *[VFS]: Virtual File System — 虚拟文件系统抽象
        *[ALC]: AssemblyLoadContext — 扩展程序集加载上下文

        ## 2. 五种提示块与可折叠披露

        !!! note "说明（Note · 固定）"
            采用低饱和浅色底 + 3.5px 左侧色条 + 矢量语义图标，去除多余外框。

        ??? tip "技巧（Tip · 默认收起，点击展开）"
            流式输出时采用 **Frozen Prefix + Active Tail** 冻结策略，并对未闭合语法自动自愈。

        ???+ important "重要（Important · 默认展开，点击收起）"
            所有语义均有唯一规范写法，不保留冗余别名。

        !!! warning "警告（Warning · 固定）"
            全面启用 `DisableHtml()`：`<script>alert(1)</script>` 与 `<kbd>Ctrl</kbd>` 均按纯文本安全转义。

        !!! caution "注意（Caution · 固定）"
            删除工作区配置前请先确认已备份本地状态。

        ## 3. 联动内容选项卡（跨组同步）

        === "Windows"
            打开设置使用 ++ctrl+,++，数据目录位于 `%AppData%\Noqaro`。

        === "macOS"
            打开设置使用 ++cmd+,++，数据目录位于 `~/Library/Application Support/Noqaro`。

        === "Linux"
            打开设置使用 ++ctrl+,++，数据目录位于 `~/.config/noqaro`。

        ### 联动验证组（切换上面任意 Tab，下面同步切换）

        === "Windows"
            命令行启动：`noqaro.exe --workspace .`

        === "macOS"
            命令行启动：`open -a Noqaro .`

        === "Linux"
            命令行启动：`./noqaro --workspace .`

        ## 4. 代码块增强与行内标注 {#code-section}

        ```csharp title="HelpService.cs" hl_lines="3 5" linenums="1"
        public sealed class HelpService
        {
            public ValueTask OpenAsync(string topicId) // (1)
            {
                return OpenCoreAsync(topicId, "getting-started"); // (2)
            }
        }
        ```

        1. 点击代码行末的 **标注圆点 (1)** 可展开独立说明卡片，复制代码时自动剥离标注标记。
        2. 高亮行通过 `hl_lines="3 5"` 指定，行号通过 `linenums="1"` 开启，文件名通过 `title="..."` 指定。

        ## 5. 表格、步骤、列表、引用与定义列表

        | 核心机制 | 实现方案 | 复杂度 |
        | :--- | :---: | ---: |
        | 视口高度索引 | **Fenwick Tree** 前缀和<br>动态增删改局部更新 | `O(log N)` |
        | 流式增量解析 | *稳定前缀冻结* + 尾部自愈 | `O(Δ)` |
        | 主题切换 | ==Token 画刷重绘== | `0 重排` |

        1. 第一步：编写带 YAML Front Matter 的多语言 `.md` 帮助文档。
        2. 第二步：在 UI 控件或贡献特性上绑定 `HelpTopicId`。
        3. 第三步：按下 ++f1++ 打开上下文帮助。

        - 一级无序列表（实心圆点）
          - 二级嵌套列表（空心圆点）
            - 三级嵌套列表（圆角方块）

        - [x] 自绘 `TextLayout` + HarfBuzz 排版
        - [x] 跨块自由拖选与 ++ctrl+c++ 复制
        - [ ] 接入插件 `Help/` 多语言打包与校验

        > 这是一段引用块，左侧采用柔和竖线标识。
        >
        > > 支持嵌套引用块结构。

        Fenwick Tree
        : 树状数组前缀和，用于在万行文档中以对数时间定位视口块与更新动态高度。

        Semantic IR
        :   将 Markdig 解析结果降维为不可变 `MdDocument` / `MdBlock` / `MdRichText`，对外隔离解析器实现。

            ```json
            { "engine": "Noqaro.Markdown", "inlineImages": true }
            ```

        ---

        ## 6. 主题感知 SVG 图注与失败降级

        ![架构流水线](gallery/arch-light.svg#only-light "图 1：Noqaro.Markdown 三段式自绘管线（浅色主题）")
        ![架构流水线](gallery/arch-dark.svg#only-dark "图 1：Noqaro.Markdown 三段式自绘管线（深色主题）")

        ![离线图片占位回退示例](gallery/missing-image.png "图 2：资源不可用时的优雅降级")

        [^1]: 支持跨段落、标题、表格与代码块自由拖选，并保留干净的纯文本换行结构。
        [^2]: 脚注区自动生成分隔线与编号标识，点击正文上标即可跳转至此。
        """;
}
