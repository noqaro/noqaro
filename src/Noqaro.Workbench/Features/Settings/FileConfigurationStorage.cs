using Noqaro.Workbench.Runtime;
using Noqaro.Extensibility;
using Noqaro.Workbench.Home;
using R3;
using Zio;

namespace Noqaro.Workbench.Configuration;

public sealed class FileConfigurationStorage : IDisposable
{
    private const string FileName = AppHomeLayout.SettingsFileName;
    private static readonly UPath SettingsPath = UPath.Root / FileName;

    private readonly IFileSystemAsync _directory;
    private readonly SerialQueue _queue = new();
    private readonly Subject<Unit> _fileChanged = new();
    private readonly bool _watch;
    private IFileSystemWatcherAsync? _watcher;
    private bool _watchStarted;
    private int _disposed;

    public FileConfigurationStorage(AppHome home, bool watch = true)
        : this(
            home.Config,
            home.GetZoneResourceUri(AppHomeLayout.ConfigZone, SettingsPath),
            watch)
    {
    }

    public FileConfigurationStorage(
        IFileSystemAsync directory,
        ResourceUri resource,
        bool watch = true)
    {
        ArgumentNullException.ThrowIfNull(directory);
        _directory = directory;
        Resource = resource;
        _watch = watch;
    }

    public Task StartWatchingAsync(CancellationToken cancellationToken = default) =>
        _queue.EnqueueAsync(StartWatchingCoreAsync, cancellationToken);

    // Runs inside the serial queue, so it needs no extra synchronization.
    private async Task StartWatchingCoreAsync(CancellationToken ct)
    {
        if (_watchStarted || !_watch)
            return;

        _watchStarted = true;
        try
        {
            if (!await _directory.CanWatchAsync(UPath.Root, ct).ConfigureAwait(false))
                return;

            var watcher = await _directory.WatchAsync(UPath.Root, ct).ConfigureAwait(false);
            _watcher = watcher;
            watcher.IncludeSubdirectories = false;
            watcher.Filter = FileName;
            watcher.NotifyFilter = Zio.NotifyFilters.FileName | Zio.NotifyFilters.LastWrite | Zio.NotifyFilters.Size;
            watcher.Created += (_, _) => EmitChanged();
            watcher.Changed += (_, _) => EmitChanged();
            watcher.Deleted += (_, _) => EmitChanged();
            watcher.Renamed += (_, _) => EmitChanged();
            watcher.EnableRaisingEvents = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            _watcher?.Dispose();
            _watcher = null;
        }
    }

    public ResourceUri Resource { get; }
    public Observable<Unit> FileChanged => _fileChanged;

    public Task<string?> ReadAsync(CancellationToken cancellationToken = default) =>
        _queue.EnqueueAsync(ct => AppHome.ReadTextIfExistsAsync(_directory, SettingsPath, ct), cancellationToken);

    public Task WriteAsync(string text, string? expectedText, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(text);
        return (_queue.EnqueueAsync(async ct =>
        {
            var current = await AppHome.ReadTextIfExistsAsync(_directory, SettingsPath, ct).ConfigureAwait(false);
            if (!StringComparer.Ordinal.Equals(current, expectedText))
                throw new IOException("The settings file changed on disk. Reload it before saving.");

            await AppHome.WriteTextAtomicallyAsync(_directory, SettingsPath, text, ct).ConfigureAwait(false);
        }, cancellationToken));
    }

    private void EmitChanged()
    {
        if (Volatile.Read(ref _disposed) == 0)
            _fileChanged.OnNext(Unit.Default);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        _watcher?.Dispose();
        _fileChanged.OnCompleted();
        _fileChanged.Dispose();
        _queue.Dispose();
    }
}
