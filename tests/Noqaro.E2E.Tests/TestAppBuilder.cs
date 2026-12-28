using Avalonia;
using Avalonia.Headless;
using Avalonia.Styling;
using Noqaro.Controls.Editor.Themes;
using Noqaro.Jewel.Fonts;
using Noqaro.Jewel.Themes;

[assembly: AvaloniaTestApplication(typeof(Noqaro.E2E.Tests.TestAppBuilder))]

namespace Noqaro.E2E.Tests;

public sealed class HeadlessTestApp : Application
{
    public override void Initialize()
    {
        RequestedThemeVariant = ThemeVariant.Light;
        Styles.Add(new JewelTheme());
        Styles.Add(new JewelTreeDataGridTheme());
        Styles.Add(new EditorTheme());
    }
}

public static class TestAppBuilder
{
    public static AppBuilder BuildAvaloniaApp()
    {
        var useSkia = string.Equals(Environment.GetEnvironmentVariable("NOQARO_HEADLESS_SKIA"), "1", StringComparison.Ordinal);
        var builder = AppBuilder.Configure<HeadlessTestApp>();
        if (useSkia)
            builder = builder.UseSkia();

        return builder
            .UseHeadless(new AvaloniaHeadlessPlatformOptions
            {
                UseHeadlessDrawing = !useSkia
            })
            .WithJewelFonts();
    }
}
