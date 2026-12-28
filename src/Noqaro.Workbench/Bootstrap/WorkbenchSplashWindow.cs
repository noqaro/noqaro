using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Noqaro.Workbench.Shell.Chrome;

namespace Noqaro.Workbench.Bootstrap;

internal sealed record SplashStrings(
    string Starting,
    string PreparingExtensions,
    string BuildingServices,
    string ActivatingExtensions,
    string OpeningWorkbench)
{
    public static SplashStrings ForLocale(string? localeTag)
    {
        if (localeTag is not null && localeTag.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
        {
            var isTraditional = localeTag.Contains("TW", StringComparison.OrdinalIgnoreCase)
                || localeTag.Contains("HK", StringComparison.OrdinalIgnoreCase)
                || localeTag.Contains("Hant", StringComparison.OrdinalIgnoreCase);

            return isTraditional
                ? new SplashStrings("正在啟動…", "正在準備擴充功能…", "正在初始化服務…", "正在啟用擴充功能…", "正在開啟工作台…")
                : new SplashStrings("正在启动…", "正在准备扩展…", "正在初始化服务…", "正在激活扩展…", "正在打开工作台…");
        }

        return new SplashStrings(
            "Starting…",
            "Preparing extensions…",
            "Building services…",
            "Activating extensions…",
            "Opening workbench…");
    }
}

internal sealed class WorkbenchSplashWindow : Window
{
    private readonly Border _root;
    private readonly TextBlock _messageText;
    private readonly ProgressBar _progressBar;
    private long _openedTimestamp = Stopwatch.GetTimestamp();
    private bool _isCompleting;
    private bool _isClosed;

    public WorkbenchSplashWindow(ProductIdentity product, string? initialMessage = null, WindowIcon? windowIcon = null)
    {
        ArgumentNullException.ThrowIfNull(product);
        if (windowIcon is not null)
            Icon = windowIcon;
        Title = product.DisplayName;
        WindowDecorations = WindowDecorations.None;
        CanResize = false;
        Topmost = true;
        ShowActivated = false;
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
        Background = Brushes.Transparent;
        Width = 480;
        Height = 250;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ShowInTaskbar = false;

        Opened += (_, _) => _openedTimestamp = Stopwatch.GetTimestamp();
        Closed += (_, _) => _isClosed = true;
        PointerPressed += (_, _) => Close();

        _messageText = new TextBlock
        {
            Text = initialMessage ?? "Starting…",
            Classes = { "small", "info" },
            TextTrimming = TextTrimming.CharacterEllipsis,
        };

        _progressBar = new ProgressBar
        {
            Minimum = 0,
            Maximum = 1,
            Value = 0,
            Height = 4,
        };

        Control headerMark = string.Equals(product.Slug, "noqaro", StringComparison.OrdinalIgnoreCase)
            ? new NoqaroBrandMark
            {
                Variant = BrandMarkVariant.Lockup,
                Height = 36,
                HorizontalAlignment = HorizontalAlignment.Left,
            }
            : new TextBlock
            {
                Text = product.DisplayName,
                FontSize = 24,
                FontWeight = FontWeight.SemiBold,
            };

        _root = new Border
        {
            Padding = new Thickness(28, 24),
            BorderThickness = new Thickness(1),
            Child = new Grid
            {
                RowDefinitions = new RowDefinitions("Auto,*,Auto,Auto"),
                Children =
                {
                    new StackPanel
                    {
                        Spacing = 8,
                        Children =
                        {
                            headerMark,
                            new TextBlock
                            {
                                Text = $"SDK {HostContract.SdkVersion}",
                                Classes = { "small", "info" },
                            },
                        },
                    },
                    new StackPanel
                    {
                        [Grid.RowProperty] = 2,
                        Spacing = 8,
                        Margin = new Thickness(0, 0, 0, 16),
                        Children =
                        {
                            _messageText,
                            _progressBar,
                        },
                    },
                    new TextBlock
                    {
                        [Grid.RowProperty] = 3,
                        Text = product.CopyrightNotice,
                        Classes = { "small", "info" },
                    },
                },
            },
        };
        _root[!Border.BackgroundProperty] = new DynamicResourceExtension("JewelPanelBackgroundBrush");
        _root[!Border.BorderBrushProperty] = new DynamicResourceExtension("JewelDividerBrush");

        Content = _root;
    }

    public void UpdateProgress(string message, double progress)
    {
        if (_isClosed)
            return;

        _messageText.Text = message;
        _progressBar.Value = Math.Clamp(progress, 0, 1);
    }

    public async Task CompleteAndFadeOutAsync(int minVisibleMs = 300, int fadeMs = 100)
    {
        if (_isClosed || _isCompleting)
            return;

        _isCompleting = true;
        _progressBar.Value = 1.0;

        var elapsedMs = Stopwatch.GetElapsedTime(_openedTimestamp).TotalMilliseconds;
        var waitMs = (int)Math.Ceiling(minVisibleMs - elapsedMs);
        if (waitMs > 0)
            await Task.Delay(waitMs);

        if (_isClosed)
            return;

        if (fadeMs > 0)
        {
            var fadeStart = Stopwatch.GetTimestamp();
            while (!_isClosed)
            {
                var progress = Stopwatch.GetElapsedTime(fadeStart).TotalMilliseconds / fadeMs;
                if (progress >= 1.0)
                    break;

                var eased = 1.0 - Math.Pow(1.0 - progress, 2);
                _root.Opacity = 1.0 - eased;
                await Task.Delay(16);
            }
        }

        if (!_isClosed)
            Close();
    }
}
