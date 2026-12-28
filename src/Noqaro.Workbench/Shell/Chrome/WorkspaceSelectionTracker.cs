using R3;
using Zio;

namespace Noqaro.Workbench.Shell.Chrome;

internal sealed class WorkspaceSelectionTracker
{
    private readonly Lock _gate = new();
    private Func<UPath, Task>? _locateDirectoryHandler;

    public IDisposable RegisterExplorer(Func<UPath, Task> locateDirectoryHandler)
    {
        ArgumentNullException.ThrowIfNull(locateDirectoryHandler);
        lock (_gate)
            _locateDirectoryHandler = locateDirectoryHandler;

        return Disposable.Create(() =>
        {
            lock (_gate)
            {
                if (ReferenceEquals(_locateDirectoryHandler, locateDirectoryHandler))
                    _locateDirectoryHandler = null;
            }
        });
    }

    public Task LocateDirectoryAsync(UPath workspaceDirectory)
    {
        Func<UPath, Task>? handler;
        lock (_gate)
            handler = _locateDirectoryHandler;

        return handler is null ? Task.CompletedTask : handler(workspaceDirectory);
    }
}
