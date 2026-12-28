using System.Collections.Immutable;

using R3;
using Zio;

namespace Noqaro.Extensibility;

public enum FileSystemConnectMode
{
    Silent = 0,
    Interactive = 1,
}

public sealed record FileSystemConnected
{
    private FileSystemConnected() { }
    public static FileSystemConnected Instance { get; } = new();
}

public sealed record FileSystemConnecting
{
    private FileSystemConnecting() { }
    public static FileSystemConnecting Instance { get; } = new();
}

public sealed record FileSystemDisconnected(
    string? Reason = null,
    bool RequiresInteraction = false);

public union FileSystemConnectionState(
    FileSystemConnected,
    FileSystemConnecting,
    FileSystemDisconnected);

public sealed record FileSystemConnectCanceled
{
    private FileSystemConnectCanceled() { }
    public static FileSystemConnectCanceled Instance { get; } = new();
}

public union FileSystemConnectResult(
    FileSystemConnected,
    FileSystemDisconnected,
    FileSystemConnectCanceled);

public interface IFileSystemConnection
{
    ReadOnlyReactiveProperty<FileSystemConnectionState> State { get; }

    Task<FileSystemConnectResult> ConnectAsync(
        FileSystemConnectMode mode,
        CancellationToken cancellationToken = default);
}

public sealed record FilePickerOptions
{
    public string? Title { get; init; }

    public ImmutableArray<string> AllowedExtensions
    {
        get;
        init => field = value.IsDefault ? [] : value;
    } = [];

    public ImmutableArray<ResourceScheme> AllowedSchemes
    {
        get;
        init => field = value.IsDefault ? [] : value;
    } = [];

    public ResourceUri? InitialUri { get; init; }
}

public sealed record SaveFilePickerOptions
{
    public string? Title { get; init; }
    public string? DefaultFileName { get; init; }

    public ImmutableArray<string> AllowedExtensions
    {
        get;
        init => field = value.IsDefault ? [] : value;
    } = [];

    public ImmutableArray<ResourceScheme> AllowedSchemes
    {
        get;
        init => field = value.IsDefault ? [] : value;
    } = [];

    public ResourceUri? InitialUri { get; init; }
}

public sealed record FolderPickerOptions
{
    public string? Title { get; init; }

    public ImmutableArray<ResourceScheme> AllowedSchemes
    {
        get;
        init => field = value.IsDefault ? [] : value;
    } = [];

    public ResourceUri? InitialUri { get; init; }
}

public sealed record FilePicked(ResourceUri Uri, string DisplayName, FileEntryAsync File);
public sealed record FolderPicked(ResourceUri Uri, string DisplayName, DirectoryEntryAsync Directory);

public sealed record PickCanceled
{
    private PickCanceled() { }
    public static PickCanceled Instance { get; } = new();
}

public sealed record PickDenied(string Reason);

public union FilePickResult(FilePicked, PickCanceled, PickDenied);
public union FolderPickResult(FolderPicked, PickCanceled, PickDenied);

public interface IFilePicker
{
    Task<FilePickResult> PickFileAsync(FilePickerOptions? options = null, CancellationToken cancellationToken = default);
    Task<FilePickResult> PickSaveFileAsync(SaveFilePickerOptions? options = null, CancellationToken cancellationToken = default);
    Task<FolderPickResult> PickFolderAsync(FolderPickerOptions? options = null, CancellationToken cancellationToken = default);
}

public sealed record FileSystemFavorite(UPath Path, string DisplayName, IconSource Icon = default);

public interface IFileSystemFavorites
{
    IReadOnlyList<FileSystemFavorite> GetFavorites();
}

[Flags]
public enum FileSearchKinds
{
    Files = 1,
    Directories = 2,
    All = Files | Directories
}

public sealed record FileSearchQuery(
    UPath Root,
    string Query,
    int MaxResults = 100,
    FileSearchKinds Kinds = FileSearchKinds.Files,
    ImmutableArray<string> Excludes = default,
    bool IncludeIgnored = false)
{
    public ImmutableArray<string> Excludes { get; init; } = Excludes.IsDefault ? [] : Excludes;

    public bool Equals(FileSearchQuery? other) =>
        other is not null &&
        Root == other.Root &&
        string.Equals(Query, other.Query, StringComparison.Ordinal) &&
        MaxResults == other.MaxResults &&
        Kinds == other.Kinds &&
        IncludeIgnored == other.IncludeIgnored &&
        Excludes.SequenceEqual(other.Excludes, StringComparer.OrdinalIgnoreCase);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Root);
        hash.Add(Query, StringComparer.Ordinal);
        hash.Add(MaxResults);
        hash.Add(Kinds);
        hash.Add(IncludeIgnored);
        foreach (var e in Excludes)
            hash.Add(e, StringComparer.OrdinalIgnoreCase);
        return hash.ToHashCode();
    }
}

public sealed record FileSearchMatch(
    UPath Path,
    bool IsDirectory = false,
    double? Score = null);

public sealed record FileSearchCompleted(
    ImmutableArray<FileSearchMatch> Matches,
    bool IsTruncated = false,
    bool IsIndexing = false)
{
    public ImmutableArray<FileSearchMatch> Matches { get; init; } = Matches.IsDefault ? [] : Matches;

    public bool Equals(FileSearchCompleted? other) =>
        other is not null &&
        IsTruncated == other.IsTruncated &&
        IsIndexing == other.IsIndexing &&
        Matches.SequenceEqual(other.Matches);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(IsTruncated);
        hash.Add(IsIndexing);
        foreach (var m in Matches)
            hash.Add(m);
        return hash.ToHashCode();
    }
}

public sealed record FileSearchUnavailable(string Reason);

public union FileSearchResult(
    FileSearchCompleted,
    FileSearchUnavailable);

public interface IFileSystemSearch
{
    Task<FileSearchResult> SearchAsync(
        FileSearchQuery query,
        CancellationToken cancellationToken = default);
}
