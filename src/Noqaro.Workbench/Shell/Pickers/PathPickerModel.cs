using System.Collections.Immutable;
using Generator.Equals;
using Noqaro.Extensibility;
using Noqaro.Workbench.Shell.Pickers;
using Zio;

namespace Noqaro.Workbench.Workspace;

public enum PathPickerSortColumn
{
    Name,
    Modified,
    Size
}

public enum PathPickerErrorKind
{
    AccessDenied,
    DirectoryNotFound,
    NotDirectory,
    UnknownScheme,
    ReadFailed
}

public closed record PathPickerListing
{
    public bool IsLoading => this is Loading or Connecting;
    public bool IsReady => this is Ready;
    public bool IsFailed => this is Failed;

    public sealed record Idle : PathPickerListing
    {
        public static Idle Instance { get; } = new();
    }

    public sealed record Loading(long Generation) : PathPickerListing;
    public sealed record Connecting(long Generation) : PathPickerListing;
    public sealed record Disconnected(long Generation, bool RequiresInteraction, string? Reason) : PathPickerListing;
    public sealed record Ready(long Generation, DirectoryListing Value) : PathPickerListing;
    public sealed record Failed(long Generation, PathPickerErrorKind Kind, string Message) : PathPickerListing;
}

public sealed record BreadcrumbItem(UPath Path, string Name);

public sealed record FileSystemEntryItem(
    UPath Path,
    string Name,
    bool IsDirectory,
    long? Size = null,
    DateTime? CreatedAt = null,
    DateTime? ModifiedAt = null,
    DateTime? AccessedAt = null,
    FileAttributes Attributes = FileAttributes.Normal,
    bool IsHidden = false,
    bool IsReadOnly = false);

[Equatable]
public sealed partial record DirectoryListing(
    ResourceUri Root,
    bool IsReadOnly,
    [property: OrderedEquality] ImmutableArray<BreadcrumbItem> Breadcrumbs,
    [property: OrderedEquality] ImmutableArray<FileSystemEntryItem> Entries);

public sealed record VisibleEntry(
    FileSystemEntryItem Entry,
    bool IsDimmed);

