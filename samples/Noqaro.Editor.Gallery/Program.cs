using Avalonia;
using Noqaro.Jewel.Fonts;

namespace Noqaro.Editor.Gallery;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args) =>
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithJewelFonts()
            .LogToTrace();
}
