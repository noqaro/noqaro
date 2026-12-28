using System.Collections.Immutable;
using R3;

namespace Noqaro.Extensibility;

public enum WorkspaceFileChangeKind : byte
{
    Created = 0,
    Modified = 1,
    Deleted = 2
}

public sealed record WorkspaceFileChange(
    ResourceUri Resource,
    WorkspaceFileChangeKind Kind);

public sealed record WorkspaceFileBatch(ImmutableArray<WorkspaceFileChange> Changes)
{
    public ImmutableArray<WorkspaceFileChange> Changes { get; init; } =
        Changes.IsDefault ? [] : Changes;
}

/// <summary>Emitted when a burst of changes exceeds <see cref="WorkspaceFileWatchOptions.MaxBatchSize"/> or the underlying watcher overflows.</summary>
public sealed record WorkspaceFilesOverflowed(ResourceUri Root);

public union WorkspaceFileEvent(WorkspaceFileBatch, WorkspaceFilesOverflowed);

public sealed record WorkspaceFileWatchOptions
{
    public required ImmutableArray<string> Patterns
    {
        get;
        init
        {
            if (value.IsDefaultOrEmpty || value.Any(static p => string.IsNullOrWhiteSpace(p)))
                throw new ArgumentException("At least one non-empty glob pattern is required.", nameof(Patterns));
            field = value;
        }
    }

    public TimeSpan Debounce
    {
        get;
        init => field = value < TimeSpan.Zero ? TimeSpan.Zero : value;
    } = TimeSpan.FromMilliseconds(200);

    public int MaxBatchSize
    {
        get;
        init => field = Math.Clamp(value, 1, 2048);
    } = 256;

    public bool RespectWorkspaceExcludes { get; init; } = true;
}

public interface IWorkspace
{
    ReadOnlyReactiveProperty<WorkspaceState> State { get; }

    Observable<WorkspaceFileEvent> WatchFiles(WorkspaceFileWatchOptions options);
}

public static class WorkspaceWatchExtensions
{
    extension(IWorkspace workspace)
    {
        public Observable<WorkspaceFileEvent> WatchFiles(params ReadOnlySpan<string> patterns)
        {
            ArgumentNullException.ThrowIfNull(workspace);
            return workspace.WatchFiles(new WorkspaceFileWatchOptions
            {
                Patterns = [.. patterns]
            });
        }
    }
}
