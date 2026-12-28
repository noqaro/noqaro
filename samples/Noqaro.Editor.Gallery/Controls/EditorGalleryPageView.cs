using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Noqaro.Controls.Editor.TreeSitter;
using Noqaro.Controls.Markdown;
using Noqaro.Controls.Markdown.Markdig;
using Noqaro.Jewel.Controls;
using Noqaro.Text;
using R3;

namespace Noqaro.Editor.Gallery.Controls;

public class EditorGalleryPageView : UserControl, IDisposable
{
    private readonly CompositeDisposable _disposables = new();

    protected CompositeDisposable Disposables => _disposables;

    protected void InitializePage(
        string title,
        string categoryLabel,
        string summary,
        Control? controlsCard,
        Control editorHost,
        Control? footerStrip,
        string markdown,
        double splitFraction = 0.58)
    {
        var headerBar = new Border
        {
            Padding = new Thickness(24, 14, 24, 12),
            BorderThickness = new Thickness(0, 0, 0, 1),
            [!Border.BorderBrushProperty] = this.GetResourceObservable("JewelDividerBrush").ToBinding(),
            Child = new StackPanel
            {
                Spacing = 4,
                Children =
                {
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        Spacing = 8,
                        VerticalAlignment = VerticalAlignment.Center,
                        Children =
                        {
                            new TextBlock
                            {
                                Text = title,
                                Classes = { "h1" },
                                VerticalAlignment = VerticalAlignment.Center
                            },
                            new Badge
                            {
                                Text = categoryLabel,
                                Classes = { "gray-secondary" },
                                VerticalAlignment = VerticalAlignment.Center
                            }
                        }
                    },
                    new TextBlock
                    {
                        Text = summary,
                        Classes = { "info" },
                        TextWrapping = TextWrapping.Wrap
                    }
                }
            }
        };

        var playgroundGrid = new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,*,Auto"),
            RowSpacing = 12,
            Margin = new Thickness(24, 16, 24, 16)
        };

        if (controlsCard is not null)
        {
            Grid.SetRow(controlsCard, 0);
            playgroundGrid.Children.Add(controlsCard);
        }

        Border framedEditor = EditorGalleryControls.PanelFrame(editorHost);
        Grid.SetRow(framedEditor, 1);
        playgroundGrid.Children.Add(framedEditor);

        if (footerStrip is not null)
        {
            Grid.SetRow(footerStrip, 2);
            playgroundGrid.Children.Add(footerStrip);
        }

        var leftPane = new DockPanel
        {
            Children =
            {
                new Border
                {
                    [DockPanel.DockProperty] = Dock.Top,
                    Padding = new Thickness(24, 8, 24, 7),
                    BorderThickness = new Thickness(0, 0, 0, 1),
                    [!Border.BorderBrushProperty] = this.GetResourceObservable("JewelSubtleSeparatorBrush").ToBinding(),
                    Child = new TextBlock
                    {
                        Text = "预览",
                        Classes = { "medium", "info" },
                        FontWeight = FontWeight.SemiBold
                    }
                },
                playgroundGrid
            }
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
                        Padding = new Thickness(24, 8, 24, 7),
                        BorderThickness = new Thickness(0, 0, 0, 1),
                        [!Border.BorderBrushProperty] = this.GetResourceObservable("JewelSubtleSeparatorBrush").ToBinding(),
                        Child = new TextBlock
                        {
                            Text = "用法",
                            Classes = { "medium", "info" },
                            FontWeight = FontWeight.SemiBold
                        }
                    },
                    new ScrollViewer
                    {
                        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                        Padding = new Thickness(24, 18, 24, 28),
                        Content = new MarkdownDocumentView
                        {
                            [!MarkdownDocumentView.BodyFontFamilyProperty] = this.GetResourceObservable("JewelFontDefault").ToBinding(),
                            [!MarkdownDocumentView.MonoFontFamilyProperty] = this.GetResourceObservable("JewelFontMono").ToBinding(),
                            Document = MarkdigMarkdownParser.Parse(markdown.Trim())
                        }
                    }
                }
            }
        };

        var split = new SplitLayout
        {
            Orientation = Orientation.Horizontal,
            SplitFraction = splitFraction,
            MinFirstSize = 380,
            MinSecondSize = 300,
            First = leftPane,
            Second = rightPane
        };

        DockPanel.SetDock(headerBar, Dock.Top);
        Content = new DockPanel
        {
            Children =
            {
                headerBar,
                split
            }
        };
    }

    public virtual void Dispose() => _disposables.Dispose();
}

