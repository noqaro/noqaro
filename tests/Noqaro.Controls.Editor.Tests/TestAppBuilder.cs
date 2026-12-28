using Avalonia;
using Avalonia.Headless;

using Noqaro.Jewel.Fonts;

[assembly: AvaloniaTestApplication(typeof(Noqaro.Controls.Editor.Tests.TestAppBuilder))]

namespace Noqaro.Controls.Editor.Tests;

public static class TestAppBuilder
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<TestApp>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = true })
            .WithJewelFonts();
}
