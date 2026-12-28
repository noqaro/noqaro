using Avalonia.Controls;

namespace Noqaro.Workbench.Shell.Windowing;

public sealed class WorkbenchWindowHost
{
    public Window? Window { get; private set; }
    public TopLevel? TopLevel => Window;

    public IDisposable Attach(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);
        Window = window;
        return R3.Disposable.Create(() =>
        {
            if (ReferenceEquals(Window, window))
                Window = null;
        });
    }

    public void Activate()
    {
        if (Window is not { } window)
            return;

        if (window.WindowState == WindowState.Minimized)
            window.WindowState = WindowState.Normal;
        window.Activate();
    }
}
