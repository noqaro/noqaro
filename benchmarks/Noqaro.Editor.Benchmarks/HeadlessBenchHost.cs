using Avalonia;
using Avalonia.Headless;
using Avalonia.Threading;
using Noqaro.Controls.Editor.Themes;
using Noqaro.Jewel.Fonts;
using Noqaro.Jewel.Themes;

namespace Noqaro.Editor.Benchmarks;

internal sealed class BenchApp : Application
{
    public override void Initialize()
    {
        Styles.Add(new JewelTheme());
        Styles.Add(new EditorTheme());
    }
}

/// <summary>
/// Hosts a single dedicated Avalonia UI thread for in-process BenchmarkDotNet runs,
/// since <c>InProcessNoEmitToolchain</c> executes each benchmark case on a fresh worker thread.
/// </summary>
internal static class HeadlessBenchHost
{
    private static readonly Lock Gate = new();
    private static bool s_started;

    public static void EnsureInitialized()
    {
        lock (Gate)
        {
            if (s_started)
                return;

            using var ready = new ManualResetEventSlim(false);
            Exception? startupError = null;

            var uiThread = new Thread(() =>
            {
                try
                {
                    AppBuilder.Configure<BenchApp>()
                        .UseSkia()
                        .UseHeadless(new AvaloniaHeadlessPlatformOptions
                        {
                            UseHeadlessDrawing = false,
                        })
                        .WithJewelFonts()
                        .SetupWithoutStarting();

                    ready.Set();
                    Dispatcher.UIThread.MainLoop(CancellationToken.None);
                }
                catch (Exception ex)
                {
                    startupError = ex;
                    ready.Set();
                }
            })
            {
                IsBackground = true,
                Name = "Avalonia.Headless.BenchUI",
            };

            uiThread.Start();
            ready.Wait();

            if (startupError is not null)
                throw new InvalidOperationException("Failed to initialize Avalonia Headless host.", startupError);

            s_started = true;
        }
    }

    public static void RunOnUi(Action action)
    {
        EnsureInitialized();
        if (Dispatcher.UIThread.CheckAccess())
        {
            action();
            return;
        }

        Dispatcher.UIThread.Invoke(action);
    }

    public static void FlushUi()
    {
        Dispatcher.UIThread.RunJobs();
    }
}
