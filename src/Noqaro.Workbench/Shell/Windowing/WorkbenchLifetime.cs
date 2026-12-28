using Noqaro.Workbench.Shell.Threading;

namespace Noqaro.Workbench.Shell.Windowing;

internal sealed class WorkbenchRestartSignal
{
    private int _requested;

    public bool IsRequested => Volatile.Read(ref _requested) != 0;

    public void Request() => Interlocked.Exchange(ref _requested, 1);

    public void Cancel() => Interlocked.Exchange(ref _requested, 0);
}

internal sealed class WorkbenchLifetime(
    WorkbenchWindowHost windowHost,
    WorkbenchRestartSignal signal,
    IUiDispatcher ui)
{
    public bool IsRestartRequested => signal.IsRequested;

    public void RequestRestart()
    {
        signal.Request();
        ui.Post(() =>
        {
            if (windowHost.Window is { } window)
                window.Close();
        });
    }
}