public sealed class EditorTelemetryStrip : Border, IDisposable
{
    private readonly CompositeDisposable _subs = new();
    private IDisposable? _sessionSub;
    private readonly TextBlock _revisionLabel;
    private readonly TextBlock _caretLabel;
    private readonly TextBlock _byteLabel;
    private readonly TextBlock _selectionLabel;
    private readonly TextBlock _viewportLabel;
    private readonly Badge _resultBadge;

    public EditorTelemetryStrip(EditorView view, string initialStatus = "Ready")
    {
        CornerRadius = new CornerRadius(8);
        Padding = new Thickness(14, 7);
        BorderThickness = new Thickness(1);
        this[!BackgroundProperty] = this.GetResourceObservable("JewelLayer2BackgroundBrush").ToBinding();
        this[!BorderBrushProperty] = this.GetResourceObservable("JewelSubtleSeparatorBrush").ToBinding();

        _revisionLabel = CreateMetricText();
        _caretLabel = CreateMetricText();
        _byteLabel = CreateMetricText();
        _selectionLabel = CreateMetricText();
        _viewportLabel = CreateMetricText();
        _resultBadge = new Badge
        {
            Text = initialStatus,
            Classes = { "blue-secondary" },
            VerticalAlignment = VerticalAlignment.Center
        };

        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,Auto,Auto,Auto,Auto,*,Auto"),
            ColumnSpacing = 14,
            VerticalAlignment = VerticalAlignment.Center
        };

        grid.Children.Add(_revisionLabel);
        Grid.SetColumn(_caretLabel, 1);
        grid.Children.Add(_caretLabel);
        Grid.SetColumn(_byteLabel, 2);
        grid.Children.Add(_byteLabel);
        Grid.SetColumn(_selectionLabel, 3);
        grid.Children.Add(_selectionLabel);
        Grid.SetColumn(_viewportLabel, 4);
        grid.Children.Add(_viewportLabel);
        Grid.SetColumn(_resultBadge, 6);
        grid.Children.Add(_resultBadge);

        Child = grid;

        BindSession(view.Session);

        _subs.Add(view.Viewport.Subscribe(vp =>
        {
            _viewportLabel.Text = $"View Ln {vp.FirstVisibleLine + 1}–{vp.LastVisibleLine + 1}";
        }));
    }

    public void BindSession(EditorSession session)
    {
        _sessionSub?.Dispose();
        _sessionSub = session.State.Subscribe(state =>
        {
            SelectionRange primary = state.Selections.Primary;
            TextPosition pos = state.Text.ToPosition(primary.Head);
            _revisionLabel.Text = $"Rev #{state.Document.Version.Revision}";
            _caretLabel.Text = $"Ln {pos.Line + 1}, Col {pos.Column + 1}";
            _byteLabel.Text = $"UTF-8 {primary.Head.Value}/{state.Text.ByteLength.Value} B";
            _selectionLabel.Text = state.Selections.Count > 1
                ? $"{state.Selections.Count} Carets"
                : primary.IsCaret
                    ? "1 Caret"
                    : $"Sel {primary.Span.End - primary.Span.Start} B";
        });
    }

    public void ReportResult(string statusText, string badgeClass = "blue-secondary")
    {
        _resultBadge.Classes.Clear();
        _resultBadge.Classes.Add(badgeClass);
        _resultBadge.Text = statusText;
    }

    private TextBlock CreateMetricText() => new()
    {
        Classes = { "small", "info" },
        [!TextBlock.FontFamilyProperty] = this.GetResourceObservable("JewelFontMono").ToBinding(),
        FontFeatures = [FontFeature.Parse("tnum")],
        VerticalAlignment = VerticalAlignment.Center
    };

    public void Dispose()
    {
        _sessionSub?.Dispose();
        _subs.Dispose();
    }
}

