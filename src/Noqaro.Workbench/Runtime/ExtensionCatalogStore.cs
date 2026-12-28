using System.Text.Json;
using Noqaro.Workbench.Runtime;
using Noqaro.Workbench.Home;
using Zio;

namespace Noqaro.Workbench.Extensibility;

public sealed class ExtensionCatalogStore(AppHome home) : IDisposable
{
    private static readonly UPath CatalogPath = UPath.Root / AppHomeLayout.ExtensionCatalogFileName;
    private const string LockFileName = AppHomeLayout.RegistryLockFileName;

    private readonly AppHome _home = home;
    private readonly SerialQueue _ioQueue = new();
    private int _disposed;

    public Task<ExtensionCatalogState> LoadAsync(CancellationToken cancellationToken = default) =>
        _ioQueue.EnqueueAsync(ct => LoadFromDiskAsync(_home, ct), cancellationToken);

    public Task<TResult> MutateAsync<TResult>(
        Func<ExtensionCatalogState, (ExtensionCatalogState Persisted, TResult Result, bool Persist)> transform,
        CancellationToken cancellationToken = default) =>
        MutateAsync(current => Task.FromResult(transform(current)), cancellationToken);

    public Task<TResult> MutateAsync<TResult>(
        Func<ExtensionCatalogState, Task<(ExtensionCatalogState Persisted, TResult Result, bool Persist)>> transform,
        CancellationToken cancellationToken = default) =>
        _ioQueue.EnqueueAsync(async ct =>
        {
            using var fileLock = AcquireFileLock();
            var current = await LoadFromDiskAsync(_home, ct).ConfigureAwait(false);
            var (persisted, result, persist) = await transform(current).ConfigureAwait(false);
            if (persist)
                await SaveToDiskAsync(persisted, ct).ConfigureAwait(false);

            return result;
        }, cancellationToken);

    private static async Task<ExtensionCatalogState> LoadFromDiskAsync(AppHome home, CancellationToken ct)
    {
        var text = await AppHome.ReadTextIfExistsAsync(home.Extensions, CatalogPath, ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(text))
            return ExtensionCatalogState.Empty;

        var doc = JsonSerializer.Deserialize<ExtensionCatalogDocument>(text, ExtensionJson.Options);
        return ExtensionCatalogState.FromDocument(doc);
    }

    private async Task SaveToDiskAsync(ExtensionCatalogState state, CancellationToken ct)
    {
        var json = JsonSerializer.Serialize(state.ToDocument(), ExtensionJson.Options) + Environment.NewLine;
        await AppHome.WriteTextAtomicallyAsync(_home.Extensions, CatalogPath, json, ct).ConfigureAwait(false);
    }

    private FileStream? AcquireFileLock()
    {
        var physical = _home.ToPhysicalPath(AppHomeLayout.ExtensionsZone, new UPath(LockFileName));
        if (physical is null)
            return null;

        Directory.CreateDirectory(Path.GetDirectoryName(physical)!);
        return new FileStream(physical, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        _ioQueue.Dispose();
    }
}
