using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Styling;
using Noqaro.Controls.Editor.TreeSitter;
using Noqaro.Jewel.Controls;

namespace Noqaro.Editor.Gallery;

public sealed class App : Application
{
    internal static TreeSitterCodeHighlighter SharedCodeHighlighter { get; } = new();

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
        Styles.Add(new Style(x => x.OfType<CodeBlock>())
        {
            Setters =
            {
                new Setter(CodeBlock.HighlighterProperty, SharedCodeHighlighter)
            }
        });
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.MainWindow = new MainWindow();
            desktop.Exit += (_, _) => SharedCodeHighlighter.Dispose();
        }

        base.OnFrameworkInitializationCompleted();
    }
}