[Equatable]
public sealed partial record PathPickerState(
    PathPickerMode Mode,
    ResourceScheme Scheme,
    UPath CurrentPath,
    [property: OrderedEquality] ImmutableArray<ResourceUri> History,
    int HistoryIndex,
    long Generation,
    PathPickerListing Listing,
    [property: OrderedEquality] ImmutableArray<string> AllowedExtensions = default,
    UPath? SelectedPath = null,
    string FileName = "",
    string FilterText = "",
    bool ShowHiddenFiles = false,
    bool UseExtensionFilter = true,
    bool IsDetailsOpen = false,
    PathPickerSortColumn SortColumn = PathPickerSortColumn.Name,
    bool SortAscending = true,
    PathPickerAttribution? Attribution = null)
{
    public ResourceUri? ValidatedRoot => Listing is PathPickerListing.Ready ready ? ready.Value.Root : null;
    public bool IsCurrentDirectoryReadOnly => Listing is PathPickerListing.Ready ready && ready.Value.IsReadOnly;

    public bool HasExtensionFilter => !AllowedExtensions.IsDefaultOrEmpty;
    public bool IsSaveMode => Mode.Value is SaveFile;
    public bool IsPickFileMode => Mode.Value is PickFile;
    public bool IsPickDirectoryMode => Mode.Value is PickDirectory;

    public FileSystemEntryItem? SelectedEntry =>
        SelectedPath is { } selected && Listing is PathPickerListing.Ready ready
            ? ready.Value.Entries.FirstOrDefault(e => e.Path == selected)
            : null;

    public ResourceUri? TargetResource
    {
        get
        {
            if (ValidatedRoot is not { } root)
                return null;

            return Mode switch
            {
                PickFile =>
                    SelectedEntry is { IsDirectory: false } file && MatchesActiveExtensionFilter(file.Name)
                        ? new ResourceUri(root.Scheme, file.Path)
                        : null,

                PickDirectory =>
                    new ResourceUri(root.Scheme, SelectedEntry is { IsDirectory: true } folder ? folder.Path : root.Path),

                SaveFile => ResolveSaveTarget(root),
            };
        }
    }

    public bool IsOverwriteWarning
    {
        get
        {
            if (Mode.Value is not SaveFile || Listing is not PathPickerListing.Ready ready)
                return false;

            var name = FileName.Trim();
            if (string.IsNullOrEmpty(name))
                return false;

            return ready.Value.Entries.Any(e => !e.IsDirectory && string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase));
        }
    }

    public bool CanGoBack => HistoryIndex > 0 && HistoryIndex < History.Length;
    public bool CanGoForward => HistoryIndex >= 0 && HistoryIndex + 1 < History.Length;
    public bool CanGoUp => CurrentPath != UPath.Root;
    public bool CanOpen => TargetResource.HasValue;
    public bool CanCreateFolder => ValidatedRoot.HasValue && !IsCurrentDirectoryReadOnly;

    public ImmutableArray<VisibleEntry> GetVisibleEntries()
    {
        if (Listing is not PathPickerListing.Ready ready)
            return [];

        var query = FilterText.Trim();
        var hasQuery = query.Length > 0;
        var builder = ImmutableArray.CreateBuilder<VisibleEntry>(ready.Value.Entries.Length);

        foreach (var entry in ready.Value.Entries)
        {
            if (entry.IsHidden && !ShowHiddenFiles)
                continue;

            if (hasQuery && !entry.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
                continue;

            if (!entry.IsDirectory && IsPickFileMode && !MatchesActiveExtensionFilter(entry.Name))
                continue;

            var dimmed = !entry.IsDirectory && (
                IsPickDirectoryMode ||
                (IsSaveMode && !MatchesActiveExtensionFilter(entry.Name)));

            builder.Add(new VisibleEntry(entry, dimmed));
        }

        builder.Sort((a, b) =>
        {
            var dirCmp = b.Entry.IsDirectory.CompareTo(a.Entry.IsDirectory);
            if (dirCmp != 0)
                return dirCmp;

            var cmp = SortColumn switch
            {
                PathPickerSortColumn.Modified => Nullable.Compare(a.Entry.ModifiedAt, b.Entry.ModifiedAt),
                PathPickerSortColumn.Size => Nullable.Compare(a.Entry.Size, b.Entry.Size),
                _ => StringComparer.OrdinalIgnoreCase.Compare(a.Entry.Name, b.Entry.Name)
            };

            if (cmp == 0 && SortColumn != PathPickerSortColumn.Name)
                cmp = StringComparer.OrdinalIgnoreCase.Compare(a.Entry.Name, b.Entry.Name);

            return SortAscending ? cmp : -cmp;
        });

        return builder.ToImmutable();
    }

    private ResourceUri? ResolveSaveTarget(ResourceUri root)
    {
        var name = FileName.Trim();
        if (string.IsNullOrEmpty(name) || name is "." or ".." || name.Contains('/') || name.Contains('\\'))
            return null;

        var baseDir = SelectedEntry is { IsDirectory: true } folder ? folder.Path : root.Path;
        return new ResourceUri(root.Scheme, baseDir / name);
    }

    private bool MatchesActiveExtensionFilter(string fileName)
    {
        if (!UseExtensionFilter || AllowedExtensions.IsEmpty)
            return true;

        foreach (var ext in AllowedExtensions)
        {
            if (fileName.EndsWith(ext, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    public (PathPickerState State, PathPickerLoadRequest Load) Navigate(ResourceScheme scheme, UPath path, bool recordHistory = true)
    {
        var target = new ResourceUri(scheme, path);
        var history = History;
        var historyIndex = HistoryIndex;

        if (recordHistory)
        {
            var isSameAsCurrent = historyIndex >= 0 && historyIndex < history.Length && history[historyIndex] == target;
            if (!isSameAsCurrent)
            {
                var prefix = historyIndex >= 0 && historyIndex + 1 < history.Length
                    ? history.RemoveRange(historyIndex + 1, history.Length - historyIndex - 1)
                    : history;
                history = prefix.Add(target);
                historyIndex = history.Length - 1;
            }
        }

        return BeginLoad(scheme, path, history, historyIndex, clearSelection: true);
    }

    public (PathPickerState State, PathPickerLoadRequest? Load) GoBack()
    {
        if (!CanGoBack)
            return (this, null);

        var (state, load) = NavigateHistory(HistoryIndex - 1);
        return (state, load);
    }

    public (PathPickerState State, PathPickerLoadRequest? Load) GoForward()
    {
        if (!CanGoForward)
            return (this, null);

        var (state, load) = NavigateHistory(HistoryIndex + 1);
        return (state, load);
    }

    public (PathPickerState State, PathPickerLoadRequest? Load) GoUp()
    {
        if (!CanGoUp)
            return (this, null);

        var (state, load) = Navigate(Scheme, CurrentPath.GetParentOrRoot(), recordHistory: true);
        return (state, load);
    }

    public (PathPickerState State, PathPickerLoadRequest Load) Refresh() =>
        BeginLoad(Scheme, CurrentPath, History, HistoryIndex, clearSelection: false);

    public PathPickerState WithListingLoaded(long generation, DirectoryListing listing) =>
        generation == Generation
            ? this with
            {
                Scheme = listing.Root.Scheme,
                CurrentPath = listing.Root.Path,
                Listing = new PathPickerListing.Ready(generation, listing),
                SelectedPath = SelectedPath is { } sp && listing.Entries.Any(e => e.Path == sp) ? (UPath?)sp : null
            }
            : this;

    public PathPickerState WithListingFailed(long generation, PathPickerErrorKind kind, string errorMessage) =>
        generation == Generation
            ? this with
            {
                Listing = new PathPickerListing.Failed(generation, kind, errorMessage),
                SelectedPath = null
            }
            : this;

    public PathPickerState WithConnecting(long generation) =>
        generation == Generation
            ? this with
            {
                Listing = new PathPickerListing.Connecting(generation),
                SelectedPath = null
            }
            : this;

    public PathPickerState WithDisconnected(long generation, bool requiresInteraction, string? reason) =>
        generation == Generation
            ? this with
            {
                Listing = new PathPickerListing.Disconnected(generation, requiresInteraction, reason),
                SelectedPath = null
            }
            : this;

    public PathPickerState WithSelection(UPath? path)
    {
        var next = this with { SelectedPath = path };
        if (IsSaveMode && next.SelectedEntry is { IsDirectory: false } file)
            next = next with { FileName = file.Name };
        return next;
    }

    public PathPickerState ToggleSort(PathPickerSortColumn column) =>
        SortColumn == column
            ? this with { SortAscending = !SortAscending }
            : this with { SortColumn = column, SortAscending = true };

    private (PathPickerState State, PathPickerLoadRequest Load) NavigateHistory(int nextIndex)
    {
        var target = History[nextIndex];
        return BeginLoad(target.Scheme, target.Path, History, nextIndex, clearSelection: true);
    }

    private (PathPickerState State, PathPickerLoadRequest Load) BeginLoad(
        ResourceScheme scheme,
        UPath path,
        ImmutableArray<ResourceUri> history,
        int historyIndex,
        bool clearSelection)
    {
        var nextGen = Generation + 1;
        var next = this with
        {
            Scheme = scheme,
            CurrentPath = path,
            History = history,
            HistoryIndex = historyIndex,
            Generation = nextGen,
            Listing = new PathPickerListing.Loading(nextGen),
            SelectedPath = clearSelection ? null : SelectedPath,
            FilterText = clearSelection ? string.Empty : FilterText
        };

        return (next, new PathPickerLoadRequest(nextGen, scheme, path));
    }
}

public readonly record struct PathPickerLoadRequest(long Generation, ResourceScheme Scheme, UPath Path);

public static class PathPickerPathParser
{
    /// <summary>
    /// Strictly parses either a canonical <see cref="ResourceUri"/> (<c>scheme:/path</c>)
    /// or an absolute Zio <see cref="UPath"/> (<c>/path</c>) within <paramref name="currentScheme"/>.
    /// </summary>
    public static bool TryParseInput(
        string? raw,
        ResourceScheme currentScheme,
        out ResourceScheme scheme,
        out UPath path)
    {
        scheme = default;
        path = UPath.Empty;

        var text = raw?.Trim();
        if (string.IsNullOrEmpty(text) || text.Contains('\\'))
            return false;

        var colon = text.IndexOf(':');
        if (colon >= 0)
        {
            if (colon == 0 ||
                colon + 1 >= text.Length ||
                text[colon + 1] != '/' ||
                (colon + 2 < text.Length && text[colon + 2] == '/'))
                return false;

            if (ResourceUri.TryParse(text, out var uri))
            {
                scheme = uri.Scheme;
                path = uri.Path;
                return true;
            }

            return false;
        }

        if (text[0] == '/' && UPath.TryParse(text, out var parsed) && !parsed.IsNull && parsed.IsAbsolute)
        {
            scheme = currentScheme;
            path = parsed;
            return true;
        }

        return false;
    }

    public static ImmutableArray<BreadcrumbItem> BuildBreadcrumbs(UPath path)
    {
        var items = new Stack<BreadcrumbItem>();
        var current = path;
        while (current != UPath.Root && !current.IsNull)
        {
            items.Push(new BreadcrumbItem(current, current.GetName()));
            current = current.GetParentOrRoot();
        }

        items.Push(new BreadcrumbItem(UPath.Root, "/"));
        return [.. items];
    }
}
