using Avalonia;
using Avalonia.Headless;

[assembly: AvaloniaTestApplication(typeof(Noqaro.Controls.Markdown.Tests.TestAppBuilder))]

namespace Noqaro.Controls.Markdown.Tests;

public sealed class TestApp : Application;

public static class TestAppBuilder
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<TestApp>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = true });
}
