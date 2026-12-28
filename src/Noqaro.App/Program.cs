using System.Text;
using Avalonia;
using Avalonia.Controls;
using Noqaro.Workbench.Bootstrap;
using Velopack;

namespace Noqaro.App;

internal sealed class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        VelopackApp.Build().Run();
        return WorkbenchLauncher.Run(args, CreateLaunchOptions());
    }

    public static AppBuilder BuildAvaloniaApp() =>
        WorkbenchLauncher.BuildAvaloniaApp(CreateLaunchOptions());

    private static WorkbenchLaunchOptions CreateLaunchOptions() => new()
    {
        Product = BrandIdentity.Current,
        VersionSourceAssembly = typeof(Program).Assembly,
        WindowIconFactory = LoadWindowIcon,
        LicenseTextProvider = () => LoadEmbeddedText("Noqaro.App.LICENSE"),
        NoticesTextProvider = () => LoadEmbeddedText("Noqaro.App.NOTICE.txt"),
    };

    private static WindowIcon? LoadWindowIcon()
    {
        using var stream = typeof(Program).Assembly.GetManifestResourceStream("Noqaro.App.app.ico");
        return stream is null ? null : new WindowIcon(stream);
    }

    private static string LoadEmbeddedText(string resourceName)
    {
        using var stream = typeof(Program).Assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"Missing embedded legal resource '{resourceName}'.");
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd().Trim();
    }
}