internal static class EditorGalleryControls
{
    public static TreeSitterGrammar? TryGrammar(string languageId) =>
        TreeSitterRegistry.Default.TryGetByLanguageId(languageId, out TreeSitterGrammar? grammar) ? grammar : null;

    public static Border SurfaceCard(Control child, Thickness? padding = null)
    {
        var border = new Border
        {
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Padding = padding ?? new Thickness(14, 12),
            ClipToBounds = true,
            Child = child
        };
        border[!Border.BackgroundProperty] = border.GetResourceObservable("JewelLayer2BackgroundBrush").ToBinding();
        border[!Border.BorderBrushProperty] = border.GetResourceObservable("JewelSubtleSeparatorBrush").ToBinding();
        return border;
    }

    public static Border PanelFrame(Control child, Thickness? padding = null)
    {
        var border = new Border
        {
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Padding = padding ?? default,
            ClipToBounds = true,
            Child = child
        };
        border[!Border.BackgroundProperty] = border.GetResourceObservable("JewelPanelBackgroundBrush").ToBinding();
        border[!Border.BorderBrushProperty] = border.GetResourceObservable("JewelDividerBrush").ToBinding();
        return border;
    }

    public static Border ToolbarCard(params Control[] rows)
    {
        var stack = new StackPanel { Spacing = 10 };
        foreach (Control row in rows)
            stack.Children.Add(row);
        return SurfaceCard(stack, new Thickness(14, 10));
    }

    public static StackPanel SectionGroup(string title, Control body, object? rightContent = null) =>
        new()
        {
            Spacing = 8,
            Children =
            {
                new GroupHeader
                {
                    Text = title,
                    RightContent = rightContent
                },
                body
            }
        };

    public static WrapPanel WrapRow(params Control[] items) => ToolbarRow(items);

    public static WrapPanel ToolbarRow(params Control[] items)
    {
        var wrap = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            ItemSpacing = 10,
            LineSpacing = 8
        };
        foreach (Control item in items)
            wrap.Children.Add(item);
        return wrap;
    }

    public static TextBlock SectionLabel(string text) => new()
    {
        Text = text,
        Classes = { "medium", "info" },
        FontWeight = FontWeight.SemiBold,
        VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(0, 0, 2, 0)
    };

    public static Button ActionButton(string label, string? shortcutKeys, Action onClick, bool isDefault = false) =>
        ActionButton(label, onClick, shortcutKeys, isDefault);

    public static Button ActionButton(string label, Action onClick, string? shortcutKeys = null, bool isDefault = false)
    {
        Control content;
        if (string.IsNullOrEmpty(shortcutKeys))
        {
            content = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center };
        }
        else
        {
            content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center },
                    new Kbd
                    {
                        Keys = shortcutKeys,
                        FontSize = 10,
                        KeyMinHeight = 16,
                        KeyMinWidth = 16,
                        VerticalAlignment = VerticalAlignment.Center
                    }
                }
            };
        }

        var btn = new Button
        {
            Content = content,
            Classes = { "slim" },
            VerticalAlignment = VerticalAlignment.Center
        };
        if (isDefault)
            btn.Classes.Add("default");

        btn.Click += (_, _) => onClick();
        return btn;
    }

    public static CheckBox OptionCheck(string label, bool initial, Action<bool> onChanged)
    {
        var cb = new CheckBox
        {
            Content = label,
            IsChecked = initial,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(2, 0)
        };
        cb.IsCheckedChanged += (_, _) => onChanged(cb.IsChecked == true);
        return cb;
    }

    public static ToggleSwitch OptionSwitch(string label, bool initial, Action<bool> onChanged)
    {
        var ts = new ToggleSwitch
        {
            Content = label,
            OnContent = label,
            OffContent = label,
            IsChecked = initial,
            VerticalAlignment = VerticalAlignment.Center
        };
        ts.IsCheckedChanged += (_, _) => onChanged(ts.IsChecked == true);
        return ts;
    }
}
