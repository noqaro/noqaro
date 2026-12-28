using Avalonia;
using Avalonia.Headless;

using Noqaro.Jewel.Fonts;

[assembly: AvaloniaTestApplication(typeof(Noqaro.Jewel.Tests.TestAppBuilder))]

namespace Noqaro.Jewel.Tests;

public static class TestAppBuilder
{
    public static AppBuilder BuildAvaloniaApp()
    {
        var useSkia = string.Equals(Environment.GetEnvironmentVariable("NOQARO_HEADLESS_SKIA"), "1", StringComparison.Ordinal);
        return AppBuilder.Configure<TestApp>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = !useSkia })
            .WithJewelFonts();
    }
}
